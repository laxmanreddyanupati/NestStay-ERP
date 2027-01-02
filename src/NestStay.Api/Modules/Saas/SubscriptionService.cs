using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Modules.Automation;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Saas;

public sealed record SubscriptionQuote(int PlanId, int PlanVersion, string Plan, string Cycle, string Timing, string Purpose, DateOnly PeriodStart, DateOnly PeriodEnd, decimal Price, decimal Unused, decimal Discount, string PromoCode, string PromoProblem, decimal TaxRate, decimal Tax, decimal Credit, decimal Total, string[] Problems);

// Tells the owners of the current workspace about their account with NestStay, in the app and by email.
public sealed class OwnerNotices(NestStayDbContext db, ITenantContext tenant)
{
    public async Task Tell(string title, string body, string dedupe, string page = "Subscription", bool email = true, CancellationToken ct = default)
    {
        db.Notifications.Add(new Notification { Category = "subscription", Title = title, Body = body, Page = page });
        if (!email) return;
        foreach (var owner in await db.Users.Where(u => u.TenantId == tenant.TenantId && u.Role == "Owner" && u.Email != null).Select(u => new { u.Id, u.Email }).ToListAsync(ct))
        {
            var key = $"platform:{Tokens.Hash(dedupe)[..32]}:{owner.Id}";
            if (db.NotificationDeliveries.Local.Any(d => d.DedupeKey == key) || await db.NotificationDeliveries.AnyAsync(d => d.DedupeKey == key, ct)) continue;
            db.NotificationDeliveries.Add(new NotificationDelivery { Channel = "Email", UserId = owner.Id, Recipient = owner.Email!, Template = MessageTemplates.Platform, Page = page, Subject = title.Length > 160 ? title[..160] : title, Body = body, DedupeKey = key, NextAttemptAt = DateTimeOffset.UtcNow });
        }
    }
}

// What a workspace is subscribed to, and how that changes over time. Nothing here deletes or edits what the workspace has
// recorded: an ended plan only changes what may be added. Money is handled by SubscriptionBilling.
public sealed class SubscriptionService(NestStayDbContext db, ITenantContext tenant, EntitlementService entitlements, PlatformRulesService platform, OwnerNotices notices)
{
    public static readonly string[] Running = ["Trialing", "Active", "PastDue", "Legacy"];

    // Recurring revenue for one month. Trials, free plans and ended plans have none, and tax is never counted.
    public static decimal Mrr(Subscription s) => s.Status is not ("Active" or "PastDue") || s.Price <= 0 ? 0 : s.Cycle switch { "Annual" => decimal.Round(s.Price / 12, 2), "Monthly" => s.Price, _ => 0 };

    public Task<Subscription> Find(CancellationToken ct = default) => db.Subscriptions.SingleAsync(ct);
    public static string PlanName(Subscription s) => PlanCatalog.Read(s.TermsJson).Plan;

    public void Log(string kind, Subscription s, decimal before, string from, string detail = "") => db.SubscriptionEvents.Add(new SubscriptionEvent
    {
        Kind = kind, FromPlan = from, ToPlan = PlanName(s), MrrBefore = before, MrrAfter = Mrr(s), Detail = detail.Length > 400 ? detail[..400] : detail, UserId = tenant.UserId == 0 ? null : tenant.UserId
    });

    static DateOnly Until(DateOnly start, string cycle) => (cycle == "Annual" ? start.AddYears(1) : start.AddMonths(1)).AddDays(-1);
    static decimal? PriceOf(PlanTerms terms, string cycle) => cycle switch { "Monthly" => terms.MonthlyPrice, "Annual" => terms.AnnualPrice, _ => throw ApiException.Invalid("Choose monthly or annual billing.") };

    // ---- Starting ----

