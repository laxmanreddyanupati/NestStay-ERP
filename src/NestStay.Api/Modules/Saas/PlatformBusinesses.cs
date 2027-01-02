using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Modules.Identity;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Saas;

public sealed record StatusChange([Required, MaxLength(300)] string Reason);
public sealed record VerificationInput([Required, MaxLength(16)] string Result, [MaxLength(300)] string? Note = null);
public sealed record TrialExtension([Range(1, 90)] int Days, [Required, MaxLength(300)] string Reason);
public sealed record PlanGrant(int PlanId, DateOnly? Until, [Required, MaxLength(300)] string Reason);
public sealed record CreditInput(decimal Amount, [Required, MaxLength(300)] string Reason);

public sealed class BusinessRow
{
    public int Id { get; init; }
    public string PublicId { get; init; } = "";
    public string Name { get; init; } = "";
    public string Owner { get; init; } = "";
    public string Status { get; init; } = "";
    public string Verification { get; init; } = "";
    public string Subscription { get; init; } = "";
    public string Cycle { get; init; } = "";
    public int? PlanId { get; init; }
    public DateOnly? EndsOn { get; init; }
    public int Properties { get; init; }
    public int Beds { get; init; }
    public int Residents { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

// The platform's view of its customers: who they are, what they pay for and how much they use. Residents, rent and documents
// are not here. They can be opened only through Records, with the owner's permission.
public sealed class PlatformBusinesses(NestStayDbContext db, PlatformWork work, ITenantContext tenant)
{
    public IQueryable<BusinessRow> List(ListQuery query, string? plan)
    {
        var rows = from p in db.TenantProfiles.IgnoreQueryFilters().AsNoTracking()
                   join t in db.Tenants on p.TenantId equals t.Id
                   join s in db.Subscriptions.IgnoreQueryFilters() on p.TenantId equals s.TenantId
                   select new BusinessRow
                   {
                       Id = t.Id, PublicId = p.PublicId, Name = t.Name, Owner = p.OwnerName, Status = p.Status, Verification = p.Verification, Subscription = s.Status, Cycle = s.Cycle, PlanId = s.PlanId, EndsOn = s.EndsOn, CreatedAt = p.CreatedAt,
                       Properties = db.Properties.IgnoreQueryFilters().Count(x => x.TenantId == t.Id && !x.IsArchived), Beds = db.Rooms.IgnoreQueryFilters().Where(r => r.TenantId == t.Id && !r.IsArchived && !r.Property!.IsArchived).Sum(r => (int?)r.Capacity) ?? 0,
                       Residents = db.Residents.IgnoreQueryFilters().Count(r => r.TenantId == t.Id && r.Status == "Active")
                   };
        if (query.Status is { Length: > 0 } status) rows = status is "Trialing" or "PastDue" or "Expired" or "Cancelled" or "Legacy" ? rows.Where(r => r.Subscription == status) : status == "Paying" ? rows.Where(r => r.Subscription == "Active") : rows.Where(r => r.Status == status);
        if (int.TryParse(plan, out var id)) rows = rows.Where(r => r.PlanId == id);
        if (query.Term is { } term) rows = rows.Where(r => r.Name.ToLower().Contains(term) || r.PublicId.ToLower().Contains(term) || r.Owner.ToLower().Contains(term) || db.TenantProfiles.IgnoreQueryFilters().Any(p => p.TenantId == r.Id && p.Email.ToLower().Contains(term)));
        return query.Sort switch { "name" => rows.By(r => r.Name, query.Descending).ThenBy(r => r.Id), "beds" => rows.By(r => r.Beds, query.Descending).ThenBy(r => r.Id), "ends" => rows.By(r => r.EndsOn, query.Descending).ThenBy(r => r.Id), _ => rows.OrderByDescending(r => r.Id) };
    }

    public async Task<object> Get(int id, CancellationToken ct)
    {
        var p = await db.TenantProfiles.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.TenantId == id, ct) ?? throw ApiException.NotFound("Business not found.");
        var (name, s, now) = (await db.Tenants.Where(t => t.Id == id).Select(t => t.Name).SingleAsync(ct), await db.Subscriptions.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.TenantId == id, ct), DateTimeOffset.UtcNow);
        var terms = PlanCatalog.Read(s.TermsJson);
        var access = await db.SupportAccess.IgnoreQueryFilters().AsNoTracking().Where(a => a.TenantId == id && a.RevokedAt == null && a.ExpiresAt > now).OrderByDescending(a => a.Id).FirstOrDefaultAsync(ct);
        List<UsageLine> limits;
        await using (var inside = work.Look(id)) limits = await inside.ServiceProvider.GetRequiredService<UsageService>().Lines(terms, ct);
        return new
        {
            id, p.PublicId, name, p.Status, p.StatusReason, p.StatusAt, p.OwnerName, p.Email, p.Phone, emailVerified = p.EmailVerifiedAt != null, phoneVerified = p.PhoneVerifiedAt != null, p.BillingName, p.BillingEmail, p.BillingPhone, p.Gstin, p.Address, p.City, p.State, p.Pincode,
            p.Verification, p.CreatedAt, p.OnboardedAt, setupSteps = p.OnboardingSteps, p.CustomDomain, domainValue = p.DomainToken, p.DomainVerifiedAt, p.ReferralCode,
            subscription = new { s.Status, s.Cycle, s.Price, s.PlanId, plan = terms.Plan, s.StartsOn, s.EndsOn, s.GraceUntil, s.CancelAtEnd, mrr = SubscriptionService.Mrr(s) }, limits,
            credit = await db.SubscriptionCredits.IgnoreQueryFilters().Where(c => c.TenantId == id).SumAsync(c => (decimal?)c.Amount, ct) ?? 0m,
            history = await db.SubscriptionEvents.IgnoreQueryFilters().AsNoTracking().Where(e => e.TenantId == id).OrderByDescending(e => e.Id).Take(50).Select(e => new { e.Id, e.CreatedAt, e.Kind, e.FromPlan, e.ToPlan, e.Detail }).ToListAsync(ct),
            invoices = await db.SubscriptionInvoices.IgnoreQueryFilters().AsNoTracking().Where(i => i.TenantId == id).OrderByDescending(i => i.Id).Take(50).Select(i => new { i.Id, i.Number, i.Status, i.PlanName, i.Cycle, i.PeriodStart, i.PeriodEnd, i.Total, i.DueOn, i.PaidAt }).ToListAsync(ct),
            payments = await db.SubscriptionPayments.IgnoreQueryFilters().AsNoTracking().Where(x => x.TenantId == id).OrderByDescending(x => x.Id).Take(50).Select(x => new { x.Id, x.InvoiceId, x.Amount, x.Status, x.Method, x.Reference, x.Problem, x.CompletedAt, refunded = db.SubscriptionRefunds.IgnoreQueryFilters().Where(r => r.PaymentId == x.Id && r.Status != "Failed").Sum(r => (decimal?)r.Amount) ?? 0m }).ToListAsync(ct),
            access = access == null ? null : new { access.Reason, access.ExpiresAt }
        };
    }

