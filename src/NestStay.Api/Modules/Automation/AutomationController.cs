using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Modules.Insights;
using NestStay.Api.Modules.Operations;
using NestStay.Api.Modules.Saas;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Automation;

public sealed class AutomationSettingsService(NestStayDbContext db, AutomationService automations, DeliveryService deliveries, ITenantContext tenant, AuditScope audit, EntitlementService entitlements)
{
    async Task Property(int? id)
    {
        if (id != null && !await db.Properties.AnyAsync(p => p.Id == id && !p.IsArchived)) throw ApiException.NotFound("Property not found.");
    }

    public async Task<object> Overview(int? propertyId)
    {
        await Property(propertyId);
        var properties = await db.Properties.Where(p => !p.IsArchived).OrderBy(p => p.Name).Select(p => new { p.Id, p.Name }).ToListAsync();
        var settings = await db.AutomationSettings.AsNoTracking().Where(x => x.ScopeId == (propertyId ?? 0)).ToListAsync();
        var history = db.AutomationRuns.AsNoTracking().Where(x => propertyId == null || x.ScopeId == propertyId);
        var runs = await history.OrderByDescending(x => x.Id).Take(30).Select(x => new { x.Id, x.Key, x.PeriodKey, x.Status, x.Attempts, x.Summary, x.CompletedAt, x.NextAttemptAt }).ToListAsync();
        var now = DateTimeOffset.UtcNow;
        var today = Clock.StartOf(Clock.Today);
        var recent = now.AddDays(-34);
        var windows = (await history.Where(x => x.ScopeId == (propertyId ?? 0) && x.CreatedAt >= recent).Select(x => new { x.Key, x.PeriodKey }).ToListAsync()).ToHashSet();
        // Runs that found nothing to do are kept in the history, but they are not work that was done.
        var work = await history.Where(x => x.Status == "Succeeded" && !x.Manual && x.Handled > 0 && x.CompletedAt >= today).GroupBy(x => x.Key).Select(g => new { g.Key, Runs = g.Count(), Handled = g.Sum(x => x.Handled) }).ToListAsync();
        var automations = AutomationService.Definitions.Where(d => propertyId == null || Schedule.Scoped(d.Key)).Select(d =>
        {
            var setting = settings.FirstOrDefault(s => s.Key == d.Key) ?? new AutomationSetting();
            var enabled = d.Always || setting.Enabled;
            var options = AutomationService.Options(setting.OptionsJson);
            var period = AutomationService.Period(d.Cadence, Schedule.Local(setting, now));
            var recipients = Schedule.Audiences(d.Key);
            return new
            {
                d.Key, d.Name, d.Description, cadence = d.Cadence.ToString(), monthly = d.Cadence == Cadence.Monthly, enabled, d.Always, setting.DueDay, setting.RunHour,
                setting.RunMinute, setting.TimeZone, options.Email, leadDays = options.LeadDays ?? Schedule.Lead(d.Key),
                propertySpecific = Schedule.Scoped(d.Key), channels = options.Channels ?? (options.Email ? new[] { "InApp", "Email" } : ["InApp"]),
                recipients = options.Recipients ?? (options.Email && recipients.Contains("OwnersAndResidents") ? "OwnersAndResidents" : recipients.FirstOrDefault() ?? "Owners"),
                channelOptions = Schedule.Channels(d.Key), recipientOptions = recipients,
                nextAt = enabled ? Schedule.Next(d, setting, now, windows.Contains(new { d.Key, PeriodKey = period })) : (DateTimeOffset?)null,
                d.CanEmail, targets = d.Key == MaintenanceService.EscalateKey ? MaintenanceService.ReadTargets(setting.OptionsJson) : null
            };
        }).ToArray();
        return new
        {
            properties, automations, runs,
            completedToday = work.Sum(w => w.Runs), handledToday = work.Sum(w => w.Handled),
            // An estimate from a fixed time for each kind of task. It never claims more than a working day.
            minutesSaved = Math.Min(480, work.Sum(w => w.Handled * AutomationService.Minutes(w.Key))),
            failed = await history.CountAsync(x => x.Status == "Failed" || x.Status == "DeadLetter"),
            upcoming = automations.Where(x => x.enabled).OrderBy(x => x.nextAt).Select(x => new { x.Name, x.nextAt })
        };
    }