    // Runs inside the transaction that creates the workspace.
    public static async Task<Subscription> Trial(NestStayDbContext db, int tenantId, CancellationToken ct = default)
    {
        var plan = await db.Plans.AsNoTracking().Where(p => p.IsTrial && p.IsPublished && !p.IsArchived && p.ForTenantId == null).OrderBy(p => p.SortOrder).ThenBy(p => p.Id).FirstOrDefaultAsync(ct)
            ?? throw ApiException.Unavailable("New registrations are closed at the moment. Contact us and we will help you start.");
        var s = new Subscription { TenantId = tenantId, PlanId = plan.Id, PlanVersion = plan.Version, TermsJson = plan.TermsJson, Status = "Trialing", Cycle = "Trial", TrialUsed = true, StartsOn = Clock.Today, EndsOn = Clock.Today.AddDays(plan.TrialDays - 1) };
        db.Subscriptions.Add(s);
        db.SubscriptionEvents.Add(new SubscriptionEvent { TenantId = tenantId, Kind = "Trial started", ToPlan = plan.Name, Detail = $"{plan.TrialDays} days, until {s.EndsOn:dd MMM yyyy}" });
        return s;
    }

    // ---- Choosing a plan ----

    async Task<Plan> Offered(int planId, CancellationToken ct)
    {
        var plan = await db.Plans.AsNoTracking().SingleOrDefaultAsync(p => p.Id == planId && !p.IsArchived && !p.IsTrial && (p.ForTenantId == null && p.IsPublished || p.ForTenantId == tenant.TenantId), ct);
        return plan ?? throw ApiException.NotFound("This plan is not available.");
    }

    // True when nobody loses anything by moving from one set of terms to the other.
    static bool Covers(PlanTerms next, PlanTerms now) => Enum.GetValues<Limit>().All(l => EntitlementService.Of(next, l) is not { } most || EntitlementService.Of(now, l) <= most)
        && !now.Modules.Except(next.Modules).Any() && !now.Features.Except(next.Features).Any();

    // Everything in use that the plan does not have room for. Used messages are left out, because each month starts again.
    public async Task<List<string>> Problems(PlanTerms terms, CancellationToken ct)
    {
        var problems = new List<string>();
        foreach (var limit in Enum.GetValues<Limit>().Where(l => l != Limit.Notifications))
            if (EntitlementService.Of(terms, limit) is { } most && await entitlements.Used(limit, ct) is var used && used > most)
                problems.Add($"You use {used:N0} {EntitlementService.Name(limit, used)}, and {terms.Plan} includes {most:N0}.");
        if (!terms.Features.Contains(PlanCatalog.AdvancedAutomation))
        {
            var on = (await db.AutomationSettings.Where(s => s.Enabled).Select(s => s.Key).Distinct().ToListAsync(ct)).Count(PlanCatalog.IsAdvanced);
            if (on > 0) problems.Add($"{on} automation{(on == 1 ? " that is" : "s that are")} switched on need{(on == 1 ? "s" : "")} a plan with advanced automation. Switch {(on == 1 ? "it" : "them")} off first.");
        }
        return problems;
    }

    // What is left of the periods already paid for, in money. A later upgrade replaces the earlier invoices it was taken off.
    async Task<decimal> Unused(DateOnly today, CancellationToken ct)
    {
        var paid = await db.SubscriptionInvoices.AsNoTracking().Where(i => i.Status == "Paid").OrderByDescending(i => i.Id).Take(40)
            .Select(i => new { i.Purpose, i.PeriodStart, i.PeriodEnd, Value = i.Price - i.Discount, i.Total,                 // Only what came back of the payment that settled it. A second payment of the same invoice was credit.
                Back = db.SubscriptionRefunds.Where(r => r.Status != "Failed" && db.SubscriptionPayments.Any(p => p.Id == r.PaymentId && p.InvoiceId == i.Id && !db.SubscriptionPayments.Any(e => e.InvoiceId == i.Id && e.Status == "Paid" && e.CompletedAt < p.CompletedAt))).Sum(r => (decimal?)r.Amount) ?? 0m }).ToListAsync(ct);
        var total = 0m;
        foreach (var i in paid)
        {
            var (days, from) = (i.PeriodEnd.DayNumber - i.PeriodStart.DayNumber + 1, i.PeriodStart > today ? i.PeriodStart : today.AddDays(1));
            if (i.PeriodEnd >= from) total += i.Value * (i.Total > 0 ? Math.Max(0, 1 - i.Back / i.Total) : 1) * (i.PeriodEnd.DayNumber - from.DayNumber + 1) / days;
            if (i.Purpose != "Renewal") break;
        }
        return decimal.Round(total, 2, MidpointRounding.AwayFromZero);
    }

