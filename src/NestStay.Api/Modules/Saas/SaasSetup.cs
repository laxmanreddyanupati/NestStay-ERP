using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Saas;

public sealed record PlatformRules
{
    // New businesses wait for a platform administrator before they can start.
    public bool ApprovalRequired { get; init; }
    public int GraceDays { get; init; } = 7;
    // How long before a period ends its renewal invoice is made.
    public int RenewalDays { get; init; } = 10;
    public int[] ReminderDays { get; init; } = [7, 3, 1];
    // Zero until the business has a tax registration and decides to charge it.
    public decimal TaxPercent { get; init; }
    public int UsageWarningPercent { get; init; } = 80;
    public string SellerName { get; init; } = "NestStay";
    public string SellerAddress { get; init; } = "";
    public string SellerGstin { get; init; } = "";
    public string SupportEmail { get; init; } = "";
    // Shown on invoices for customers who pay by bank transfer.
    public string PaymentInstructions { get; init; } = "";
    public int UrgentHours { get; init; } = 4;
    public int HighHours { get; init; } = 12;
    public int NormalHours { get; init; } = 48;
    public int LowHours { get; init; } = 96;
    // Resolved tickets close by themselves after this many days.
    public int TicketCloseDays { get; init; } = 7;
}

// One row in PlatformSettings holds the rules. Without it the values above apply.
public sealed class PlatformRulesService(NestStayDbContext db)
{
    const string Key = "rules";
    public async Task<PlatformRules> Get(CancellationToken ct = default) =>
        await db.PlatformSettings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).SingleOrDefaultAsync(ct) is { } json ? JsonSerializer.Deserialize<PlatformRules>(json, JsonSerializerOptions.Web)! : new();

    public async Task Save(PlatformRules rules, CancellationToken ct)
    {
        static bool Text(string value, int most) => value != null && value.Length <= most;
        if (rules.GraceDays is < 0 or > 60 || rules.RenewalDays is < 1 or > 30 || rules.TicketCloseDays is < 1 or > 60) throw ApiException.Invalid("Use up to 60 days of grace, 1 to 30 days before renewal, and 1 to 60 days before a ticket closes.");
        if (rules.ReminderDays is not { Length: <= 6 } || rules.ReminderDays.Any(d => d is < 1 or > 30)) throw ApiException.Invalid("Send up to six reminders, each 1 to 30 days before.");
        if (rules.TaxPercent is < 0 or > 50 || decimal.Round(rules.TaxPercent, 2) != rules.TaxPercent) throw ApiException.Invalid("Enter a tax rate from 0 to 50 percent.");
        if (rules.UsageWarningPercent is < 50 or > 99) throw ApiException.Invalid("Warn customers between 50 and 99 percent.");
        if (new[] { rules.UrgentHours, rules.HighHours, rules.NormalHours, rules.LowHours }.Any(h => h is < 1 or > 720)) throw ApiException.Invalid("Target times must be from 1 to 720 hours.");
        if (!Text(rules.SellerName, 150) || rules.SellerName.Trim() == "" || !Text(rules.SellerAddress, 300) || !Text(rules.SellerGstin, 15) || !Text(rules.SupportEmail, 256) || !Text(rules.PaymentInstructions, 600)) throw ApiException.Invalid("Check the seller's name, address and payment instructions.");
        var row = await db.PlatformSettings.SingleOrDefaultAsync(s => s.Key == Key, ct);
        if (row == null) db.PlatformSettings.Add(row = new PlatformSetting { Key = Key });
        (row.Value, row.UpdatedAt) = (JsonSerializer.Serialize(rules with { ReminderDays = [.. rules.ReminderDays.Distinct().OrderDescending()] }, JsonSerializerOptions.Web), DateTimeOffset.UtcNow);
        await db.SaveChangesAsync(ct);
    }
}

// Runs when the app starts. Adds the first plans, and gives every workspace from before plans existed a subscription with no
// limits and no end, so nothing changes for it. Running it again does nothing.
public static class SaasSetup
{
    public const string PlatformSlug = "platform";
    sealed record Draft(string Key, string Name, string Tagline, int TrialDays, bool Published, PlanTerms Terms);

