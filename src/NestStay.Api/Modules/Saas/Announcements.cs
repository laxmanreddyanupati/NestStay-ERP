using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Saas;

public sealed record AnnouncementInput([Required, MaxLength(20)] string Kind, [Required, MaxLength(120)] string Title, [Required, MaxLength(600)] string Body, [Required, MaxLength(10)] string Audience, string[]? Targets = null, bool Email = false, DateTimeOffset? PublishAt = null, DateTimeOffset? ExpiresAt = null);

// Messages from NestStay to the owners of its customers, sent through the notification engine that already exists.
public sealed class AnnouncementService(NestStayDbContext db, ITenantContext tenant, WorkspaceScopes scopes, AuditScope audit, ILogger<AnnouncementService> logger)
{
    public static readonly string[] Kinds = ["Maintenance", "Feature", "Security", "Subscription", "Availability"];
    const string Key = "platform-announcement";

    public IQueryable<PlatformAnnouncement> List(ListQuery query)
    {
        var rows = db.PlatformAnnouncements.AsNoTracking();
        if (query.Status is { Length: > 0 } status) rows = rows.Where(a => a.Status == status);
        if (query.Term is { } term) rows = rows.Where(a => a.Title.ToLower().Contains(term));
        return rows.OrderByDescending(a => a.Id);
    }

    public async Task<object> Save(int? id, AnnouncementInput input, CancellationToken ct)
    {
        var (now, targets) = (DateTimeOffset.UtcNow, input.Targets?.Select(t => t.Trim()).Where(t => t != "").Distinct().ToArray() ?? []);
        // Businesses are chosen by the customer number that people see, and kept by their id.
        if (input.Audience == "Tenants" && targets.Length is > 0 and <= 200)
        {
            var known = await db.TenantProfiles.IgnoreQueryFilters().Where(p => targets.Contains(p.PublicId)).ToDictionaryAsync(p => p.PublicId, p => p.TenantId.ToString(), ct);
            targets = [.. targets.Select(t => known.GetValueOrDefault(t, t)).Distinct()];
        }
        var at = input.PublishAt?.ToUniversalTime() ?? now;
        if (!Kinds.Contains(input.Kind) || string.IsNullOrWhiteSpace(input.Title) || string.IsNullOrWhiteSpace(input.Body)) throw ApiException.Invalid("Choose a kind, and enter a title and a message.");
        if (at > now.AddDays(365) || input.ExpiresAt <= at) throw ApiException.Invalid("Choose a date within a year, and an end after it.");
        switch (input.Audience)
        {
            case "All": targets = []; break;
            case "Plans" when targets.Length > 0 && await db.Plans.CountAsync(p => targets.Contains(p.Key), ct) == targets.Length: break;
            case "Tenants" when targets.Length is > 0 and <= 200 && targets.All(t => int.TryParse(t, out _)) && targets.Select(int.Parse).ToArray() is var ids && await db.TenantProfiles.IgnoreQueryFilters().CountAsync(p => ids.Contains(p.TenantId), ct) == ids.Length: break;
            default: throw ApiException.Invalid("Choose who should receive this.");
        }
        var item = id == null ? new PlatformAnnouncement { UserId = tenant.UserId } : await db.PlatformAnnouncements.SingleOrDefaultAsync(a => a.Id == id, ct) ?? throw ApiException.NotFound("Announcement not found.");
        if (item.Status != "Scheduled") throw ApiException.Conflict("This announcement was already sent. Withdraw it and write a new one.");
        if (id == null) db.PlatformAnnouncements.Add(item);
        (item.Kind, item.Title, item.Body, item.Audience, item.Targets, item.Email, item.PublishAt, item.ExpiresAt) = (input.Kind, input.Title.Trim(), input.Body.Trim(), input.Audience, string.Join(',', targets), input.Email, at, input.ExpiresAt?.ToUniversalTime());
        await db.SaveChangesAsync(ct);
        (audit.EntityId, audit.Details) = (item.Id, $"{item.Kind}: {item.Title}");
        return item;
    }