    public async Task Save(string key, int? propertyId, AutomationPreference input)
    {
        await Property(propertyId);
        if (AutomationService.Definitions.SingleOrDefault(x => x.Key == key) is not { } definition) throw ApiException.NotFound("Automation not found.");
        if (definition.Always) throw ApiException.Conflict("This one is always on.");
        if (propertyId != null && !Schedule.Scoped(key)) throw ApiException.Invalid("This automation runs for the entire workspace.");
        if (input.DueDay is < 1 or > 28) throw ApiException.Invalid("Choose a due day from 1 to 28.");
        if (input.RunHour is < 0 or > 23 || input.RunMinute is < 0 or > 59) throw ApiException.Invalid("Choose a valid time.");
        if (input.Targets is { Valid: false }) throw ApiException.Invalid("Target times must be from 1 to 720 hours.");
        if (input.LeadDays is < 0 or > 90) throw ApiException.Invalid("Choose a reminder between 0 and 90 days ahead.");
        var audiences = Schedule.Audiences(key);
        var channels = audiences.Length > 0 ? input.Channels?.Distinct().ToArray() : null;
        if (channels is { Length: 0 } || channels?.Except(Schedule.Channels(key)).Any() == true) throw ApiException.Invalid("Choose a supported channel.");
        var recipients = channels == null ? null : input.Recipients ?? audiences.First();
        if (recipients != null && !audiences.Contains(recipients)) throw ApiException.Invalid("Choose supported recipients.");
        if ((key is "booking-confirmations" or "check-in-reminders") && recipients is "Residents" or "OwnersAndResidents" && !channels!.Contains("Email"))
            throw ApiException.Invalid("Include email to reach guests without portal accounts.");
        if (input.Enabled && PlanCatalog.IsAdvanced(key)) await entitlements.Require(PlanCatalog.AdvancedAutomation);
        var scope = propertyId ?? 0;
        // Overlapping schedules would send two reminders for the same event.
        if (input.Enabled && await db.AutomationSettings.AnyAsync(x => x.Key == key && x.Enabled && x.ScopeId != scope && (scope == 0 || x.ScopeId == 0)))
            throw ApiException.Conflict("Turn off the overlapping workspace or property schedule first.");
        var setting = await db.AutomationSettings.SingleOrDefaultAsync(x => x.Key == key && x.ScopeId == scope);
        if (setting == null) db.AutomationSettings.Add(setting = new AutomationSetting { Key = key, ScopeId = scope });
        // Choosing channels for the first time starts from now as well. Settings from before channels existed have already told people about what came earlier.
        if (input.Enabled && (!setting.Enabled || channels != null && AutomationService.Options(setting.OptionsJson).Channels == null)) setting.EnabledAt = DateTimeOffset.UtcNow;
        (setting.Enabled, setting.DueDay, setting.RunHour, setting.RunMinute, setting.TimeZone) = (input.Enabled, input.DueDay, input.RunHour, input.RunMinute, Schedule.Zone(input.TimeZone).Id);
        setting.OptionsJson = key == MaintenanceService.EscalateKey
            ? JsonSerializer.Serialize(input.Targets ?? MaintenanceService.ReadTargets(setting.OptionsJson), JsonSerializerOptions.Web)
            : JsonSerializer.Serialize(new AutomationOptions(channels?.Contains("Email") ?? input.Email, input.LeadDays ?? Schedule.Lead(key), channels, recipients), JsonSerializerOptions.Web);
        audit.Details = $"{key}, scope {scope}, {(input.Enabled ? "enabled" : "disabled")}, {input.RunHour:D2}:{input.RunMinute:D2} {setting.TimeZone}, {recipients}, {string.Join(",", channels ?? [])}";
        await entitlements.Within(Limit.Automations, () => db.SaveChangesAsync());
    }

    public async Task RunNow(string key, int? propertyId, CancellationToken cancellationToken)
    {
        await Property(propertyId);
        var always = AutomationService.Definitions.Any(d => d.Key == key && d.Always);
        var setting = always && propertyId == null ? new AutomationSetting { TenantId = tenant.TenantId, Key = key, Enabled = true } :
            await db.AutomationSettings.AsNoTracking().SingleOrDefaultAsync(x => x.ScopeId == (propertyId ?? 0) && x.Key == key && x.Enabled, cancellationToken)
            ?? throw ApiException.Conflict("Turn this automation on before running it.");
        if (!always && PlanCatalog.IsAdvanced(key)) await entitlements.Require(PlanCatalog.AdvancedAutomation, cancellationToken);
        db.AuditEntries.Add(new AuditEntry { Action = "Run now", Entity = "automations", UserId = tenant.UserId, Details = $"{key}, scope {setting.ScopeId}" });
        await db.SaveChangesAsync(cancellationToken);
        await automations.Run(tenant.TenantId, setting, cancellationToken, manual: true);
        await deliveries.DispatchDue(cancellationToken, tenant.TenantId);
    }

