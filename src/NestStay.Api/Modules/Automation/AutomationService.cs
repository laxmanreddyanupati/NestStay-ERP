using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Modules.Billing;
using NestStay.Api.Modules.Insights;
using NestStay.Api.Modules.Bookings;
using NestStay.Api.Modules.Operations;
using NestStay.Api.Modules.Properties;
using NestStay.Api.Modules.Residents;
using NestStay.Api.Modules.Saas;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Automation;

public enum Cadence { Monthly, Weekly, Daily, Frequent }
// Always: part of how the product works, so there is nothing to switch on.
public sealed record AutomationDefinition(string Key, string Name, string Description, Cadence Cadence, bool Always = false, bool CanEmail = false);
public sealed record AutomationOptions(bool Email = false, int? LeadDays = null, string[]? Channels = null, string? Recipients = null);

public sealed class AutomationService(IServiceScopeFactory scopes, ILogger<AutomationService> logger)
{
    public const int MaxAttempts = 3;
    public const string ExpiryKey = "reservation-expiry", MovesKey = "scheduled-moves";
    public static readonly AutomationDefinition[] Definitions =
    [
        new("rent-invoices", "Monthly rent invoices", "Creates each resident's rent invoice when their billing period starts, with their services and discounts.", Cadence.Daily),
        new("payment-reminders", "Overdue rent reminder", "Lists overdue rent for you. Can also email each resident who has overdue rent.", Cadence.Daily, CanEmail: true),
        new("daily-summary", "Daily business summary", "Summarises yesterday's admissions and collections, with today's occupancy and open issues. Can also be emailed to you.", Cadence.Daily, CanEmail: true),
        new("vacancy-alert", "Vacant bed notice", "Tells you when beds are available to allocate.", Cadence.Daily),
        new(MaintenanceService.AssignKey, "Maintenance assignment", "Gives each new request to a maintenance staff member who is working, knows that kind of problem and has the least open work.", Cadence.Frequent),
        new(MaintenanceService.EscalateKey, "Maintenance escalation", "Flags requests that pass their target time and tells you once for each.", Cadence.Frequent),
        new(ExpiryKey, "Reservation expiry", "Frees beds whose reservation has ended and puts the booking back on your follow-up list.", Cadence.Frequent, Always: true),
        new(MovesKey, "Scheduled moves", "Moves residents to their new bed on the agreed day.", Cadence.Frequent, Always: true),
        new("booking-follow-ups", "Booking follow-ups", "Lists the enquiries to contact today.", Cadence.Daily),
        new("check-in-reminders", "Upcoming check-ins", "Lists people due to move in over the next three days.", Cadence.Daily),
        new("onboarding-alerts", "Unfinished registrations", "Lists invitations that are unanswered, expired or waiting for your review.", Cadence.Daily),
        new("document-alerts", "Documents to check", "Tells you how many documents are waiting to be verified.", Cadence.Daily),
        new("checkout-reminders", "Upcoming check-outs", "Lists residents leaving in the next seven days, and anyone past their date.", Cadence.Daily),
        new("vacancy-forecast", "Upcoming vacancies", "Lists beds with a confirmed leaving date in the next 30 days.", Cadence.Daily),
        new("waitlist-matches", "Waiting list matches", "Tells you when a free bed suits someone on the waiting list. Can also email that person.", Cadence.Daily, CanEmail: true),
        new("weekly-summary", "Weekly business summary", "Sends the last seven days of activity every Monday.", Cadence.Weekly),
        new("monthly-summary", "Monthly business summary", "Reports the previous calendar month on the first day of each month.", Cadence.Monthly),
        new("agreement-expiry", "Agreement expiry", "Reminds you or the resident when an agreement is ending.", Cadence.Daily),
        .. EventNotices.Definitions,
        .. FinanceAutomations.Definitions, .. OperationsAutomations.Definitions
    ];

    // One key per run window. The unique index on it is what makes a window run at most once.
    public static string Period(Cadence cadence, DateTime india) => cadence switch
    {
        Cadence.Monthly => india.ToString("yyyy-MM"),
        Cadence.Weekly => india.Date.AddDays(-((int)india.DayOfWeek + 6) % 7).ToString("yyyy-MM-dd"),
        Cadence.Daily => india.ToString("yyyy-MM-dd"),
        _ => india.ToString("yyyy-MM-ddTHH:") + (india.Minute / 15 * 15).ToString("D2")
    };