    public async Task Withdraw(int id, CancellationToken ct)
    {
        var item = await db.PlatformAnnouncements.SingleOrDefaultAsync(a => a.Id == id, ct) ?? throw ApiException.NotFound("Announcement not found.");
        item.Status = "Withdrawn";
        audit.Details = item.Title;
        await db.SaveChangesAsync(ct);
    }

    static bool For(PlatformAnnouncement a, int tenantId, string? plan) => a.Audience switch { "All" => true, "Plans" => plan != null && a.Targets.Split(',').Contains(plan), _ => a.Targets.Split(',').Contains(tenantId.ToString()) };

    // What the owner's page shows now.
    public async Task<object> Mine(CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var plan = await db.Subscriptions.Where(s => s.PlanId != null).Select(s => db.Plans.Where(p => p.Id == s.PlanId).Select(p => p.Key).FirstOrDefault()).SingleOrDefaultAsync(ct);
        var rows = await db.PlatformAnnouncements.AsNoTracking().Where(a => (a.Status == "Published" || a.Status == "Scheduled" && a.PublishAt <= now) && (a.ExpiresAt == null || a.ExpiresAt > now)).OrderByDescending(a => a.Id).Take(100).ToListAsync(ct);
        return rows.Where(a => For(a, tenant.TenantId, plan)).Take(20).Select(a => new { a.Id, a.Kind, a.Title, a.Body, a.PublishedAt, a.ExpiresAt });
    }

    // Each workspace is told once, whatever happens half way: the mark and the messages are saved together.
    public async Task PublishDue(CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var item in await db.PlatformAnnouncements.AsNoTracking().Where(a => a.Status == "Scheduled" && a.PublishAt <= now).OrderBy(a => a.Id).ToListAsync(ct))
        {
            // Someone can withdraw it while it is being sent.
            var open = db.PlatformAnnouncements.Where(a => a.Id == item.Id && a.Status == "Scheduled");
            if (item.ExpiresAt <= now) { await open.ExecuteUpdateAsync(s => s.SetProperty(a => a.Status, "Withdrawn"), ct); continue; }
            var customers = await (from p in db.TenantProfiles.IgnoreQueryFilters() join s in db.Subscriptions.IgnoreQueryFilters() on p.TenantId equals s.TenantId where p.Status == "Active" || p.Status == "Suspended" select new { p.TenantId, Plan = db.Plans.Where(x => x.Id == s.PlanId).Select(x => x.Key).FirstOrDefault() }).ToListAsync(ct);
            var (reached, failed) = (0, false);
            foreach (var customer in customers.Where(c => For(item, c.TenantId, c.Plan)))
                try
                {
                    if (!await open.AnyAsync(ct)) break;
                    await using var scope = scopes.For(customer.TenantId);
                    var inside = scope.ServiceProvider.GetRequiredService<NestStayDbContext>();
                    await using var transaction = await inside.BeginExclusive(customer.TenantId, ct);
                    if (!await inside.Set<ProcessedEvent>().AnyAsync(e => e.Key == Key && e.SourceId == item.Id, ct))
                    {
                        inside.Set<ProcessedEvent>().Add(new ProcessedEvent { Key = Key, SourceId = item.Id });
                        await scope.ServiceProvider.GetRequiredService<OwnerNotices>().Tell(item.Title, item.Body, $"announcement:{item.Id}", "Support", item.Email, ct);
                        await inside.SaveChangesAsync(ct);
                        await transaction.CommitAsync(ct);
                    }
                    reached++;
                }
                catch (Exception error) when (error is not OperationCanceledException) { failed = true; logger.LogError("Announcement {AnnouncementId} did not reach tenant {TenantId} ({Failure})", item.Id, customer.TenantId, error.GetType().Name); }
            // Anyone who was missed is tried again on the next pass.
            if (failed) await open.ExecuteUpdateAsync(s => s.SetProperty(a => a.Reached, reached), ct);
            else await open.ExecuteUpdateAsync(s => s.SetProperty(a => a.Reached, reached).SetProperty(a => a.Status, "Published").SetProperty(a => a.PublishedAt, DateTimeOffset.UtcNow), ct);
        }
    }
}
