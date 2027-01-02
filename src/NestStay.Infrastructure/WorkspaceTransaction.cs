using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace NestStay.Infrastructure;

// Too many requests are changing one workspace at this moment. Nothing was changed.
public sealed class WorkspaceBusyException() : Exception("This workspace is busy. Try again in a moment.");

public static class WorkspaceTransaction
{
    const int LockSpace = 0x4E53; // "NS", so these locks cannot meet another application's.

    // Starts a transaction holding the workspace's write lock until it ends. Every rule that reads before it writes
    // (is this bed free, what is still owed) runs under this lock, so nothing can change in between. Workspaces have
    // separate locks and never wait for each other. Database-wide serializable isolation was tried first: it refused
    // unrelated workspaces whose transactions merely overlapped.
    // The cancellation token only gives up the wait for the lock.
    public static async Task<ExclusiveWork> BeginExclusive(this NestStayDbContext db, int tenantId, CancellationToken cancellationToken = default)
    {
        if (tenantId <= 0) throw new InvalidOperationException("A workspace is required to change its data.");
        if (db.Database.CurrentTransaction != null) throw new InvalidOperationException("Already inside a transaction.");
        var connection = db.Database.GetDbConnection();
        var turn = await WorkspaceQueue.Enter(($"{connection.DataSource}/{connection.Database}", tenantId), cancellationToken);
        IDbContextTransaction? transaction = null;
        try
        {
            transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
            if (db.Database.IsNpgsql())
            {
                await db.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '15s'", cancellationToken);
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({LockSpace}, {tenantId})", cancellationToken);
            }
            else
            {
                var name = $"neststay-workspace-{tenantId}";
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    DECLARE @result int;
                    EXEC @result = sp_getapplock @Resource = {name}, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 15000;
                    IF @result < 0 THROW 51000, 'The workspace is busy.', 1;
                    """, cancellationToken);
            }
            return new ExclusiveWork(transaction, turn);
        }
        catch
        {
            try { if (transaction != null) await transaction.DisposeAsync(); }
            finally { turn.Dispose(); }
            throw;
        }
    }
}

// The transaction together with the workspace's turn. Disposing without a commit rolls everything back.
public sealed class ExclusiveWork(IDbContextTransaction transaction, IDisposable turn) : IAsyncDisposable
{
    public Task CommitAsync(CancellationToken cancellationToken = default) => transaction.CommitAsync(cancellationToken);
    public async ValueTask DisposeAsync()
    {
        // The next in line starts only when the database lock is free again.
        try { await transaction.DisposeAsync(); }
        finally { turn.Dispose(); }
    }
}

// Requests for one workspace wait here, in memory, before they take a database connection. Waiting in the database
// instead let one busy workspace use up every connection, which stopped all the others.
static class WorkspaceQueue
{
    const int MaxWaiting = 50;
    static readonly TimeSpan Patience = TimeSpan.FromSeconds(15);
    static readonly Dictionary<(string, int), Line> lines = [];

    sealed class Line { public readonly SemaphoreSlim Turn = new(1, 1); public int People; }

    public static async Task<IDisposable> Enter((string, int) workspace, CancellationToken cancellationToken)
    {
        Line? line;
        lock (lines)
        {
            if (!lines.TryGetValue(workspace, out line)) lines[workspace] = line = new();
            // One of them is being served.
            if (line.People > MaxWaiting) throw new WorkspaceBusyException();
            line.People++;
        }
        var entered = false;
        try { entered = await line.Turn.WaitAsync(Patience, cancellationToken); }
        finally { if (!entered) Leave(workspace, line, false); }
        return entered ? new Turn(workspace, line) : throw new WorkspaceBusyException();
    }

    static void Leave((string, int) workspace, Line line, bool served)
    {
        lock (lines)
        {
            if (served) line.Turn.Release();
            if (--line.People == 0) lines.Remove(workspace);
        }
    }

    sealed class Turn((string, int) workspace, Line line) : IDisposable
    {
        int done;
        public void Dispose() { if (Interlocked.Exchange(ref done, 1) == 0) Leave(workspace, line, true); }
    }
}
