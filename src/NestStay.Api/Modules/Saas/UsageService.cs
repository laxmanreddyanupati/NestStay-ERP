using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Saas;

// Requests and reports are counted in memory and written down together every few minutes. A restart can lose the last few,
// which is fine: nobody is billed or refused because of these two.
public sealed class UsageCounter
{
    sealed class Count { public long Calls; public int Reports; }
    ConcurrentDictionary<int, Count> counts = new();
    public void Call(int tenantId) => Interlocked.Increment(ref counts.GetOrAdd(tenantId, _ => new()).Calls);
    public void Report(int tenantId) => Interlocked.Increment(ref counts.GetOrAdd(tenantId, _ => new()).Reports);
    public Dictionary<int, (long Calls, int Reports)> Take() => Interlocked.Exchange(ref counts, new()).ToDictionary(c => c.Key, c => (c.Value.Calls, c.Value.Reports));
}

public sealed record UsageLine(string Key, string Name, long Used, int? Limit, string Unit, int? Percent);

public sealed class UsageService(NestStayDbContext db, ITenantContext tenant, EntitlementService entitlements)
{
    public async Task<UsageMonth> Measure(CancellationToken ct)
    {
        var month = EntitlementService.Month.ToString("yyyy-MM");
        var row = await db.UsageMonths.SingleOrDefaultAsync(u => u.Month == month, ct);
        if (row == null) db.UsageMonths.Add(row = new UsageMonth { Month = month });
        var start = Clock.StartOf(EntitlementService.Month);
        (row.Properties, row.Beds, row.Staff) = (await entitlements.Used(Limit.Properties, ct), await entitlements.Used(Limit.Beds, ct), await entitlements.Used(Limit.Staff, ct));
        row.Residents = await db.Residents.IgnoreQueryFilters().CountAsync(r => r.TenantId == tenant.TenantId && r.Status == "Active", ct);
        row.StorageBytes = await entitlements.StorageBytes(ct);
        row.Notifications = await entitlements.Used(Limit.Notifications, ct);
        row.AutomationRuns = await db.AutomationRuns.CountAsync(r => r.CreatedAt >= start && r.Status == "Succeeded", ct);
        row.UpdatedAt = DateTimeOffset.UtcNow;
        return row;
    }

    static int? Share(long used, int? limit) => limit is not { } most ? null : most == 0 ? used > 0 ? 100 : 0 : (int)Math.Min(999, used * 100 / most);

    public async Task<List<UsageLine>> Lines(PlanTerms terms, CancellationToken ct)
    {
        var lines = new List<UsageLine>();
        foreach (var limit in Enum.GetValues<Limit>())
        {
            var (used, most) = (await entitlements.Used(limit, ct), EntitlementService.Of(terms, limit));
            lines.Add(new(limit.ToString(), limit switch { Limit.Properties => "Properties", Limit.Beds => "Beds", Limit.Staff => "Staff accounts", Limit.StorageMb => "Storage", Limit.Notifications => "Messages this month", _ => "Automations switched on" }, used, most, limit == Limit.StorageMb ? "MB" : "", Share(used, most)));
        }
        return lines;
    }

    public async Task<object> Get(CancellationToken ct)
    {
        var current = await entitlements.Fresh(ct);
        var now = await Measure(ct);
        // Shown but not saved here. The scheduled pass is what keeps the month's row.
        var history = await db.UsageMonths.AsNoTracking().OrderByDescending(u => u.Month).Take(12).ToListAsync(ct);
        return new
        {
            plan = current.Terms.Plan, limits = await Lines(current.Terms, ct),
            activity = new { residents = now.Residents, automationRuns = now.AutomationRuns, reports = now.Reports, apiCalls = now.ApiCalls, storageBytes = now.StorageBytes },
            months = history.OrderBy(h => h.Month).Select(h => new { h.Month, h.Properties, h.Beds, h.Residents, h.Staff, h.StorageBytes, h.Notifications, h.AutomationRuns, h.Reports, h.ApiCalls })
        };
    }

    // Limits that are nearly or completely used. Each is announced once a month for each of the two levels.
    public async Task Warn(int percent, CancellationToken ct)
    {
        var current = await entitlements.Fresh(ct);
        if (current.Mode != AccessMode.Open) return;
        var month = EntitlementService.Month;
        foreach (var line in (await Lines(current.Terms, ct)).Where(l => l.Limit > 0 && l.Percent >= percent))
        {
            var full = line.Percent >= 100;
            var key = $"usage-{line.Key}-{(full ? "full" : "near")}";
            var source = month.Year * 100 + month.Month;
            if (await db.Set<ProcessedEvent>().AnyAsync(e => e.Key == key && e.SourceId == source, ct)) continue;
            db.Set<ProcessedEvent>().Add(new ProcessedEvent { Key = key, SourceId = source });
            db.Notifications.Add(new Notification
            {
                Category = "subscription", Page = "Subscription", Title = full ? $"{line.Name}: limit reached" : $"{line.Name}: nearly at your limit",
                Body = $"You use {line.Used:N0}{(line.Unit == "" ? "" : " " + line.Unit)} of the {line.Limit:N0}{(line.Unit == "" ? "" : " " + line.Unit)} in your {current.Terms.Plan} plan. Nothing will be removed. {(full ? "Choose a larger plan to add more." : "You can choose a larger plan at any time.")}"
            });
        }
    }
}