    static readonly Dictionary<string, string[]> Moves = new() { ["Active"] = ["Pending", "Suspended", "Archived", "Rejected"], ["Rejected"] = ["Pending"], ["Suspended"] = ["Active"], ["Archived"] = ["Active", "Suspended", "Rejected", "Pending"] };

    // Nothing is removed by any of these. A stopped workspace keeps every record, and its owner can still sign in, pay, ask
    // for help and download a copy of everything.
    public Task Move(int id, string action, string to, string reason, CancellationToken ct) => work.In(id, action, async (services, inside) =>
    {
        var p = await inside.TenantProfiles.SingleAsync(ct);
        if (!Moves[to].Contains(p.Status) || to == "Active" && action == "Approve business" != (p.Status == "Pending")) throw ApiException.Conflict($"A business that is {p.Status.ToLowerInvariant()} cannot be changed this way.");
        var before = p.Status;
        (p.Status, p.StatusReason, p.StatusAt) = (to, reason.Trim(), DateTimeOffset.UtcNow);
        // A closed account pays nothing, and the revenue reports add up what each event changed.
        if ((to == "Archived") != (before == "Archived") && await inside.Subscriptions.SingleOrDefaultAsync(ct) is { } plan && SubscriptionService.Mrr(plan) is var worth && worth > 0)
            inside.SubscriptionEvents.Add(new SubscriptionEvent { Kind = to == "Archived" ? "Archived" : "Reactivated", FromPlan = SubscriptionService.PlanName(plan), ToPlan = SubscriptionService.PlanName(plan), MrrBefore = to == "Archived" ? worth : 0, MrrAfter = to == "Archived" ? 0 : worth, Detail = reason.Trim() is { Length: > 400 } text ? text[..400] : reason.Trim() });
        if (before == "Pending" && to == "Active")
        {
            // The trial starts when they can use it, not when they asked.
            var s = await inside.Subscriptions.SingleAsync(ct);
            if (s is { Status: "Trialing", EndsOn: { } end }) (s.EndsOn, s.StartsOn) = (Clock.Today.AddDays(end.DayNumber - s.StartsOn.DayNumber), Clock.Today);
        }
        var (title, body) = to switch
        {
            "Active" when before == "Pending" => ("Your workspace is approved", "Welcome to NestStay. Sign in to set up your first property."),
            "Active" => ("Your workspace is open again", "Everything is as you left it."),
            "Suspended" => ("Your workspace is suspended", $"Reason: {reason.Trim()}\n\nYour records are safe. You can still sign in to see your subscription, pay, contact support and download your records."),
            "Rejected" => ("Your registration was not approved", $"Reason: {reason.Trim()}\n\nReply through Support if you think this is a mistake."),
            _ => ("Your workspace is archived", $"Reason: {reason.Trim()}\n\nYour records are kept. You can still sign in to download them or contact support.")
        };
        await services.GetRequiredService<OwnerNotices>().Tell(title, body, $"status:{to}:{p.StatusAt:O}", "Account", ct: ct);
        return $"{before} to {to}: {reason.Trim()}";
    }, ct);

