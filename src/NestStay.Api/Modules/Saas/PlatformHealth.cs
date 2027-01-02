using System.Diagnostics;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Modules.Automation;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Saas;

public sealed record HealthRow(string Key, string Name, string State, string Detail, double? Ms = null);

// Whether the parts of the system work. It names services and counts, and never an address, a key, a message or a stack trace.
public sealed class PlatformHealth(NestStayDbContext db, IServiceProvider services, IConfiguration config, IHostEnvironment environment, IMailSender mail, IMessageProviders providers, SubscriptionBilling billing, PerformanceMetrics metrics, RecentErrors errors, PassLog log, Throttle throttle)
{
    static async Task<(bool Good, double Ms)> Ask(Func<CancellationToken, Task<bool>> ask, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(8));
        bool good;
        try { good = await ask(limit.Token); } catch (Exception) when (!ct.IsCancellationRequested) { good = false; }
        return (good, Math.Round(Stopwatch.GetElapsedTime(started).TotalMilliseconds, 1));
    }

    public async Task<object> Get(CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var database = await Ask(async stop => { await db.Database.ExecuteSqlRawAsync("SELECT 1", stop); return true; }, ct);
        var storage = services.GetService<IFileStorage>();
        var stored = storage == null ? (Good: true, Ms: 0d) : await Ask(storage.Ping, ct);
        var interval = TimeSpan.FromSeconds(Math.Clamp(config.GetValue("Automation:IntervalSeconds", 300), 5, 3600));
        var scheduled = config.GetValue("Automation:Enabled", true);
        var late = scheduled && now - (log.LastPass ?? log.StartedAt) > interval * 3;
        var day = now.AddDays(-1);
        var queue = await db.NotificationDeliveries.IgnoreQueryFilters().Where(d => d.Status == "Queued" || d.Status == "Sending" || d.Status == "Failed" || d.CreatedAt >= day && (d.Status == "DeadLetter" || d.Status == "Blocked" || d.Status == "Bounced")).GroupBy(d => d.Status).Select(g => new { status = g.Key, count = g.Count(), oldest = g.Min(d => d.NextAttemptAt) }).ToListAsync(ct);
        var stuck = queue.Any(q => q.status == "Queued" && q.oldest < now - interval * 3);
        var runs = await db.AutomationRuns.IgnoreQueryFilters().Where(r => r.CreatedAt >= day).GroupBy(r => r.Status).Select(g => new { status = g.Key, count = g.Count() }).ToListAsync(ct);
        var failed = await (from r in db.AutomationRuns.IgnoreQueryFilters() where r.Status == "Failed" || r.Status == "DeadLetter" join t in db.Tenants on r.TenantId equals t.Id orderby r.Id descending select new { r.Id, businessId = t.Id, business = t.Name, r.Key, r.PeriodKey, r.Status, r.Attempts, r.CreatedAt }).Take(50).ToListAsync(ct);
        var undelivered = await (from d in db.NotificationDeliveries.IgnoreQueryFilters() where d.CreatedAt >= now.AddDays(-7) && (d.Status == "DeadLetter" || d.Status == "Blocked") join t in db.Tenants on d.TenantId equals t.Id orderby d.Id descending select new { d.Id, businessId = t.Id, business = t.Name, d.Channel, d.Status, reason = d.Error, d.CreatedAt }).Take(50).ToListAsync(ct);
        var endpoints = metrics.Snapshot().ToList();
        long calls = endpoints.Sum(e => e.Count), bad = endpoints.Sum(e => e.Errors);
        var provider = config["Storage:Provider"] ?? "Database";
        List<HealthRow> rows =
        [
            new("api", "API", "Good", $"Running since {log.StartedAt:yyyy-MM-dd HH:mm} UTC", calls == 0 ? null : Math.Round(endpoints.Sum(e => e.AverageMs * e.Count) / calls, 1)),
            new("database", "Database", database.Good ? database.Ms > 1000 ? "Slow" : "Good" : "Down", database.Good ? "Answers queries" : "Does not answer", database.Ms),
            new("jobs", "Background work", !scheduled ? "Off" : late ? "Late" : "Good", !scheduled ? "Switched off on this server" : log.LastPass == null ? "Waiting for the first pass" : $"Last pass {log.LastPass:yyyy-MM-dd HH:mm} UTC{(log.Problems > 0 ? $", {log.Problems} problems since the start" : "")}"),
            new("queue", "Message queue", stuck ? "Late" : "Good", $"{queue.Where(q => q.status is "Queued" or "Sending").Sum(q => q.count)} waiting, {queue.Where(q => q.status is "DeadLetter" or "Blocked" or "Bounced").Sum(q => q.count)} not delivered in the last day"),
            new("storage", "File storage", stored.Good ? "Good" : "Down", provider switch { "S3" => "Private bucket", "Local" => "On this server", _ => "In the database" }, storage == null ? null : stored.Ms),
            .. new[] { ("Email", "Email"), ("WhatsApp", "WhatsApp"), ("SMS", "SMS"), ("Push", "Web push") }.Select(c => new HealthRow(c.Item1.ToLowerInvariant(), c.Item2, providers.Configured(c.Item1) ? "Good" : "Off", providers.Configured(c.Item1) ? "Connected" : "Not connected")),
            new("payments", "Subscription payments", billing.OnlineReady ? "Good" : "Off", billing.OnlineReady ? billing.TestMode ? "Connected with test keys" : "Connected with live keys" : "Not connected. Bank transfers can be recorded."),
            Backup(now)
        ];
        return new
        {
            checkedAt = now, state = rows.Any(r => r.State == "Down") ? "Down" : rows.Any(r => r.State is "Slow" or "Late") ? "Attention" : "Good", rows, queue, runs, failed, undelivered,
            requests = new { total = calls, errors = bad, errorRate = calls == 0 ? 0 : Math.Round(bad * 100d / calls, 2), slowest = endpoints.Where(e => e.Count > 0).OrderByDescending(e => e.AverageMs).Take(10).Select(e => new { path = e.Path, count = e.Count, errors = e.Errors, averageMs = Math.Round(e.AverageMs, 1), maxMs = e.MaxMs }) },
            errors = errors.List(), version = Version, environment = environment.EnvironmentName, release = config["App:Release"] ?? "", framework = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            memoryMb = Environment.WorkingSet / 1024 / 1024, migrations = (await db.Database.GetAppliedMigrationsAsync(ct)).LastOrDefault()
        };
    }

    static string Version => typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "";

    // The app does not make backups. Whatever does can leave a file with the time of the last good one, and it is shown here.
    HealthRow Backup(DateTimeOffset now)
    {
        var file = config["Backup:StatusFile"];
        if (string.IsNullOrWhiteSpace(file)) return new("backup", "Backup", "Unknown", "No backup status is reported to this server");
        try
        {
            if (!File.Exists(file) || !DateTimeOffset.TryParse(File.ReadAllText(file).Trim(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var at)) return new("backup", "Backup", "Late", "The backup status could not be read");
            return new("backup", "Backup", now - at > TimeSpan.FromHours(config.GetValue("Backup:MaxAgeHours", 26)) ? "Late" : "Good", $"Last backup {at.ToUniversalTime():yyyy-MM-dd HH:mm} UTC");
        }
        catch (IOException) { return new("backup", "Backup", "Late", "The backup status could not be read"); }
    }

    // Asks the email provider whether it accepts our key. Nothing is sent.
    public async Task<object> TestEmail(CancellationToken ct)
    {
        if (!mail.Configured) throw ApiException.Conflict("Email is not connected, so there is nothing to test.");
        if (!throttle.TryTake("platform-mail-test", 5, TimeSpan.FromMinutes(5))) throw ApiException.TooMany("Wait a few minutes before you test this again.");
        var (good, ms) = await Ask(mail.Ping, ct);
        return new { ok = good, ms, message = good ? "The service answered." : "The service did not accept the connection. Check its keys on the server." };
    }
}

