using System.ComponentModel.DataAnnotations;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Saas;

public sealed record PlanInput([Required, MaxLength(40)] string Key, [Required, MaxLength(60)] string Name, [MaxLength(160)] string Tagline, PlanTerms Terms, int TrialDays = 0, bool Published = false, int SortOrder = 0, int? ForTenantId = null, int? Version = null);
public sealed record PromoInput([Required, MaxLength(30)] string Code, [MaxLength(200)] string? Description, string Kind, decimal Value, decimal MaxDiscount = 0, DateOnly? StartsOn = null, DateOnly? ExpiresOn = null, int? MaxRedemptions = null, bool NewCustomersOnly = false, bool ReferredOnly = false, string[]? PlanKeys = null, bool IsActive = true);

public sealed partial class PlanService(NestStayDbContext db, AuditScope audit)
{
    [GeneratedRegex("^[a-z0-9][a-z0-9-]{1,38}[a-z0-9]$")] private static partial Regex ValidKey();
    [GeneratedRegex("^[A-Z0-9]{3,30}$")] private static partial Regex ValidCode();

    public static object View(Plan p)
    {
        var terms = PlanCatalog.Read(p.TermsJson);
        return new { p.Id, p.Key, p.Name, p.Tagline, p.IsTrial, p.TrialDays, terms, p.SortOrder, p.Version, saving = terms is { MonthlyPrice: { } m, AnnualPrice: { } a } && a < m * 12 ? (int)Math.Floor((m * 12 - a) * 100 / (m * 12)) : 0 };
    }

    // What the website and the owner's plan page show: published plans that can really be started.
    public async Task<object> Public(CancellationToken ct)
    {
        var plans = (await db.Plans.AsNoTracking().Where(p => p.IsPublished && !p.IsArchived && p.ForTenantId == null).OrderBy(p => p.SortOrder).ThenBy(p => p.Id).ToListAsync(ct)).Select(View);
        return new { plans, modules = PlanCatalog.Modules, features = PlanCatalog.Features };
    }

    public async Task<object> List(CancellationToken ct)
    {
        var plans = await db.Plans.AsNoTracking().OrderBy(p => p.IsArchived).ThenBy(p => p.SortOrder).ThenBy(p => p.Id).ToListAsync(ct);
        var customers = await db.Subscriptions.IgnoreQueryFilters().Where(s => s.PlanId != null && s.Status != "Expired" && s.Status != "Cancelled").GroupBy(s => new { s.PlanId, s.PlanVersion }).Select(g => new { g.Key.PlanId, g.Key.PlanVersion, Count = g.Count() }).ToListAsync(ct);
        var names = await db.Tenants.Where(t => db.Plans.Any(p => p.ForTenantId == t.Id)).ToDictionaryAsync(t => t.Id, t => t.Name, ct);
        return new
        {
            plans = plans.Select(p => new
            {
                plan = View(p), p.IsPublished, p.IsArchived, p.ForTenantId, business = p.ForTenantId is { } id ? names.GetValueOrDefault(id) : null, p.UpdatedAt,
                customers = customers.Where(c => c.PlanId == p.Id).Sum(c => c.Count), onEarlierTerms = customers.Where(c => c.PlanId == p.Id && c.PlanVersion != p.Version).Sum(c => c.Count)
            }),
            modules = PlanCatalog.Modules, features = PlanCatalog.Features, support = PlanCatalog.SupportLevels
        };
    }

    public async Task<object> Create(PlanInput input, CancellationToken ct)
    {
        if (!ValidKey().IsMatch(input.Key)) throw ApiException.Invalid("Use 3 to 40 small letters, numbers and hyphens for the plan's key.");
        if (await db.Plans.AnyAsync(p => p.Key == input.Key, ct)) throw ApiException.Conflict("A plan with this key already exists.");
        if (input.ForTenantId is { } business && !await db.Tenants.AnyAsync(t => t.Id == business && t.Slug != SaasSetup.PlatformSlug, ct)) throw ApiException.NotFound("Business not found.");
        var plan = new Plan { Key = input.Key, ForTenantId = input.ForTenantId };
        Apply(plan, input);
        db.Plans.Add(plan);
        await db.SaveChangesAsync(ct);
        (audit.EntityId, audit.Details) = (plan.Id, plan.Name);
        return View(plan);
    }