    public Task Verify(int id, VerificationInput input, CancellationToken ct) => work.In(id, "Verify business", async (_, inside) =>
    {
        if (input.Result is not ("Verified" or "Rejected" or "Unverified")) throw ApiException.Invalid("Choose a result.");
        (await inside.TenantProfiles.SingleAsync(ct)).Verification = input.Result;
        return $"{input.Result}. {input.Note?.Trim()}".Trim();
    }, ct);

    // Someone has looked at the domain's DNS. Serving pages on it is set up outside the app.
    public Task VerifyDomain(int id, CancellationToken ct) => work.In(id, "Verify domain", async (_, inside) =>
    {
        var p = await inside.TenantProfiles.SingleAsync(ct);
        if (p.CustomDomain == null) throw ApiException.Conflict("This business has not entered a domain.");
        if (await inside.TenantProfiles.IgnoreQueryFilters().AnyAsync(x => x.CustomDomain == p.CustomDomain && x.DomainVerifiedAt != null && x.TenantId != id, ct)) throw ApiException.Conflict("Another business already uses this domain.");
        p.DomainVerifiedAt = DateTimeOffset.UtcNow;
        return p.CustomDomain;
    }, ct);

    public Task ExtendTrial(int id, TrialExtension input, CancellationToken ct) => work.In(id, "Extend trial", async (services, inside) =>
    {
        var s = await inside.Subscriptions.SingleAsync(ct);
        if (s.Cycle != "Trial" || s.Status is not ("Trialing" or "Expired")) throw ApiException.Conflict("This business is not on a trial.");
        var from = s.EndsOn > Clock.Today ? s.EndsOn.Value : Clock.Today;
        (s.Status, s.EndsOn) = ("Trialing", from.AddDays(input.Days));
        services.GetRequiredService<SubscriptionService>().Log("Trial extended", s, 0, SubscriptionService.PlanName(s), input.Reason);
        await services.GetRequiredService<OwnerNotices>().Tell("Your free trial is longer", $"Your trial now ends on {s.EndsOn:dd MMMM yyyy}.", $"trial-extended:{s.EndsOn}", ct: ct);
        return $"{input.Days} days, until {s.EndsOn:dd MMM yyyy}: {input.Reason.Trim()}";
    }, ct);