    public async Task Retry(int id)
    {
        var run = await db.AutomationRuns.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id) ?? throw ApiException.NotFound();
        await Property(run.ScopeId == 0 ? null : run.ScopeId);
        if (!AutomationService.Definitions.Any(d => d.Key == run.Key && d.Always) &&
            !await db.AutomationSettings.AnyAsync(x => x.Key == run.Key && x.ScopeId == run.ScopeId && x.Enabled))
            throw ApiException.Conflict("Enable the automation before retrying it.");
        var changed = await db.AutomationRuns.Where(x => x.Id == id && (x.Status == "DeadLetter" || x.Status == "Failed"))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "Pending").SetProperty(x => x.Attempts, 0)
                .SetProperty(x => x.NextAttemptAt, (DateTimeOffset?)null).SetProperty(x => x.Manual, true));
        if (changed == 0) throw ApiException.Conflict("Only a failed run may be retried.");
        audit.Details = $"{run.Key} {run.PeriodKey}, prior attempts {run.Attempts}";
    }

    public IQueryable<RunRow> Runs(ListQuery query)
    {
        var rows = db.AutomationRuns.AsNoTracking();
        if (query.PropertyId is int id) rows = rows.Where(x => x.ScopeId == id);
        if (query.Status is { Length: > 0 } status) rows = status switch { "Problem" => rows.Where(x => x.Status == "Failed" || x.Status == "DeadLetter"), "Did something" => rows.Where(x => x.Handled > 0), _ => rows.Where(x => x.Status == status) };
        if (query.Term is { } term) rows = rows.Where(x => x.Key.Contains(term) || x.PeriodKey.Contains(term) || x.Summary.ToLower().Contains(term));
        rows = query.Sort switch { "key" => rows.By(x => x.Key, query.Descending).ThenByDescending(x => x.Id), "status" => rows.By(x => x.Status, query.Descending).ThenByDescending(x => x.Id), "attempts" => rows.By(x => x.Attempts, query.Descending).ThenByDescending(x => x.Id), _ => rows.OrderByDescending(x => x.Id) };
        return rows.Select(x => new RunRow { Id = x.Id, PropertyId = x.ScopeId == 0 ? null : x.ScopeId, Key = x.Key, PeriodKey = x.PeriodKey, Status = x.Status, Attempts = x.Attempts, Summary = x.Summary, Handled = x.Handled, Manual = x.Manual, StartedAt = x.StartedAt, CompletedAt = x.CompletedAt, NextAttemptAt = x.NextAttemptAt });
    }

    public IQueryable<DeliveryRow> Deliveries(ListQuery query)
    {
        var rows = db.NotificationDeliveries.AsNoTracking();
        if (query.PropertyId is int id) rows = rows.Where(x => x.PropertyId == id);
        if (query.Status is { Length: > 0 } status)
        {
            // "SMS problems" is what an alert about one channel opens.
            var channel = status.EndsWith(" problems") ? status[..^9] : null;
            rows = channel != null ? rows.Where(x => x.Channel == channel && (x.Status == "Failed" || x.Status == "Blocked" || x.Status == "DeadLetter" || x.Status == "Bounced")) : rows.Where(x => x.Status == status);
        }
        if (query.Term is { } term) rows = rows.Where(x => x.Recipient.ToLower().Contains(term) || x.Subject.ToLower().Contains(term) || db.Users.Any(u => u.Id == x.UserId && u.Name.ToLower().Contains(term)));
        rows = query.Sort switch { "status" => rows.By(x => x.Status, query.Descending).ThenByDescending(x => x.Id), "recipient" => rows.By(x => x.Recipient, query.Descending).ThenByDescending(x => x.Id), _ => rows.OrderByDescending(x => x.Id) };
        return rows.Select(x => new DeliveryRow { Id = x.Id, Channel = x.Channel, Template = x.Template, Recipient = x.Recipient, Person = db.Users.Where(u => u.Id == x.UserId).Select(u => u.Name).FirstOrDefault(), Subject = x.Subject, Status = x.Status, Attempts = x.Attempts, Error = x.Error, CreatedAt = x.CreatedAt, SentAt = x.SentAt });
    }

    public IQueryable<NotificationRow> Notifications(ListQuery query)
    {
        var rows = Mine.AsNoTracking();
        if (query.Status == "Unread") rows = rows.Where(x => x.ReadAt == null);
        if (query.Term is { } term) rows = rows.Where(x => x.Title.ToLower().Contains(term) || x.Body.ToLower().Contains(term));
        return rows.OrderByDescending(x => x.Id).Select(x => new NotificationRow { Id = x.Id, Category = x.Category, Title = x.Title, Body = x.Body, CreatedAt = x.CreatedAt, ReadAt = x.ReadAt, Page = x.Page });
    }

    // Notices for the workspace, and the owner's own. Other people's are theirs.
    IQueryable<Notification> Mine => db.Notifications.Where(x => x.UserId == tenant.UserId || x.UserId == null && StaffPermissions.IsOwner(tenant.Role));
    public Task<int> Unread() => Mine.CountAsync(x => x.ReadAt == null);

    public async Task MarkRead()
    {
        var now = DateTimeOffset.UtcNow;
        await Mine.Where(x => x.ReadAt == null).ExecuteUpdateAsync(set => set.SetProperty(x => x.ReadAt, now));
    }
}

