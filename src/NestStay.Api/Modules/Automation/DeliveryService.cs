using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Modules.Saas;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Automation;

// Only the scheduler reads across workspaces. Each message then gets a tenant-bound service scope.
public sealed class DeliveryService(NestStayDbContext db, WorkspaceScopes scopes, ILogger<DeliveryService> logger)
{
    public const int MaxAttempts = 5;

    // Workspaces take turns, a few messages each, until nothing is due or the time is up. So a broadcast by one never holds up the others.
    const int Turn = 20;
    public async Task<int> DispatchDue(CancellationToken cancellationToken, int? tenantId = null, TimeSpan? limit = null)
    {
        var now = DateTimeOffset.UtcNow;
        var (abandoned, until, sent) = (now.AddMinutes(-10), now + (limit ?? TimeSpan.FromSeconds(30)), 0);
        var due = db.NotificationDeliveries.IgnoreQueryFilters().AsNoTracking()
            .Where(x => (tenantId == null || x.TenantId == tenantId)
                && ((x.Status == "Queued" || x.Status == "Failed") && x.Attempts < MaxAttempts && x.NextAttemptAt <= now
                    || x.Status == "Sending" && x.NextAttemptAt <= abandoned));
        var waiting = await due.GroupBy(x => x.TenantId).Select(g => new { g.Key, First = g.Min(x => x.NextAttemptAt) }).OrderBy(g => g.First).Select(g => g.Key).ToListAsync(cancellationToken);
        // One that was interrupted looks unchanged. It waits for the next pass.
        var seen = new HashSet<int>();
        while (waiting.Count > 0)
            foreach (var id in waiting.ToList())
            {
                var turn = (await due.Where(x => x.TenantId == id).OrderBy(x => x.NextAttemptAt).ThenBy(x => x.Id).Take(Turn).ToListAsync(cancellationToken)).Where(x => seen.Add(x.Id)).ToList();
                if (turn.Count == 0) waiting.Remove(id);
                foreach (var message in turn)
                {
                    if (DateTimeOffset.UtcNow > until) return sent;
                    await using var scope = scopes.For(message.TenantId);
                    try
                    {
                        if (await Dispatch(scope.ServiceProvider, message, cancellationToken)) sent++;
                    }
                    catch (Exception) when (!cancellationToken.IsCancellationRequested)
                    {
                        logger.LogWarning("Delivery {DeliveryId} interrupted; its claim will expire", message.Id);
                    }
                }
            }
        return sent;
    }

    // These providers cannot recognise a repeat, so a person decides whether to send again when the outcome is not known.
    static bool Unrepeatable(string channel) => channel is "WhatsApp" or "SMS";
    const string Uncertain = "No answer from the provider, so it may have arrived. Check before sending again.";

    static async Task<(bool Allowed, DateTimeOffset Due)> Permission(NestStayDbContext db, CommunicationService service,
        NotificationDelivery item, DateTimeOffset now, CancellationToken ct)
    {
        var due = now;
        if (item.Template == MessageTemplates.Platform)
            return (await db.Users.AnyAsync(u => u.Id == item.UserId && u.TenantId == item.TenantId && u.Role == "Owner" && !(u.LockoutEnd > now) && u.Email == item.Recipient, ct), now);
        if (item.UserId is int id)
        {
            var user = await service.Contacts().SingleOrDefaultAsync(c => c.UserId == id, ct);
            if (user == null || !await service.Authorized(user, item.PropertyId, ct)
                || CommunicationService.Address(item.Channel, user) != item.Recipient) return (false, now);
            var prefs = await db.Set<CommunicationPreference>().AsNoTracking().SingleOrDefaultAsync(p => p.UserId == id, ct);
            if (!CommunicationService.Consented(item.Channel, user, prefs)) return (false, now);
            due = MessageTemplates.NextAllowed(prefs, now);
        }
        else if (item.Channel == "Email")
        {
            // Existing jobs may predate user IDs in the queue. Honour opt-outs for those addresses too.
            var email = item.Recipient.ToUpperInvariant();
            var preferences = await (from p in db.Set<CommunicationPreference>().AsNoTracking() join u in db.Users on p.UserId equals u.Id
                where p.TenantId == u.TenantId && u.NormalizedEmail == email select p).ToListAsync(ct);
            if (preferences.Any(p => !p.Email)) return (false, now);
            foreach (var p in preferences) due = MessageTemplates.NextAllowed(p, due);
        }
        if (item.PropertyId != null && !await db.Properties.AnyAsync(p => p.Id == item.PropertyId && !p.IsArchived, ct)) return (false, now);
        if (item.Template != null)
        {
            var template = (await service.Templates(item.PropertyId, ct)).SingleOrDefault(t => t.Key == item.Template);
            if (template == null || !template.Channels.Split(',').Contains(item.Channel)) return (false, now);
        }
        return (true, due);
    }