    public static bool IsDue(AutomationDefinition definition, AutomationSetting setting, DateTime india) => definition.Cadence == Cadence.Frequent ||
        definition.Cadence == Cadence.Weekly && india.DayOfWeek != DayOfWeek.Monday ||
        definition.Cadence == Cadence.Monthly && india.Day > 1 ||
        india.Hour * 60 + india.Minute >= setting.RunHour * 60 + setting.RunMinute;

    // The window to run now, or null when it is not time yet. A daily job set for the late evening can have no pass between its time and
    // midnight, so for a few hours the evening before is still open. Jobs set for the daytime simply run again the next day.
    public static string? Due(AutomationDefinition definition, AutomationSetting setting, DateTime local, DateTime? enabled = null)
    {
        if (IsDue(definition, setting, local)) return Period(definition.Cadence, local);
        if (definition.Cadence != Cadence.Daily) return null;
        var evening = local.Date.AddDays(-1).AddMinutes(setting.RunHour * 60 + setting.RunMinute);
        return local - evening <= TimeSpan.FromHours(6) && (enabled == null || enabled <= evening) ? Period(Cadence.Daily, evening) : null;
    }

    // The day a window began. A report covers the time before it, whenever it is made and however often it is tried again.
    public static DateOnly Began(string period) => period.Length == 7 ? DateOnly.ParseExact(period + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture) : DateOnly.ParseExact(period[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture);

    public async Task RunDue(int tenantId, CancellationToken cancellationToken)
    {
        List<AutomationSetting> settings;
        await using (var scope = Scope(tenantId))
        {
            var db = Db(scope);
            settings = await db.AutomationSettings.AsNoTracking().Where(x => x.Enabled && (x.ScopeId == 0 || db.Properties.Any(p => p.Id == x.ScopeId && !p.IsArchived))).ToListAsync(cancellationToken);
        }
        foreach (var setting in settings)
            if (Definitions.SingleOrDefault(x => x.Key == setting.Key) is { } definition && Due(definition, setting, Schedule.Local(setting, DateTimeOffset.UtcNow), Schedule.Local(setting, setting.EnabledAt ?? setting.CreatedAt)) is { } period)
                await Try(tenantId, setting, cancellationToken, period);
    }

    // One job that cannot start must not keep the others, or other workspaces, from running.
    async Task Try(int tenantId, AutomationSetting setting, CancellationToken cancellationToken, string? period = null, bool manual = false)
    {
        try { await Run(tenantId, setting, cancellationToken, period, manual); }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested) { logger.LogError("Automation {Key} could not start for tenant {TenantId} ({Failure})", setting.Key, tenantId, error.GetType().Name); }
    }

