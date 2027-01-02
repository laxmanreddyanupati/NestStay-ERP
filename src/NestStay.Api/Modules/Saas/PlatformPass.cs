using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Saas;

// What the background work last did. Kept in memory: after a restart it is empty until the first pass.
public sealed class PassLog
{
    public DateTimeOffset StartedAt { get; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastPass { get; set; }
    public DateTimeOffset? LastHourly { get; set; }
    public int Problems { get; set; }
}

// The platform's share of the scheduled work: plans that begin, renew or end, usage, old tickets and announcements.
// One customer's failure never stops the others.
public sealed class PlatformPass(NestStayDbContext db, WorkspaceScopes scopes, UsageCounter counter, PassLog log, PlatformRulesService platform, AnnouncementService announcements, ILogger<PlatformPass> logger)
{
    async Task Each(IEnumerable<int> tenants, string what, Func<IServiceProvider, NestStayDbContext, Task> work, CancellationToken ct, bool locked = true)
    {
        foreach (var id in tenants)
            try
            {
                await using var scope = scopes.For(id);
                var inside = scope.ServiceProvider.GetRequiredService<NestStayDbContext>();
                if (!locked) { await work(scope.ServiceProvider, inside); continue; }
                await using (var transaction = await inside.BeginExclusive(id, ct))
                {
                    await work(scope.ServiceProvider, inside);
                    await inside.SaveChangesAsync(ct);
                    await transaction.CommitAsync(ct);
                }
                scope.ServiceProvider.GetRequiredService<EntitlementService>().Forget(id);
                await scope.ServiceProvider.GetRequiredService<AfterCommit>().Run();
            }
            catch (Exception error) when (error is not OperationCanceledException) { log.Problems++; logger.LogError("{Work} failed for tenant {TenantId} ({Failure})", what, id, error.GetType().Name); }
    }

    public async Task RunAll(CancellationToken ct, bool everything = false)
    {
        var now = DateTimeOffset.UtcNow;
        log.LastPass = now;
        await Plans(Clock.Today, ct);
        await Payments(ct);
        await announcements.PublishDue(ct);
        // The rest changes slowly.
        if (!everything && log.LastHourly > now.AddHours(-1)) return;
        log.LastHourly = now;
        await Usage(ct);
        await Tickets(ct);
        // A file that someone uploaded and never confirmed can hold people's details, so its rows do not stay.
        var forgotten = now.AddDays(-7);
        await db.ImportBatches.IgnoreQueryFilters().Where(b => b.Status == "Uploaded" && b.CreatedAt < forgotten).ExecuteUpdateAsync(s => s.SetProperty(b => b.Status, "Discarded").SetProperty(b => b.RowsJson, "[]"), ct);
    }

    // Only the subscriptions that something is about to happen to.
    public async Task Plans(DateOnly today, CancellationToken ct)
    {
        var rules = await platform.Get(ct);
        var near = today.AddDays(Math.Max(rules.RenewalDays, rules.ReminderDays.DefaultIfEmpty(0).Max()));
        var due = await (from s in db.Subscriptions.IgnoreQueryFilters() join p in db.TenantProfiles.IgnoreQueryFilters() on s.TenantId equals p.TenantId
            where (p.Status == "Active" || p.Status == "Suspended") && s.EndsOn != null && s.EndsOn <= near && (s.Status == "Trialing" || s.Status == "Active" || s.Status == "PastDue") orderby s.EndsOn select s.TenantId).ToListAsync(ct);
        await Each(due, "Subscription update", (services, _) => services.GetRequiredService<SubscriptionService>().Advance(today, services.GetRequiredService<SubscriptionBilling>(), ct), ct);
    }

    async Task Payments(CancellationToken ct)
    {
        var settled = DateTimeOffset.UtcNow.AddMinutes(-5);
        var waiting = await db.SubscriptionPayments.IgnoreQueryFilters().Where(p => p.Status == "Created" && p.ProviderOrderId != null && p.CreatedAt < settled).Select(p => p.TenantId)
            .Union(db.SubscriptionRefunds.IgnoreQueryFilters().Where(r => r.Status == "Processing").Select(r => r.TenantId)).ToListAsync(ct);
        await Each(waiting, "Subscription payment check", (services, _) => services.GetRequiredService<SubscriptionBilling>().Sync(ct), ct, locked: false);
    }

    public async Task Usage(CancellationToken ct)
    {
        var (rules, counted, month) = (await platform.Get(ct), counter.Take(), EntitlementService.Month.ToString("yyyy-MM"));
        // Everyone once a day, and whoever was active since the last time.
        var stale = DateTimeOffset.UtcNow.AddDays(-1);
        var quiet = await db.TenantProfiles.IgnoreQueryFilters().Where(p => p.Status == "Active" && !db.UsageMonths.IgnoreQueryFilters().Any(u => u.TenantId == p.TenantId && u.Month == month && u.UpdatedAt > stale)).Select(p => p.TenantId).ToListAsync(ct);
        var known = await db.TenantProfiles.IgnoreQueryFilters().Select(p => p.TenantId).ToListAsync(ct);
        await Each(quiet.Union(counted.Keys).Intersect(known), "Usage count", async (services, _) =>
        {
            var usage = services.GetRequiredService<UsageService>();
            var row = await usage.Measure(ct);
            if (counted.TryGetValue(row.TenantId == 0 ? services.GetRequiredService<TenantContext>().TenantId : row.TenantId, out var seen)) (row.ApiCalls, row.Reports) = (row.ApiCalls + seen.Calls, row.Reports + seen.Reports);
            await usage.Warn(rules.UsageWarningPercent, ct);
        }, ct);
    }

    public async Task Tickets(CancellationToken ct)
    {
        var (rules, now) = (await platform.Get(ct), DateTimeOffset.UtcNow);
        var old = now.AddDays(-rules.TicketCloseDays);
        var due = await db.SupportTickets.IgnoreQueryFilters().Where(t => t.Status == "Resolved" && t.ResolvedAt < old || t.EscalatedAt == null && t.DueAt < now && (t.Status == "Open" || t.Status == "Assigned" || t.Status == "In progress")).Select(t => t.TenantId).Distinct().ToListAsync(ct);
        await Each(due, "Ticket update", async (_, inside) =>
        {
            foreach (var ticket in await inside.SupportTickets.Where(t => t.Status == "Resolved" && t.ResolvedAt < old || t.EscalatedAt == null && t.DueAt < now && (t.Status == "Open" || t.Status == "Assigned" || t.Status == "In progress")).ToListAsync(ct))
            {
                var closing = ticket.Status == "Resolved";
                if (closing) (ticket.Status, ticket.ClosedAt) = ("Closed", now);
                else ticket.EscalatedAt = now;
                inside.SupportMessages.Add(new SupportMessage { TicketId = ticket.Id, Author = "NestStay", FromPlatform = true, IsInternal = !closing, Kind = "Event", Body = closing ? "Closed after there was no further reply." : "Passed its target time and was escalated." });
            }
        }, ct);
    }
}