    async Task<bool> Dispatch(IServiceProvider services, NotificationDelivery item, CancellationToken ct)
    {
        var context = services.GetRequiredService<NestStayDbContext>();
        var providers = services.GetRequiredService<IMessageProviders>();
        var communications = services.GetRequiredService<CommunicationService>();
        var now = DateTimeOffset.UtcNow;
        var rows = context.NotificationDeliveries.Where(x => x.Id == item.Id);
        var available = rows.Where(x => x.Status == item.Status && x.Attempts == item.Attempts && x.NextAttemptAt == item.NextAttemptAt);
        var (plans, fromPlatform) = (services.GetRequiredService<EntitlementService>(), item.Template == MessageTemplates.Platform);
        var plan = await plans.Current(ct);
        if (!fromPlatform && plan.Mode == AccessMode.Closed)
        {
            await available.ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "Suppressed").SetProperty(x => x.Error, "The workspace is not active."), ct);
            return false;
        }
        if (item.Attempts >= MaxAttempts || item.Status == "Sending" && Unrepeatable(item.Channel))
        {
            await Finish(context, available, item, "DeadLetter", Uncertain, ct);
            return false;
        }
        var (allowed, due) = await Permission(context, communications, item, now, ct);
        if (!allowed)
        {
            await available.ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "Suppressed").SetProperty(x => x.Error, "Contact or preferences changed."), ct);
            return false;
        }
        if (due > now)
        {
            await available.ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "Queued").SetProperty(x => x.NextAttemptAt, due), ct);
            return false;
        }
        if (!providers.Configured(item.Channel) || item.Channel == "WhatsApp" && !services.GetRequiredService<IWhatsAppProvider>().Mapped(item.Template))
        {
            await Finish(context, available, item, "Blocked", "Provider or approved template is not configured.", ct);
            return false;
        }

        var attempt = item.Attempts + 1;
        // Counted and claimed under the workspace lock, so messages sent at the same moment cannot pass the month's allowance together.
        var counted = item.Channel != "InApp" && !fromPlatform && plan.Terms.Notifications != null;
        int taken = 0;
        await using (var turn = counted ? await context.BeginExclusive(item.TenantId, ct) : null)
        {
            if (!counted || (await plans.Fresh(ct)).Terms.Notifications is not { } most || await plans.Used(Limit.Notifications, ct) < most)
                taken = await available.ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "Sending").SetProperty(x => x.Attempts, attempt).SetProperty(x => x.NextAttemptAt, now), ct);
            else taken = -1;
            if (turn != null) await turn.CommitAsync(ct);
        }
        if (taken == -1) { await Finish(context, available, item, "Blocked", "This month's messages in your plan are used.", ct); return false; }
        if (taken != 1) return false;
        var claimed = rows.Where(x => x.Status == "Sending" && x.Attempts == attempt);

        if (item.Channel == "InApp")
        {
            if (item.UserId == null) throw new InvalidOperationException("Missing recipient.");
            await using var transaction = await context.Database.BeginTransactionAsync(ct);
            if (await claimed.ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "Sent").SetProperty(x => x.SentAt, now).SetProperty(x => x.Error, ""), ct) != 1) return false;
            context.Notifications.Add(new Notification
            {
                Category = item.Template ?? "announcement", Page = item.Page ?? "", UserId = item.UserId,
                Title = item.Subject, Body = item.Body.Length > 1000 ? item.Body[..997] + "..." : item.Body
            });
            await context.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return true;
        }

        var brand = fromPlatform ? Brand.NestStay : await services.GetRequiredService<BrandingService>().Current(ct);
        Submission result;
        try { result = await providers.Submit(item, brand, ct); }
        catch (Exception error) when (!ct.IsCancellationRequested) { result = new(false, Unknown: error is OperationCanceledException); }
        // The message has left. What became of it is saved even if the person who pressed the button has gone.
        ct = CancellationToken.None;
        if (result.Unknown && Unrepeatable(item.Channel))
        {
            await Finish(context, claimed, item, "DeadLetter", Uncertain, ct);
            return false;
        }
        if (result.Accepted)
        {
            return await claimed.ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "Sent").SetProperty(x => x.SentAt, DateTimeOffset.UtcNow)
                .SetProperty(x => x.ProviderId, result.ProviderId).SetProperty(x => x.LastEventAt, (DateTimeOffset?)null).SetProperty(x => x.Error, ""), ct) == 1;
        }
        const string reason = "The provider did not accept the message.";
        if (attempt >= MaxAttempts) await Finish(context, claimed, item, "DeadLetter", reason, ct);
        else
        {
            var next = DateTimeOffset.UtcNow + AutomationService.Backoff(attempt);
            await claimed.ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "Failed").SetProperty(x => x.NextAttemptAt, next).SetProperty(x => x.Error, reason), ct);
        }
        logger.LogWarning("Delivery {DeliveryId} failed on attempt {Attempt}", item.Id, attempt);
        return false;
    }

    // A fallback is a separate, already deduplicated delivery. Activate it only if every primary failed.
    internal static async Task Finish(NestStayDbContext db, IQueryable<NotificationDelivery> claimed, NotificationDelivery item,
        string status, string reason, CancellationToken ct)
    {
        await using var transaction = await db.BeginExclusive(item.TenantId, ct);
        var updated = await claimed.ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, status).SetProperty(x => x.Error, reason)
            .SetProperty(x => x.LastEventAt, DateTimeOffset.UtcNow), ct);
        if (updated == 1 && item.Fallback != null && item.GroupKey != null)
        {
            var group = db.NotificationDeliveries.IgnoreQueryFilters().Where(x => x.TenantId == item.TenantId && x.GroupKey == item.GroupKey);
            if (!await group.AnyAsync(x => x.Status != "Standby" && x.Status != "Blocked" && x.Status != "DeadLetter" && x.Status != "Bounced" && x.Status != "Suppressed", ct))
                await group.Where(x => x.Status == "Standby" && x.Channel == item.Fallback).ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "Queued"), ct);
        }
        await transaction.CommitAsync(ct);
    }

    public const int RetryDays = 3;
    public async Task<int> RetryStuck()
    {
        var now = DateTimeOffset.UtcNow;
        var stuck = db.NotificationDeliveries.Where(x => x.Status == "Blocked" || x.Status == "Failed" || x.Status == "DeadLetter");
        // A reminder from last month would be wrong by now.
        var old = now.AddDays(-RetryDays);
        await stuck.Where(x => x.CreatedAt < old).ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "Suppressed").SetProperty(x => x.Error, $"Not sent. It was more than {RetryDays} days old."));
        return await stuck.Where(x => (x.Fallback == null || !db.NotificationDeliveries.Any(d => d.GroupKey == x.GroupKey && d.Channel == x.Fallback && d.Status != "Standby")))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "Queued").SetProperty(x => x.Attempts, 0).SetProperty(x => x.NextAttemptAt, now)
                .SetProperty(x => x.ProviderId, (string?)null).SetProperty(x => x.Error, ""));
    }
}