    // Customers keep the terms they agreed to. They see the new ones, and change only when they accept them.
    public async Task<object> Update(int id, PlanInput input, CancellationToken ct)
    {
        var plan = await db.Plans.SingleOrDefaultAsync(p => p.Id == id, ct) ?? throw ApiException.NotFound("Plan not found.");
        if (plan.Key != input.Key || plan.ForTenantId != input.ForTenantId) throw ApiException.Invalid("A plan's key and customer cannot change. Make a new plan instead.");
        if (input.Version != null && input.Version != plan.Version) throw ApiException.Conflict("Someone else changed this plan. Refresh and try again.");
        var before = plan.TermsJson;
        Apply(plan, input);
        if (plan.TermsJson != before) plan.Version++;
        plan.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        audit.Details = $"{plan.Name}, version {plan.Version}{(plan.IsPublished ? ", published" : "")}";
        return View(plan);
    }

    static void Apply(Plan plan, PlanInput input)
    {
        if (input.Terms == null) throw ApiException.Invalid("Enter what the plan includes.");
        var terms = PlanCatalog.Validate(input.Terms with { Plan = input.Name.Trim() });
        if (input.TrialDays is < 0 or > 90) throw ApiException.Invalid("A trial can last 1 to 90 days.");
        if (input.TrialDays > 0 && (terms.MonthlyPrice ?? terms.AnnualPrice) != null) throw ApiException.Invalid("A trial has no price.");
        if (input.Published && input.TrialDays == 0 && (terms.MonthlyPrice ?? terms.AnnualPrice) == null) throw ApiException.Invalid("Set a monthly or annual price before publishing this plan.");
        (plan.Name, plan.Tagline, plan.IsTrial, plan.TrialDays, plan.IsPublished, plan.SortOrder, plan.TermsJson) = (terms.Plan, input.Tagline?.Trim() ?? "", input.TrialDays > 0, input.TrialDays, input.Published, input.SortOrder, PlanCatalog.Write(terms));
    }

    public async Task Archive(int id, bool archived, CancellationToken ct)
    {
        var plan = await db.Plans.SingleOrDefaultAsync(p => p.Id == id, ct) ?? throw ApiException.NotFound("Plan not found.");
        (plan.IsArchived, plan.UpdatedAt) = (archived, DateTimeOffset.UtcNow);
        if (archived) plan.IsPublished = false;
        audit.Details = plan.Name;
        await db.SaveChangesAsync(ct);
    }

    // ---- Promotional codes ----

    public async Task<object> Promos(CancellationToken ct) => await db.PromoCodes.AsNoTracking().OrderByDescending(p => p.Id).Take(500).ToListAsync(ct);

    public async Task<object> SavePromo(int? id, PromoInput input, CancellationToken ct)
    {
        var code = input.Code.Trim().ToUpperInvariant();
        if (!ValidCode().IsMatch(code)) throw ApiException.Invalid("Use 3 to 30 letters and numbers for the code.");
        if (input.Kind is not ("Percent" or "Amount") || input.Value <= 0 || !Money.Valid(input.Value) || input.Kind == "Percent" && input.Value > 100 || !Money.Valid(input.MaxDiscount)) throw ApiException.Invalid("Enter a discount above zero, and no more than 100 percent.");
        if (input.ExpiresOn < input.StartsOn || input.MaxRedemptions is < 1) throw ApiException.Invalid("Check the dates and the number of uses.");
        var keys = input.PlanKeys?.Distinct().ToArray() ?? [];
        if (await db.Plans.CountAsync(p => keys.Contains(p.Key), ct) != keys.Length) throw ApiException.Invalid("Choose plans from the list.");
        if (await db.PromoCodes.AnyAsync(p => p.Code == code && p.Id != id, ct)) throw ApiException.Conflict("This code is already in use.");
        var promo = id == null ? new PromoCode() : await db.PromoCodes.SingleOrDefaultAsync(p => p.Id == id, ct) ?? throw ApiException.NotFound("Code not found.");
        if (id == null) db.PromoCodes.Add(promo);
        else if (promo.Redeemed > 0 && (promo.Code != code || promo.Kind != input.Kind || promo.Value != input.Value)) throw ApiException.Conflict("Customers have used this code. Switch it off and make a new one instead.");
        (promo.Code, promo.Description, promo.Kind, promo.Value, promo.MaxDiscount, promo.StartsOn, promo.ExpiresOn) = (code, input.Description?.Trim() ?? "", input.Kind, input.Value, input.MaxDiscount, input.StartsOn, input.ExpiresOn);
        (promo.MaxRedemptions, promo.NewCustomersOnly, promo.ReferredOnly, promo.PlanKeys, promo.IsActive) = (input.MaxRedemptions, input.NewCustomersOnly, input.ReferredOnly, string.Join(",", keys), input.IsActive);
        await db.SaveChangesAsync(ct);
        (audit.EntityId, audit.Details) = (promo.Id, $"{code}{(promo.IsActive ? "" : ", off")}");
        return promo;
    }
}