    // A plan without a charge, such as for a partner or while an agreement is being signed. It adds nothing to revenue.
    public Task Give(int id, PlanGrant input, CancellationToken ct) => work.In(id, "Give plan", async (services, inside) =>
    {
        var plan = await inside.Plans.AsNoTracking().SingleOrDefaultAsync(p => p.Id == input.PlanId && !p.IsArchived && (p.ForTenantId == null || p.ForTenantId == id), ct) ?? throw ApiException.NotFound("Plan not found.");
        if (input.Until is { } until && (until < Clock.Today || until > Clock.Today.AddYears(3))) throw ApiException.Invalid("Choose an end date within three years.");
        var (s, subscriptions) = (await inside.Subscriptions.SingleAsync(ct), services.GetRequiredService<SubscriptionService>());
        if (s is { Status: "Active", Price: > 0 } && s.EndsOn >= Clock.Today) throw ApiException.Conflict("This business has a paid plan. It can change that plan itself.");
        if (await subscriptions.Problems(PlanCatalog.Read(plan.TermsJson), ct) is { Count: > 0 } problems) throw ApiException.Conflict("This plan is too small for what the business uses. " + string.Join(" ", problems));
        var (before, from) = (SubscriptionService.Mrr(s), SubscriptionService.PlanName(s));
        await subscriptions.VoidOpen(ct);
        (s.PlanId, s.PlanVersion, s.TermsJson, s.Status, s.Cycle, s.Price, s.StartsOn, s.EndsOn, s.GraceUntil, s.CancelAtEnd, s.NextPlanId, s.NextCycle) = (plan.Id, plan.Version, plan.TermsJson, "Active", "None", 0, Clock.Today, input.Until, null, false, null, null);
        subscriptions.Log("Given by NestStay", s, before, from, input.Reason);
        await services.GetRequiredService<OwnerNotices>().Tell($"You now have the {plan.Name} plan", input.Until == null ? "There is nothing to pay." : $"There is nothing to pay until {input.Until:dd MMMM yyyy}.", $"given:{plan.Id}:{input.Until}:{Clock.Today}", ct: ct);
        return $"{plan.Name}{(input.Until == null ? "" : $" until {input.Until:dd MMM yyyy}")}: {input.Reason.Trim()}";
    }, ct);

    // For a stolen device or a changed owner. Everyone signs in again.
    public Task SignOut(int id, string reason, CancellationToken ct) => work.In(id, "Sign everyone out", async (services, inside) =>
    {
        var (sessions, accounts) = (services.GetRequiredService<SessionService>(), services.GetRequiredService<UserManager<AppUser>>());
        var people = await accounts.Users.Where(u => u.TenantId == id).ToListAsync(ct);
        foreach (var person in people) await sessions.EndAll(person);
        return $"{people.Count} accounts: {reason.Trim()}";
    }, ct);

    // ---- A customer's own records ----