    public static async Task Prepare(NestStayDbContext db, CancellationToken ct = default)
    {
        if (!await db.Plans.AnyAsync(ct))
        {
            // Paid plans start as drafts without a price. What they cost is for the business to decide, not for this file.
            await using var file = typeof(SaasSetup).Assembly.GetManifestResourceStream("default-plans.json")!;
            var drafts = (await JsonSerializer.DeserializeAsync<List<Draft>>(file, JsonSerializerOptions.Web, ct))!;
            db.Plans.AddRange(drafts.Select((d, i) => new Plan
            {
                Key = d.Key, Name = d.Name, Tagline = d.Tagline, IsTrial = d.TrialDays > 0, TrialDays = d.TrialDays, IsPublished = d.Published, SortOrder = i * 10,
                TermsJson = PlanCatalog.Write(PlanCatalog.Validate(d.Terms with
                {
                    Plan = d.Name, Modules = d.Terms.Modules.Contains("*") ? [.. PlanCatalog.Modules.Select(m => m.Key)] : d.Terms.Modules, Features = d.Terms.Features.Contains("*") ? [.. PlanCatalog.Features.Select(f => f.Key)] : d.Terms.Features
                }))
            }));
            await db.SaveChangesAsync(ct);
        }
        if (!await db.PlatformSettings.AnyAsync(s => s.Key == SubscriptionBilling.CounterKey, ct)) { db.PlatformSettings.Add(new PlatformSetting { Key = SubscriptionBilling.CounterKey }); await db.SaveChangesAsync(ct); }
        foreach (var t in await db.Tenants.Where(t => t.Slug != PlatformSlug && !db.TenantProfiles.IgnoreQueryFilters().Any(p => p.TenantId == t.Id)).ToListAsync(ct))
        {
            var owner = await db.Users.Where(u => u.TenantId == t.Id && u.Role == "Owner").OrderBy(u => u.Id).FirstOrDefaultAsync(ct);
            db.TenantProfiles.Add(NewProfile(t.Id, owner?.Name ?? "", owner?.Email ?? "", "", owner?.EmailConfirmed == true, onboarded: true));
            db.Subscriptions.Add(new Subscription { TenantId = t.Id, Status = "Legacy", Cycle = "None", TrialUsed = true, StartsOn = Clock.Today, TermsJson = PlanCatalog.Write(PlanCatalog.Everything("Founding customer")) });
        }
        await db.SaveAcrossWorkspaces(ct);
    }

    // No letters or digits that are easily confused when read out.
    public static string Code(int length) => RandomNumberGenerator.GetString("23456789ABCDEFGHJKMNPQRSTUVWXYZ", length);

    public static TenantProfile NewProfile(int tenantId, string owner, string email, string phone, bool verified, bool onboarded = false) => new()
    {
        TenantId = tenantId, PublicId = "NS-" + Code(8), ReferralCode = Code(8), OwnerName = owner, Email = email, Phone = phone, EmailVerifiedAt = verified ? DateTimeOffset.UtcNow : null, StatusAt = DateTimeOffset.UtcNow,
        DomainToken = "neststay-verify-" + Tokens.New()[..32], OnboardedAt = onboarded ? DateTimeOffset.UtcNow : null
    };
}

// Work that a platform administrator does inside one customer's workspace. It takes that workspace's own lock, and is written
// down twice: in the platform's log, and in the customer's, so the owner can see that it happened.
public sealed class PlatformWork(NestStayDbContext db, ITenantContext tenant, WorkspaceScopes scopes, EntitlementService entitlements)
{
    // To read the customer's subscription, usage or tickets without changing anything.
    public AsyncServiceScope Look(int tenantId) => scopes.For(tenantId);

    public async Task<T> In<T>(int tenantId, string action, Func<IServiceProvider, NestStayDbContext, Task<(T Result, string Details)>> work, CancellationToken ct = default, bool tellOwner = true)
    {
        if (!await db.Tenants.AnyAsync(t => t.Id == tenantId && t.Slug != SaasSetup.PlatformSlug, ct)) throw ApiException.NotFound("Business not found.");
        await using var scope = scopes.For(tenantId);
        var inside = scope.ServiceProvider.GetRequiredService<NestStayDbContext>();
        T result;
        await using (var transaction = await inside.BeginExclusive(tenantId, ct))
        {
            (result, var details) = await work(scope.ServiceProvider, inside);
            inside.AuditEntries.Add(new AuditEntry { TenantId = tenant.TenantId, UserId = tenant.UserId, Action = action, Entity = "businesses", EntityId = tenantId, Details = details });
            // The platform's people are not members of this workspace, so they are not named in its log.
            if (tellOwner) inside.AuditEntries.Add(new AuditEntry { TenantId = tenantId, Action = action + " by NestStay", Entity = "account", Details = details });
            await inside.SaveAcrossWorkspaces(ct);
            await transaction.CommitAsync(ct);
        }
        entitlements.Forget(tenantId);
        await scope.ServiceProvider.GetRequiredService<AfterCommit>().Run();
        return result;
    }
    public Task In(int tenantId, string action, Func<IServiceProvider, NestStayDbContext, Task<string>> work, CancellationToken ct = default, bool tellOwner = true) =>
        In(tenantId, action, async (services, inside) => (0, await work(services, inside)), ct, tellOwner);
}