public sealed class AutomationScheduler(IServiceScopeFactory scopes, IConfiguration config, ILogger<AutomationScheduler> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Clamp(config.GetValue("Automation:IntervalSeconds", 300), 5, 3600)));
        try { while (await timer.WaitForNextTickAsync(stoppingToken)) await Pass(stoppingToken); }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    async Task Pass(CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var tenants = await scope.ServiceProvider.GetRequiredService<NestStayDbContext>().AutomationSettings.IgnoreQueryFilters().Where(x => x.Enabled).Select(x => x.TenantId).Distinct().ToListAsync(stoppingToken);
            var service = scope.ServiceProvider.GetRequiredService<AutomationService>();
            foreach (var tenantId in tenants)
                try { await service.RunDue(tenantId, stoppingToken); }
                // One workspace's failure must not stop the others.
                catch (Exception) when (!stoppingToken.IsCancellationRequested) { logger.LogError("Automation pass failed for tenant {TenantId}", tenantId); }
            await service.RunAlways(stoppingToken);
            await scope.ServiceProvider.GetRequiredService<Payments.GatewaySync>().RunAll(stoppingToken);
            await scope.ServiceProvider.GetRequiredService<PlatformPass>().RunAll(stoppingToken);
        }
        catch (Exception error) when (!stoppingToken.IsCancellationRequested) { logger.LogError("Automation pass failed ({Failure})", error.GetType().Name); }
    }
}

// Sends on its own, so that a provider that answers slowly does not hold up rent, late fees and the other work.
public sealed class MessageSender(IServiceScopeFactory scopes, IConfiguration config, ILogger<MessageSender> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Clamp(config.GetValue("Automation:IntervalSeconds", 300), 5, 60)));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<DeliveryService>().DispatchDue(stoppingToken, limit: TimeSpan.FromMinutes(5));
                }
                catch (Exception error) when (!stoppingToken.IsCancellationRequested) { logger.LogError("Sending messages failed ({Failure})", error.GetType().Name); }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