    // Needs a permission that the owner gave and that has not run out. Each look is written to the customer's log and to ours,
    // phone numbers are hidden, and documents cannot be opened at all.
    public Task<object> Records(int id, string kind, CancellationToken ct) => work.In<object>(id, "View records", async (_, inside) =>
    {
        var now = DateTimeOffset.UtcNow;
        var grant = await inside.SupportAccess.Where(a => a.RevokedAt == null && a.ExpiresAt > now).OrderByDescending(a => a.Id).FirstOrDefaultAsync(ct)
            ?? throw ApiException.Forbidden("The owner has not allowed this. Ask them to allow support access from their Account page.");
        object rows = kind switch
        {
            "properties" => await inside.Properties.AsNoTracking().OrderBy(p => p.Id).Take(200).Select(p => new { p.Id, p.Name, p.Location, p.IsArchived, rooms = p.Rooms.Count(r => !r.IsArchived) }).ToListAsync(ct),
            "residents" => (await inside.Residents.AsNoTracking().OrderByDescending(r => r.Id).Take(200).Select(r => new { r.Id, r.Name, r.Phone, r.Status, r.JoinedOn, r.Rent }).ToListAsync(ct)).Select(r => new { r.Id, r.Name, phone = r.Phone.Length > 4 ? "******" + r.Phone[^4..] : "", r.Status, r.JoinedOn, r.Rent }),
            "invoices" => await inside.Invoices.AsNoTracking().OrderByDescending(i => i.Id).Take(200).Select(i => new { i.Id, i.ResidentId, i.Kind, i.Month, i.DueDate, i.Amount, paid = i.Payments.Sum(p => (decimal?)p.Amount) ?? 0m }).ToListAsync(ct),
            "imports" => await inside.ImportBatches.AsNoTracking().OrderByDescending(b => b.Id).Take(50).Select(b => new { b.Id, b.Kind, b.Status, b.Imported, b.Skipped, b.Failed, b.CreatedAt }).ToListAsync(ct),
            _ => throw ApiException.NotFound("Choose properties, residents, invoices or imports.")
        };
        return (new { kind, until = grant.ExpiresAt, rows }, $"{kind}, allowed by the owner until {grant.ExpiresAt.ToOffset(TimeSpan.FromMinutes(330)):dd MMM yyyy HH:mm}");
    }, ct);

    public IQueryable<ReferralRow> Referrals(ListQuery query)
    {
        var rows = from r in db.Referrals.IgnoreQueryFilters().AsNoTracking() join a in db.Tenants on r.ReferrerTenantId equals a.Id join b in db.Tenants on r.TenantId equals b.Id select new ReferralRow { Id = r.Id, From = a.Name, Business = b.Name, Code = r.Code, Status = r.Status, Reason = r.Reason, CreatedAt = r.CreatedAt, QualifiedAt = r.QualifiedAt };
        if (query.Status is { Length: > 0 } status) rows = rows.Where(r => r.Status == status);
        if (query.Term is { } term) rows = rows.Where(r => r.From.ToLower().Contains(term) || r.Business.ToLower().Contains(term) || r.Code.ToLower().Contains(term));
        return rows.OrderByDescending(r => r.Id);
    }

    // What the platform's own accounts did, everywhere.
    public async Task<object> Audit(ListQuery query, CancellationToken ct)
    {
        var rows = from a in db.AuditEntries.IgnoreQueryFilters().AsNoTracking() where a.TenantId == tenant.TenantId join u in db.Users on a.UserId equals (int?)u.Id into people from u in people.DefaultIfEmpty()
                   select new PlatformAuditRow { Id = a.Id, CreatedAt = a.CreatedAt, User = u.Name ?? "System", Action = a.Action, Entity = a.Entity, EntityId = a.EntityId, Details = a.Details, Business = a.Entity == "businesses" ? db.Tenants.Where(t => t.Id == a.EntityId).Select(t => t.Name).FirstOrDefault() : null };
        if (query.Term is { } term) rows = rows.Where(a => a.User.ToLower().Contains(term) || a.Action.ToLower().Contains(term) || a.Details.ToLower().Contains(term));
        if (query.From is { } from) { var start = Clock.StartOf(from); rows = rows.Where(a => a.CreatedAt >= start); }
        if (query.To is { } to) { var end = Clock.StartOf(to.AddDays(1)); rows = rows.Where(a => a.CreatedAt < end); }
        return await rows.OrderByDescending(a => a.Id).ToPage(query, ct);
    }
}

public sealed class ReferralRow
{
    public int Id { get; init; }
    public string From { get; init; } = "";
    public string Business { get; init; } = "";
    public string Code { get; init; } = "";
    public string Status { get; init; } = "";
    public string Reason { get; init; } = "";
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? QualifiedAt { get; init; }
}
public sealed class PlatformAuditRow
{
    public int Id { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public string User { get; init; } = "";
    public string Action { get; init; } = "";
    public string Entity { get; init; } = "";
    public int? EntityId { get; init; }
    public string? Business { get; init; }
    public string Details { get; init; } = "";
}