// Repeats work that gave up, inside the workspace it belongs to. What it was about is not shown to the platform.
public sealed class PlatformRetry(NestStayDbContext db, PlatformWork work)
{
    public async Task Run(int id, CancellationToken ct)
    {
        var owner = await db.AutomationRuns.IgnoreQueryFilters().Where(r => r.Id == id).Select(r => (int?)r.TenantId).SingleOrDefaultAsync(ct) ?? throw ApiException.NotFound("Run not found.");
        await work.In(owner, "Retry automation", async (services, _) => { await services.GetRequiredService<AutomationSettingsService>().Retry(id); return services.GetRequiredService<AuditScope>().Details; }, ct);
    }

    public async Task Delivery(int id, CancellationToken ct)
    {
        var owner = await db.NotificationDeliveries.IgnoreQueryFilters().Where(d => d.Id == id).Select(d => (int?)d.TenantId).SingleOrDefaultAsync(ct) ?? throw ApiException.NotFound("Message not found.");
        await work.In(owner, "Retry message", async (_, inside) =>
        {
            if (await inside.NotificationDeliveries.Where(d => d.Id == id && (d.Status == "Blocked" || d.Status == "DeadLetter") && (d.Fallback == null || !inside.NotificationDeliveries.Any(x => x.GroupKey == d.GroupKey && x.Channel == d.Fallback && x.Status != "Standby")))
                .ExecuteUpdateAsync(u => u.SetProperty(d => d.Status, "Queued").SetProperty(d => d.Attempts, 0).SetProperty(d => d.NextAttemptAt, DateTimeOffset.UtcNow).SetProperty(d => d.ProviderId, (string?)null).SetProperty(d => d.Error, ""), ct) != 1) throw ApiException.Conflict("This message cannot be sent again.");
            return $"Message {id}";
        }, ct);
    }
}