[ApiController, Route("api/automations"), Authorize(Roles = Access.Owners)]
[Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("integrations")]
public sealed class AutomationController(AutomationSettingsService settings, DeliveryService deliveries, ITenantContext tenant) : ControllerBase
{
    [HttpGet] public async Task<IActionResult> Overview(int? propertyId) => Ok(await settings.Overview(propertyId));
    [HttpPost("runs/{id:int}/retry"), Transactional("Retry", "automations")] public async Task<IActionResult> RetryRun(int id) { await settings.Retry(id); return Accepted(); }
    [HttpPut("{key}"), Transactional("Configure", "automations")] public async Task<IActionResult> Save(string key, AutomationPreference input, int? propertyId) { await settings.Save(key, propertyId, input); return NoContent(); }
    [HttpPost("{key}/run")] public async Task<IActionResult> Run(string key, int? propertyId, CancellationToken cancellationToken) { await settings.RunNow(key, propertyId, cancellationToken); return NoContent(); }
    [HttpGet("runs")] public Task<IActionResult> Runs([FromQuery] ListQuery query, CancellationToken cancellationToken) => settings.Runs(query).ToResult(query, "automation-runs", cancellationToken);
    [HttpGet("deliveries")] public Task<IActionResult> Deliveries([FromQuery] ListQuery query, CancellationToken cancellationToken) => settings.Deliveries(query).ToResult(query, "deliveries", cancellationToken);
    [HttpPost("deliveries/retry")]
    public async Task<IActionResult> Retry(CancellationToken cancellationToken)
    {
        var queued = await deliveries.RetryStuck();
        return Ok(new { queued, sent = await deliveries.DispatchDue(cancellationToken, tenant.TenantId) });
    }
}

[ApiController, Route("api/notifications")]
public sealed class NotificationsController(AutomationSettingsService settings, ActionCenterService actions) : ControllerBase
{
    // Managers see the alerts for their properties. Automation messages cover the whole workspace, so only owners get those.
    [Authorize(Roles = Access.Management), HttpGet("summary")]
    public async Task<IActionResult> Summary() => Ok(new { alerts = await actions.Alerts(null), unread = await settings.Unread() });

    [Authorize(Roles = Access.Owners), HttpGet]
    public async Task<IActionResult> List([FromQuery] ListQuery query, CancellationToken cancellationToken)
    {
        query.Page ??= 1;
        query.PageSize ??= 20;
        var page = await settings.Notifications(query).ToPage(query, cancellationToken);
        return Ok(new { unread = await settings.Unread(), page.Page, page.PageSize, page.Total, page.Items });
    }

    [Authorize(Roles = Access.Owners), HttpPost("read"), Saas.OpenWhenExpired] public async Task<IActionResult> MarkRead() { await settings.MarkRead(); return NoContent(); }
}

public sealed record AutomationPreference(bool Enabled, int DueDay = 5, int RunHour = 6, bool Email = false, MaintenanceTargets? Targets = null,
    string TimeZone = "Asia/Kolkata", int RunMinute = 0, int? LeadDays = null, string[]? Channels = null, string? Recipients = null);
public sealed class RunRow
{
    public int? PropertyId { get; init; }
    public int Id { get; init; }
    public string Key { get; init; } = "";
    public string PeriodKey { get; init; } = "";
    public string Status { get; init; } = "";
    public int Attempts { get; init; }
    public string Summary { get; init; } = "";
    public int Handled { get; init; }
    public bool Manual { get; init; }
    public DateTimeOffset? StartedAt { get; init; }
    public DateTimeOffset? CompletedAt { get; init; }
    public DateTimeOffset? NextAttemptAt { get; init; }
}
public sealed class DeliveryRow
{
    public int Id { get; init; }
    public string Channel { get; init; } = "";
    public string? Template { get; init; }
    public string Recipient { get; init; } = "";
    public string? Person { get; init; }
    public string Subject { get; init; } = "";
    public string Status { get; init; } = "";
    public int Attempts { get; init; }
    public string Error { get; init; } = "";
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? SentAt { get; init; }
}
public sealed class NotificationRow
{
    public int Id { get; init; }
    public string Category { get; init; } = "";
    public string Title { get; init; } = "";
    public string Body { get; init; } = "";
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? ReadAt { get; init; }
    public string Page { get; init; } = "";
}
