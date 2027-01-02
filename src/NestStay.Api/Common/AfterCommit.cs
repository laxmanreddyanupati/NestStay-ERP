namespace NestStay.Api.Common;

// Work that talks to an external provider is registered while the database transaction is open,
// then run only after the workspace lock and transaction have been released.
public sealed class AfterCommit
{
    readonly List<Func<Task>> actions = [];
    public void Add(Func<Task> action) => actions.Add(action);
    public async Task Run()
    {
        foreach (var action in actions) await action();
        actions.Clear();
    }
}