    // The work that never needs switching on, for workspaces that have any waiting.
    public async Task RunAlways(CancellationToken cancellationToken)
    {
        await RetryDue(cancellationToken);
        List<(int Tenant, string Key)> waiting;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var (db, now, today) = (Db(scope), DateTimeOffset.UtcNow, Clock.Today);
            waiting = [.. (await db.BedHolds.IgnoreQueryFilters().Where(h => h.ExpiresAt <= now).Select(h => h.TenantId).Distinct().ToListAsync(cancellationToken)).Select(t => (t, ExpiryKey)),
                .. (await (from t in db.Transfers.IgnoreQueryFilters() join r in db.Records.IgnoreQueryFilters() on t.RecordId equals r.Id where r.Status == "Scheduled" && t.CompletedAt == null && t.EffectiveOn <= today select t.TenantId).Distinct().ToListAsync(cancellationToken)).Select(t => (t, MovesKey)),
                .. (await BookService.DueWorkspaces(db, today).ToListAsync(cancellationToken)).Select(t => (t, FinanceAutomations.RecurringKey))];
        }
        foreach (var (tenantId, key) in waiting)
            await Try(tenantId, new AutomationSetting { TenantId = tenantId, Key = key, Enabled = true }, cancellationToken);
    }

    // A retry can fall in another window or even on another day. Keep the original
    // unique period, while rechecking the current rules, permissions and source state.
    async Task RetryDue(CancellationToken ct)
    {
        await using var batch = scopes.CreateAsyncScope();
        var db = Db(batch);
        var now = DateTimeOffset.UtcNow;
        var stale = now.AddMinutes(-10);
        var pending = await db.AutomationRuns.IgnoreQueryFilters().AsNoTracking()
            .Where(x => (x.Status == "Failed" && x.NextAttemptAt <= now && x.Attempts < MaxAttempts ||
                         x.Status == "Pending" || x.Status == "Running" && x.StartedAt < stale)
                // A workspace that is stopped waits without taking a place.
                && !db.TenantProfiles.IgnoreQueryFilters().Any(p => p.TenantId == x.TenantId && p.Status != "Active")
                && (x.Key == ExpiryKey || x.Key == MovesKey || x.Key == FinanceAutomations.RecurringKey ||
                    db.AutomationSettings.IgnoreQueryFilters().Any(s => s.TenantId == x.TenantId && s.ScopeId == x.ScopeId && s.Key == x.Key && s.Enabled)))
            .OrderBy(x => x.Id).Take(100).ToListAsync(ct);
        foreach (var run in pending)
        {
            await using var scope = Scope(run.TenantId);
            var setting = await Db(scope).AutomationSettings.AsNoTracking().SingleOrDefaultAsync(s => s.Key == run.Key && s.ScopeId == run.ScopeId && s.Enabled, ct);
            if (setting == null && Definitions.Any(d => d.Key == run.Key && d.Always))
                setting = new AutomationSetting { TenantId = run.TenantId, Key = run.Key, Enabled = true };
            if (setting != null) await Try(run.TenantId, setting, ct, run.PeriodKey, run.Manual);
        }
    }

    public async Task Run(int tenantId, AutomationSetting setting, CancellationToken cancellationToken, string? retryPeriod = null, bool manual = false)
    {
        if (Definitions.SingleOrDefault(x => x.Key == setting.Key) is not { } definition) return;
        // A workspace that is stopped, or whose plan has ended, keeps its settings. Nothing runs until it is open again.
        await using (var asked = Scope(tenantId))
        {
            var plan = await asked.ServiceProvider.GetRequiredService<EntitlementService>().Current(cancellationToken);
            if (plan.Mode != AccessMode.Open || !definition.Always && PlanCatalog.IsAdvanced(setting.Key) && !plan.Has(PlanCatalog.AdvancedAutomation)) return;
        }
        var period = retryPeriod ?? Period(definition.Cadence, Schedule.Local(setting, DateTimeOffset.UtcNow));
        if (await Claim(tenantId, setting.Key, setting.ScopeId, period, manual, cancellationToken) is not { } claim) return;
        try
        {
            await using var scope = Scope(tenantId);
            var db = Db(scope);
            // The work and its success marker commit together, so a retry never repeats completed work.
            await using var transaction = await db.BeginExclusive(tenantId, cancellationToken);
            // Fence a worker that resumed after its lease expired. Keep the row locked until commit.
            var owns = await db.AutomationRuns.Where(x => x.Id == claim.RunId && x.Status == "Running" && x.Attempts == claim.Attempt)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.StartedAt, DateTimeOffset.UtcNow), cancellationToken);
            if (owns != 1) return;
            var run = await db.AutomationRuns.SingleAsync(x => x.Id == claim.RunId, cancellationToken);
            if (!definition.Always && (!await db.AutomationSettings.AnyAsync(x => x.Id == setting.Id && x.Enabled && x.OptionsJson == setting.OptionsJson && x.EnabledAt == setting.EnabledAt, cancellationToken)
                || setting.ScopeId != 0 && !await db.Properties.AnyAsync(p => p.Id == setting.ScopeId && !p.IsArchived, cancellationToken)))
            {
                run.Status = "Skipped";
                run.Summary = "Configuration changed or property archived.";
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return;
            }
            var summary = await Execute(scope.ServiceProvider, db, setting, period, cancellationToken);
            (run.Status, run.Summary, run.Handled, run.CompletedAt, run.NextAttemptAt) = ("Succeeded", summary, Handled(summary), DateTimeOffset.UtcNow, null);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            logger.LogInformation("Automation {Key} finished for tenant {TenantId}: {Summary}", setting.Key, tenantId, summary);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            logger.LogError("Automation {Key} failed for tenant {TenantId}, attempt {Attempt} ({Failure})", setting.Key, tenantId, claim.Attempt, error.GetType().Name);
            await using var scope = Scope(tenantId);
            var db = Db(scope);
            var final = claim.Attempt >= MaxAttempts;
            var next = final ? (DateTimeOffset?)null : DateTimeOffset.UtcNow + Backoff(claim.Attempt);
            var status = final ? "DeadLetter" : "Failed";
            var message = final ? "Automatic retries exhausted. Review the cause before retrying." : "Failed. It will be retried.";
            await using var transaction = await db.BeginExclusive(tenantId, cancellationToken);
            if (await db.AutomationRuns.Where(x => x.Id == claim.RunId && x.Status == "Running" && x.Attempts == claim.Attempt)
                .ExecuteUpdateAsync(set => set.SetProperty(x => x.Status, status).SetProperty(x => x.NextAttemptAt, next).SetProperty(x => x.Summary, message), cancellationToken) == 1)
            {
                if (claim.Attempt == 1 || final) db.Notifications.Add(new Notification { Category = "automation-failure", Title = definition.Name, Body = message, Page = "Automations" });
                db.AuditEntries.Add(new AuditEntry { Action = status, Entity = "automations", EntityId = claim.RunId, Details = $"{setting.Key}, attempt {claim.Attempt}, {error.GetType().Name}" });
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
        }
    }

    // Every result starts with how many things were dealt with, or says that a report was made.
    public static int Handled(string summary)
    {
        var digits = new string([.. summary.TakeWhile(char.IsAsciiDigit)]);
        return digits != "" ? int.Parse(digits) : summary.EndsWith("posted") || summary.EndsWith("reported") ? 1 : 0;
    }

    // What one of these takes by hand, in minutes. A rough guess, and shown as one.
    public static int Minutes(string key) => key switch
    {
        "rent-invoices" or "late-fees" or "recurring-expenses" or "service-schedules" or "housekeeping-tasks" or "scheduled-moves" => 3,
        "daily-summary" or "weekly-summary" or "monthly-summary" or "collection-summary" or "monthly-finance" or "purchase-plan" => 15,
        "maintenance-assignment" or "payment-reminders" or "payment-due-soon" or "payment-receipts" => 2,
        _ => 1
    };

    // 5, 10, 20 minutes...
    public static TimeSpan Backoff(int attempt) => TimeSpan.FromMinutes(5 * Math.Pow(2, Math.Max(0, attempt - 1)));

    // Reserves this window for this process. Null means it is done, waiting to retry, or taken by another instance.
    async Task<(int RunId, int Attempt)?> Claim(int tenantId, string key, int scopeId, string period, bool manual, CancellationToken cancellationToken)
    {
        await using var scope = Scope(tenantId);
        var db = Db(scope);
        var now = DateTimeOffset.UtcNow;
        var run = await db.AutomationRuns.AsNoTracking().SingleOrDefaultAsync(x => x.Key == key && x.ScopeId == scopeId && x.PeriodKey == period, cancellationToken);
        if (run == null)
        {
            db.AutomationRuns.Add(run = new AutomationRun { Key = key, ScopeId = scopeId, PeriodKey = period, Manual = manual });
            try { await db.SaveChangesAsync(cancellationToken); }
            catch (DbUpdateException error) when (DatabaseErrors.IsConflict(error)) { return null; }
        }
        // A run left "Running" for ten minutes belonged to a process that stopped.
        var retryable = run.Status == "Pending" || run.Status == "Failed" && run.NextAttemptAt <= now || run.Status == "Running" && run.StartedAt < now.AddMinutes(-10);
        if (retryable && run.Status == "Running" && run.Attempts >= MaxAttempts)
        {
            if (await db.AutomationRuns.Where(x => x.Id == run.Id && x.Status == "Running" && x.StartedAt == run.StartedAt)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "DeadLetter").SetProperty(x => x.Summary, "Worker stopped during final attempt."), cancellationToken) == 1)
            {
                db.Notifications.Add(new Notification { Category = "automation-failure", Title = "Automation stopped", Body = key, Page = "Automations" });
                await db.SaveChangesAsync(cancellationToken);
            }
        }
        if (!retryable || run.Attempts >= MaxAttempts) return null;
        var claimed = await db.AutomationRuns.Where(x => x.Id == run.Id && x.Status == run.Status && x.Attempts == run.Attempts)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.Status, "Running").SetProperty(x => x.Attempts, run.Attempts + 1).SetProperty(x => x.StartedAt, now), cancellationToken);
        return claimed == 1 ? (run.Id, run.Attempts + 1) : null;
    }

    static async Task<string> Execute(IServiceProvider services, NestStayDbContext db, AutomationSetting setting, string period, CancellationToken cancellationToken)
    {
        var today = Clock.Today;
        var options = Options(setting.OptionsJson);
        int? property = setting.ScopeId == 0 ? null : setting.ScopeId;
        var lead = options.LeadDays ?? Schedule.Lead(setting.Key);
        if (EventNotices.IsEvent(setting.Key) || setting.Key is "agreement-expiry" or "weekly-summary" or "monthly-summary" ||
            options.Channels != null && setting.Key is ("daily-summary" or "payment-reminders" or "payment-due-soon" or "payment-receipts" or "checkout-reminders" or "check-in-reminders"))
            return await services.GetRequiredService<EventNotices>().Execute(setting, period, options, property, cancellationToken);
        void Post(string title, string body) => db.Notifications.Add(new Notification { Category = setting.Key, Title = title, Body = body.Length > 1000 ? body[..997] + "..." : body });
        // The dedupe key ties each message to this window, so a retried run cannot queue it twice.
        void Email(string to, string subject, string body, string purpose) => db.NotificationDeliveries.Add(new NotificationDelivery
        {
            Channel = "Email", PropertyId = property, Recipient = to, Subject = subject, Body = body.Length > 2000 ? body[..2000] : body, NextAttemptAt = DateTimeOffset.UtcNow, DedupeKey = $"{setting.Key}:{setting.ScopeId}:{period}:{purpose}"
        });
        switch (setting.Key)
        {
            case "rent-invoices":
                var run = services.GetRequiredService<RentRun>();
                var added = (await run.Create(await run.Plan(new(new DateOnly(today.Year, today.Month, 1), today, null, setting.DueDay, property, NeverLate: true), cancellationToken), cancellationToken)).Count;
                if (added > 0) Post("Rent invoices created", $"{added} invoice{(added == 1 ? "" : "s")} for {today:MMMM yyyy}.");
                return $"{added} invoice(s) created";

            case "payment-reminders":
                var overdue = await db.Invoices.Where(i => i.DueDate < today && (property == null || i.Resident!.Room!.PropertyId == property)).Select(i => new { i.ResidentId, i.Resident!.Name, i.Resident.Email, i.Resident.Status, Balance = i.Amount - (i.Payments.Sum(p => (decimal?)p.Amount) ?? 0m) })
                    .Where(x => x.Balance > 0).ToListAsync(cancellationToken);
                if (overdue.Count == 0) return "No overdue rent";
                Post("Rent is overdue", $"{overdue.Count} overdue invoice{(overdue.Count == 1 ? "" : "s")}, INR {overdue.Sum(x => x.Balance):N2} outstanding.");
                var emailed = 0;
                if (options.Email)
                    foreach (var person in overdue.Where(x => x.Status == "Active" && !string.IsNullOrWhiteSpace(x.Email)).GroupBy(x => x.ResidentId))
                    {
                        var first = person.First();
                        Email(first.Email!, "Rent reminder", $"{MailText.Greeting(first.Name)}\n\nOur records show INR {person.Sum(x => x.Balance):N2} of rent is overdue. Please pay your property directly. If you have already paid, contact your property manager.", $"resident-{person.Key}");
                        emailed++;
                    }
                return $"{overdue.Count} overdue invoice(s)" + (options.Email ? $", {emailed} email(s) queued" : "");

            case "daily-summary":
                var day = Began(period).AddDays(-1);
                var rows = await services.GetRequiredService<ActionCenterService>().DailySummary(property, day);
                var text = string.Join("\n", rows.Select(r => $"{r.Label}: {r.Value}"));
                Post($"Daily summary for {day:dd MMM}", string.Join(" · ", rows.Select(r => $"{r.Label}: {r.Value}")));
                if (options.Email)
                    foreach (var owner in await db.Users.Where(u => u.Role == "Owner" && u.TenantId == setting.TenantId && u.Email != null).Select(u => new { u.Id, u.Email }).ToListAsync(cancellationToken))
                        Email(owner.Email!, $"NestStay summary for {day:dd MMM yyyy}", text, $"owner-{owner.Id}");
                return "Summary posted";

            case "vacancy-alert":
                var free = await db.Rooms.Where(r => !r.IsArchived && !r.Property!.IsArchived && (property == null || r.PropertyId == property))
                    .Select(r => new { Property = r.Property!.Name, Free = r.Capacity - r.Residents.Count(x => x.Status == "Active") - db.BedHolds.Count(h => h.RoomId == r.Id) }).Where(x => x.Free > 0).ToListAsync(cancellationToken);
                var vacant = free.Sum(x => x.Free);
                if (vacant > 0) Post("Beds available", $"{vacant} bed{(vacant == 1 ? "" : "s")} can be allocated: " + string.Join(", ", free.GroupBy(x => x.Property).Select(g => $"{g.Key} {g.Sum(x => x.Free)}")) + ".");
                return $"{vacant} vacant bed(s)";

            case MaintenanceService.AssignKey:
                var assigned = await services.GetRequiredService<MaintenanceService>().AssignWaiting(cancellationToken);
                if (assigned > 0) Post("Maintenance assigned", $"{assigned} waiting request{(assigned == 1 ? "" : "s")} given to staff.");
                return $"{assigned} request(s) assigned";

            case MaintenanceService.EscalateKey:
                var late = await services.GetRequiredService<MaintenanceService>().EscalateLate(cancellationToken);
                if (late.Count > 0) Post("Maintenance is running late", $"{late.Count} request{(late.Count == 1 ? " has" : "s have")} passed the target time: {string.Join(", ", late.Take(10))}.");
                return $"{late.Count} request(s) escalated";

            case ExpiryKey:
                var lapsed = await db.ReleaseExpired(setting.TenantId);
                if (lapsed.Count > 0) Post("Reservations ended", $"{Count(lapsed.Count, "bed is", "beds are")} free again: {Names(lapsed)}.");
                return $"{lapsed.Count} reservation(s) ended";

            case MovesKey:
                var moved = await services.GetRequiredService<MoveService>().CompleteDue(cancellationToken);
                if (moved > 0) Post("Residents moved", $"{Count(moved, "planned move was", "planned moves were")} completed today.");
                return $"{moved} move(s) completed";

            case "booking-follow-ups":
                var calls = await (from b in db.Bookings join r in db.Records on b.RecordId equals r.Id where BookingStages.Open.Contains(r.Status) && b.FollowUpOn <= today orderby b.FollowUpOn select r.DataJson).ToListAsync(cancellationToken);
                if (calls.Count > 0) Post("Enquiries to follow up", $"{Count(calls.Count, "person", "people")} to contact: {Names(calls.Select(NameIn))}.");
                return $"{calls.Count} follow-up(s) due";

            case "check-in-reminders":
                var limit = today.AddDays(lead ?? 3);
                var arriving = (await db.Records.Where(r => r.Module == "bookings" && r.Status == "Confirmed" && (property == null || r.PropertyId == property) && r.RecordDate >= today && r.RecordDate <= limit).Select(r => new { r.DataJson, Date = r.RecordDate, r.Id }).ToListAsync(cancellationToken)).Select(r => (Name: NameIn(r.DataJson), r.Date))
                    .Concat((await db.Onboardings.Where(o => (o.Status == "Approved" || o.Status == "Bed allocated") && (property == null || o.PropertyId == property) && o.JoiningOn >= today && o.JoiningOn <= limit && !db.Records.Any(r => r.Id == o.BookingId && r.Status == "Confirmed")).Select(o => new { o.Name, Date = o.JoiningOn!.Value }).ToListAsync(cancellationToken)).Select(o => (o.Name, o.Date))).OrderBy(x => x.Date).ToList();
                if (arriving.Count > 0) Post("Moving in soon", Names(arriving.Select(x => $"{x.Name} on {x.Date:dd MMM}")) + ".");
                return $"{arriving.Count} check-in(s) in {lead} days";

            case "onboarding-alerts":
                var (moment, stale) = (DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(-2));
                var open = await db.Onboardings.Where(o => o.Status == "Submitted" || o.Status == "Under review" || (o.Status == "Invited" || o.Status == "Changes requested") && o.CreatedAt < stale && o.ExpiresAt > moment.AddDays(-14)).Select(o => new { o.Status, Expired = o.ExpiresAt <= moment }).ToListAsync(cancellationToken);
                int review = open.Count(o => o.Status is "Submitted" or "Under review"), gone = open.Count(o => o.Status is "Invited" or "Changes requested" && o.Expired), quiet = open.Count - review - gone;
                if (open.Count > 0) Post("Registrations need attention", $"{review} to review, {quiet} not finished, {gone} with an expired link.");
                return $"{open.Count} registration(s) open";

            case "document-alerts":
                var unchecked_ = await db.ResidentDocuments.CountAsync(d => d.IsCurrent && d.Status == "Pending" && d.Resident!.Status == "Active", cancellationToken)
                    + await db.OnboardingDocuments.CountAsync(d => d.Status == "Pending" && db.Onboardings.Any(o => o.Id == d.OnboardingId && (o.Status == "Submitted" || o.Status == "Under review")), cancellationToken);
                if (unchecked_ > 0) Post("Documents to check", $"{Count(unchecked_, "document is", "documents are")} waiting to be verified.");
                return $"{unchecked_} document(s) waiting";

            case "checkout-reminders":
                var leaving = (await services.GetRequiredService<MoveService>().Vacancies(property, lead ?? 7, cancellationToken)).ToList();
                if (leaving.Count > 0) Post("Moving out soon", Names(leaving.Select(v => $"{v.Resident} ({v.Property}, room {v.Room}) {(v.Date < today ? "was due" : "on")} {v.Date:dd MMM}")) + ".");
                return $"{leaving.Count} check-out(s) in {lead} days";

            case "vacancy-forecast":
                var opening = (await services.GetRequiredService<MoveService>().Vacancies(property, lead ?? 30, cancellationToken)).Where(v => v.Confirmed && v.Date >= today).ToList();
                if (opening.Count > 0) Post("Beds becoming free", $"{Count(opening.Count, "bed", "beds")} in the next 30 days: {Names(opening.Select(v => $"{v.Property} {v.Room}, bed {v.Bed} on {v.Date:dd MMM}"))}.");
                return $"{opening.Count} confirmed vacancy(ies) in 30 days";

            case "waitlist-matches":
                var suited = (await services.GetRequiredService<BookingService>().Waiting(null, cancellationToken)).Where(w => w.Matches.Count > 0).ToList();
                var ids = suited.Select(w => w.Id).ToList();
                // Each person is announced once, until they leave the waiting list and come back.
                var news = await db.Bookings.Where(b => ids.Contains(b.RecordId) && b.MatchedOn == null).ToListAsync(cancellationToken);
                foreach (var match in news) match.MatchedOn = today;
                var told = suited.Where(w => news.Any(n => n.RecordId == w.Id)).ToList();
                if (told.Count > 0) Post("A bed for your waiting list", Names(told.Select(w => $"{w.Name}: {w.Matches[0].Property} {w.Matches[0].Room}")) + ".");
                var invited = 0;
                if (options.Email)
                    foreach (var person in told.Where(w => !string.IsNullOrWhiteSpace(w.Email))) { Email(person.Email!, "A bed may be available for you", $"{MailText.Greeting(person.Name)}\n\nA bed that matches what you asked for is free at {person.Matches[0].Property}. Contact the property if you are still interested. Beds are given in the order people confirm.", $"lead-{person.Id}"); invited++; }
                return $"{told.Count} new match(es)" + (options.Email ? $", {invited} email(s) queued" : "");

            default:
                var outbox = new Outbox(Post, Email, options.Email, setting.Key is "monthly-finance" or "monthly-analytics" or "collection-summary" ? Began(period) : today, setting.TenantId, property, lead);
                return OperationsAutomations.Definitions.Any(d => d.Key == setting.Key) ? await services.GetRequiredService<OperationsAutomations>().Execute(setting.Key, outbox, cancellationToken) : await services.GetRequiredService<FinanceAutomations>().Execute(setting.Key, outbox, cancellationToken);
        }
    }

    static string Count(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";
    static string Names(IEnumerable<string> names) { var list = names.ToList(); return string.Join(", ", list.Take(8)) + (list.Count > 8 ? $" and {list.Count - 8} more" : ""); }
    static string NameIn(string json) => RecordService.Read(json).GetValueOrDefault("name", "Unnamed");

    public static AutomationOptions Options(string json)
    {
        try { return JsonSerializer.Deserialize<AutomationOptions>(json, JsonSerializerOptions.Web) ?? new(); }
        catch (JsonException) { return new(); }
    }

    AsyncServiceScope Scope(int tenantId)
    {
        var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().UseBackgroundTenant(tenantId);
        return scope;
    }
    static NestStayDbContext Db(AsyncServiceScope scope) => scope.ServiceProvider.GetRequiredService<NestStayDbContext>();
}