    public async Task<(PromoCode? Promo, decimal Discount, string Problem)> Promo(string? code, string planKey, decimal amount, DateOnly today, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(code)) return (null, 0, "");
        var key = code.Trim().ToUpperInvariant();
        var promo = await db.PromoCodes.AsNoTracking().SingleOrDefaultAsync(p => p.Code == key, ct);
        if (promo is not { IsActive: true } || promo.StartsOn > today) return (null, 0, "This code is not valid.");
        if (promo.ExpiresOn < today) return (null, 0, "This code has expired.");
        if (promo.MaxRedemptions <= promo.Redeemed) return (null, 0, "This code has been used as often as it can be.");
        if (promo.PlanKeys != "" && !promo.PlanKeys.Split(',').Contains(planKey)) return (null, 0, "This code is for a different plan.");
        if (await db.PromoRedemptions.AnyAsync(r => r.PromoId == promo.Id, ct)) return (null, 0, "Your business has already used this code.");
        if (promo.NewCustomersOnly && await db.SubscriptionInvoices.AnyAsync(i => i.Status == "Paid", ct)) return (null, 0, "This code is for new customers.");
        if (promo.ReferredOnly && !await db.Referrals.AnyAsync(r => r.Status != "Refused", ct)) return (null, 0, "This code is for businesses that were referred.");
        var off = promo.Kind == "Percent" ? decimal.Round(amount * promo.Value / 100, 2, MidpointRounding.AwayFromZero) : promo.Value;
        if (promo.MaxDiscount > 0) off = Math.Min(off, promo.MaxDiscount);
        return (promo, Math.Min(off, amount), "");
    }

    public async Task<SubscriptionQuote> Quote(int planId, string cycle, string? promoCode, CancellationToken ct)
    {
        var plan = await Offered(planId, ct);
        var (terms, today, rules, now) = (PlanCatalog.Read(plan.TermsJson), Clock.Today, await platform.Get(ct), await db.Subscriptions.AsNoTracking().SingleAsync(ct));
        var price = PriceOf(terms, cycle) ?? throw ApiException.Invalid($"{plan.Name} is not sold with {cycle.ToLowerInvariant()} billing.");
        var current = PlanCatalog.Read(now.TermsJson);
        var paying = now.Status == "Active" && now.Price > 0 && now.EndsOn >= today;
        if (paying && now.PlanId == plan.Id && now.PlanVersion == plan.Version && now.Cycle == cycle) throw ApiException.Conflict("You already have this plan.");
        var atOnce = !paying || (cycle == now.Cycle || cycle == "Annual") && Covers(terms, current) && !(now.PlanId == plan.Id && cycle == now.Cycle);
        // A customer who pays during the trial, or during the days of grace, keeps the days they have.
        var start = now.Status == "Trialing" && now.EndsOn >= today || !atOnce ? now.EndsOn!.Value.AddDays(1) : now.Status == "PastDue" ? now.EndsOn!.Value.AddDays(1) : today;
        var unused = paying && atOnce ? Math.Min(price, await Unused(today, ct)) : 0;
        var (promo, discount, problem) = await Promo(promoCode, plan.Key, price - unused, today, ct);
        return Total(new(plan.Id, plan.Version, plan.Name, cycle, atOnce ? "Now" : "Next period", paying ? "Upgrade" : now.Status == "PastDue" && now.PlanId == plan.Id ? "Renewal" : "New", start, Until(start, cycle), price, unused, discount, promo?.Code ?? "", problem, rules.TaxPercent, 0, 0, 0, [.. await Problems(terms, ct)]), await Balance(ct));
    }

    public async Task<decimal> Balance(CancellationToken ct) => await db.SubscriptionCredits.SumAsync(c => (decimal?)c.Amount, ct) ?? 0m;

    public static SubscriptionQuote Total(SubscriptionQuote q, decimal credit)
    {
        var tax = decimal.Round((q.Price - q.Unused - q.Discount) * q.TaxRate / 100, 2, MidpointRounding.AwayFromZero);
        var gross = q.Price - q.Unused - q.Discount + tax;
        var used = Math.Min(Math.Max(0, credit), gross);
        return q with { Tax = tax, Credit = used, Total = gross - used };
    }

    // A smaller plan, or the plan's newer terms, from the next period. Nothing is charged now.
    public async Task PlanNext(int planId, string cycle, CancellationToken ct)
    {
        var (s, plan) = (await Find(ct), await Offered(planId, ct));
        if (s.Status != "Active" || s.EndsOn == null) throw ApiException.Conflict("Your plan is not running, so there is no next period. Choose a plan to start now.");
        var terms = PlanCatalog.Read(plan.TermsJson);
        if (PriceOf(terms, cycle) == null) throw ApiException.Invalid($"{plan.Name} is not sold with {cycle.ToLowerInvariant()} billing.");
        if (await Problems(terms, ct) is { Count: > 0 } problems) throw ApiException.Conflict("This plan is too small for what you use now. " + string.Join(" ", problems));
        if (await db.SubscriptionInvoices.AnyAsync(i => i.Status == "Paid" && i.PeriodStart > s.EndsOn, ct)) throw ApiException.Conflict("The next period is already paid for. You can change your plan after it begins.");
        (s.NextPlanId, s.NextCycle, s.CancelAtEnd, s.CancelReason) = (plan.Id, cycle, false, "");
        await VoidOpen(ct);
        Log(s.PlanId == plan.Id ? "Terms accepted" : "Change planned", s, Mrr(s), PlanName(s), $"{plan.Name}, {cycle.ToLowerInvariant()}, from {s.EndsOn.Value.AddDays(1):dd MMM yyyy}");
        await db.SaveChangesAsync(ct);
    }

    // An invoice nobody will pay any more. A code that it reserved can be used again.
    public async Task VoidOpen(CancellationToken ct, int? only = null, int? except = null, string? purpose = null)
    {
        foreach (var invoice in await db.SubscriptionInvoices.Where(i => i.Status == "Open" && (only == null || i.Id == only) && (except == null || i.Id != except) && (purpose == null || i.Purpose == purpose)).ToListAsync(ct))
        {
            invoice.Status = "Void";
            if (invoice.Credit > 0) db.SubscriptionCredits.Add(new SubscriptionCredit { Amount = invoice.Credit, Reason = $"Returned from cancelled invoice {invoice.Number}", InvoiceId = invoice.Id });
            foreach (var used in await db.PromoRedemptions.Where(r => r.InvoiceId == invoice.Id).ToListAsync(ct))
            {
                db.PromoRedemptions.Remove(used);
                await db.PromoCodes.Where(p => p.Id == used.PromoId && p.Redeemed > 0).ExecuteUpdateAsync(u => u.SetProperty(p => p.Redeemed, p => p.Redeemed - 1), ct);
            }
            foreach (var payment in await db.SubscriptionPayments.Where(p => p.InvoiceId == invoice.Id && p.Status == "Created").ToListAsync(ct)) (payment.Status, payment.Problem) = ("Cancelled", "The invoice was cancelled.");
        }
    }

    public async Task Cancel(string reason, CancellationToken ct)
    {
        var s = await Find(ct);
        if (s.Status is not ("Trialing" or "Active" or "PastDue") || s.EndsOn == null) throw ApiException.Conflict("There is no running plan to cancel.");
        if (s.CancelAtEnd) throw ApiException.Conflict("Your plan is already set to end.");
        (s.CancelAtEnd, s.CancelReason, s.NextPlanId, s.NextCycle) = (true, reason.Trim(), null, null);
        await VoidOpen(ct);
        Log("Cancellation planned", s, Mrr(s), PlanName(s), reason.Trim());
        await db.SaveChangesAsync(ct);
        await notices.Tell("Your plan is set to end", $"{PlanName(s)} ends on {s.EndsOn:dd MMMM yyyy}. Until then nothing changes. Afterwards your records stay safe, and you can see and export them. You can continue the plan at any time before that day.", $"cancel:{s.EndsOn}", ct: ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task Resume(CancellationToken ct)
    {
        var s = await Find(ct);
        if (!s.CancelAtEnd || !Running.Contains(s.Status)) throw ApiException.Conflict("Your plan is not set to end.");
        (s.CancelAtEnd, s.CancelReason) = (false, "");
        Log("Cancellation withdrawn", s, Mrr(s), PlanName(s));
        await db.SaveChangesAsync(ct);
    }

    // ---- Paid ----

    // An invoice was paid in full. The same plan simply runs longer. Another plan that was bought for the next period waits for it.
    public async Task Apply(SubscriptionInvoice invoice, DateOnly today, CancellationToken ct)
    {
        var s = await Find(ct);
        // The workspace was closed while this invoice waited, so its days begin when it is paid and not before.
        if (s.Status is "Expired" or "Cancelled" && invoice.PeriodStart < today) (invoice.PeriodStart, invoice.PeriodEnd) = (today, Until(today, invoice.Cycle));
        var (before, from, same) = (Mrr(s), PlanName(s), s.PlanId == invoice.PlanId && s.Cycle == invoice.Cycle && s.Status is "Active" or "PastDue");
        if (invoice.Purpose == "Renewal" && invoice.PeriodStart > today && !same && s.Status == "Active") { Log("Paid in advance", s, before, from, $"{invoice.PlanName} from {invoice.PeriodStart:dd MMM yyyy}"); return; }
        var kind = invoice.Purpose switch { "Upgrade" => "Upgraded", "Renewal" => same ? "Renewed" : "Changed", _ => s.FirstPaidAt == null ? "Started" : "Restarted" };
        (s.PlanId, s.PlanVersion, s.TermsJson, s.Cycle, s.Price, s.Status) = (invoice.PlanId, invoice.PlanVersion, invoice.TermsJson, invoice.Cycle, invoice.Price, "Active");
        (s.StartsOn, s.EndsOn, s.GraceUntil, s.CancelAtEnd, s.CancelReason, s.CancelledAt, s.NextPlanId, s.NextCycle) = (invoice.PeriodStart, invoice.PeriodEnd, null, false, "", null, null, null);
        s.FirstPaidAt ??= DateTimeOffset.UtcNow;
        Log(kind, s, before, from, $"Until {s.EndsOn:dd MMM yyyy}, invoice {invoice.Number}");
        if (await db.Referrals.SingleOrDefaultAsync(r => r.Status == "Registered", ct) is { } referral) (referral.Status, referral.QualifiedAt) = ("Qualified", DateTimeOffset.UtcNow);
    }

    // ---- Time passing ----

    // Moves one subscription to where it should be today. Running it twice on one day changes nothing the second time.
    public async Task Advance(DateOnly today, SubscriptionBilling billing, CancellationToken ct)
    {
        var (s, rules) = (await Find(ct), await platform.Get(ct));
        if (s.EndsOn is not { } end || s.Status is not ("Trialing" or "Active" or "PastDue")) return;
        var (plan, before) = (PlanName(s), Mrr(s));
        if (end < today && s.Status != "PastDue")
        {
            var ahead = await db.SubscriptionInvoices.Where(i => i.Status == "Paid" && i.Purpose == "Renewal" && i.PeriodStart > end).OrderBy(i => i.Id).FirstOrDefaultAsync(ct);
            if (ahead != null) { s.Status = "PastDue"; await Apply(ahead, today, ct); await db.SaveChangesAsync(ct); return; }
            if (s.CancelAtEnd)
            {
                (s.Status, s.CancelledAt) = ("Cancelled", DateTimeOffset.UtcNow);
                Log("Cancelled", s, before, plan, s.CancelReason);
                await notices.Tell("Your plan has ended", $"{plan} ended on {end:dd MMMM yyyy}, as you asked. Nothing was deleted. You can see and export your records, and choose a plan again at any time.", $"ended:{end}", ct: ct);
            }
            else if (s.Status == "Active" && rules.GraceDays > 0 && s.Price > 0)
            {
                (s.Status, s.GraceUntil) = ("PastDue", end.AddDays(rules.GraceDays));
                Log("Payment overdue", s, before, plan, $"Grace until {s.GraceUntil:dd MMM yyyy}");
                await notices.Tell("Your subscription payment is overdue", $"{plan} ended on {end:dd MMMM yyyy}. Everything keeps working until {s.GraceUntil:dd MMMM yyyy}. Pay the open invoice under Subscription to continue.", $"overdue:{end}", ct: ct);
            }
            else await Expire(s, before, plan, end, ct);
        }
        if (s.Status == "PastDue" && (s.GraceUntil ?? end) < today) await Expire(s, before, plan, end, ct);
        if (s.Status == "Active" && !s.CancelAtEnd && s.Price > 0 && end.DayNumber - today.DayNumber <= rules.RenewalDays || s.Status == "PastDue") await billing.MakeRenewal(s, ct);

        var left = end.DayNumber - today.DayNumber;
        if (s.Status is "Trialing" or "Active" && left >= 0 && rules.ReminderDays.Where(d => left <= d).DefaultIfEmpty(0).Min() is > 0 and var step && !s.CancelAtEnd
            && await Once($"sub-remind-{step}", end.DayNumber, ct))
        {
            var day = left == 0 ? "today" : left == 1 ? "tomorrow" : $"in {left} days";
            await notices.Tell(s.Status == "Trialing" ? $"Your free trial ends {day}" : $"Your plan renews {day}", s.Status == "Trialing" ? $"Your trial ends on {end:dd MMMM yyyy}. Choose a plan to keep making changes. Your records stay safe either way."
                : $"{plan} is paid until {end:dd MMMM yyyy}. {(await db.SubscriptionInvoices.AnyAsync(i => i.Status == "Paid" && i.PeriodStart > end, ct) ? "The next period is already paid." : s.Price > 0 ? "Pay the renewal invoice under Subscription to continue without a break." : "Contact us to continue after that day.")}", $"remind:{end}:{step}", ct: ct);
        }
        await db.SaveChangesAsync(ct);
    }

    async Task<bool> Once(string key, int source, CancellationToken ct)
    {
        if (await db.Set<ProcessedEvent>().AnyAsync(e => e.Key == key && e.SourceId == source, ct)) return false;
        db.Set<ProcessedEvent>().Add(new ProcessedEvent { Key = key, SourceId = source });
        return true;
    }

    async Task Expire(Subscription s, decimal before, string plan, DateOnly end, CancellationToken ct)
    {
        var trial = s.Status == "Trialing";
        (s.Status, s.GraceUntil) = ("Expired", null);
        // It was priced with days that were still left on the plan. There are none now.
        await VoidOpen(ct, purpose: "Upgrade");
        Log(trial ? "Trial ended" : "Expired", s, before, plan);
        await notices.Tell(trial ? "Your free trial has ended" : "Your plan has ended", $"{plan} ended on {end:dd MMMM yyyy}. Nothing was deleted: you can see and export all your records. Choose a plan under Subscription to make changes again.", $"ended:{end}", ct: ct);
    }

    // ---- What the owner sees ----

    public async Task<object> View(CancellationToken ct)
    {
        var s = await db.Subscriptions.AsNoTracking().SingleAsync(ct);
        var (access, terms, today) = (await entitlements.Fresh(ct), PlanCatalog.Read(s.TermsJson), Clock.Today);
        var plan = s.PlanId == null ? null : await db.Plans.AsNoTracking().SingleOrDefaultAsync(p => p.Id == s.PlanId, ct);
        var next = s.NextPlanId == null ? null : await db.Plans.AsNoTracking().Where(p => p.Id == s.NextPlanId).Select(p => p.Name).SingleAsync(ct);
        return new
        {
            s.Status, s.Cycle, s.Price, plan = terms.Plan, s.PlanId, terms, s.StartsOn, s.EndsOn, s.GraceUntil, daysLeft = s.EndsOn is { } end ? Math.Max(0, end.DayNumber - today.DayNumber + 1) : (int?)null, s.CancelAtEnd, s.TrialUsed,
            next = next == null ? null : new { plan = next, cycle = s.NextCycle, from = s.EndsOn?.AddDays(1) }, access = access.Mode.ToString(), access.Message, credit = await Balance(ct),
            // The plan changed after this customer agreed to it. Nothing happens unless they accept.
            newTerms = plan is { IsArchived: false } && plan.Version != s.PlanVersion && s.Cycle is "Monthly" or "Annual" && s.NextPlanId == null ? PlanCatalog.Read(plan!.TermsJson) : null,
            custom = (await db.Plans.AsNoTracking().Where(p => p.ForTenantId == tenant.TenantId && !p.IsArchived && !p.IsTrial).ToListAsync(ct)).Select(PlanService.View)
        };
    }

    public IQueryable<EventRow> History() => db.SubscriptionEvents.AsNoTracking().OrderByDescending(e => e.Id).Select(e => new EventRow { Id = e.Id, CreatedAt = e.CreatedAt, Kind = e.Kind, FromPlan = e.FromPlan, ToPlan = e.ToPlan, Detail = e.Detail });
}

public sealed class EventRow
{
    public int Id { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public string Kind { get; init; } = "";
    public string FromPlan { get; init; } = "";
    public string ToPlan { get; init; } = "";
    public string Detail { get; init; } = "";
}
