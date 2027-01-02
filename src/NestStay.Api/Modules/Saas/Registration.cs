using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Modules.Identity;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Saas;

// What a new business brings with it when its workspace is made.
public static class NewBusiness
{
    const int ReferralsPerDay = 10;

    // Runs inside the transaction that made the workspace, so there is never a workspace without a profile and a plan.
    public static async Task Open(NestStayDbContext db, Tenant tenant, string owner, string email, string phone, string planKey, string referralCode, bool verified, CancellationToken ct = default)
    {
        var rules = await new PlatformRulesService(db).Get(ct);
        var profile = SaasSetup.NewProfile(tenant.Id, owner, email, phone, verified);
        // Only remembered, so that the setup guide can suggest it.
        if (planKey != "" && await db.Plans.AnyAsync(p => p.Key == planKey && p.IsPublished && !p.IsArchived && p.ForTenantId == null, ct)) profile.PlanKey = planKey;
        if (rules.ApprovalRequired) profile.Status = "Pending";
        db.TenantProfiles.Add(profile);
        await SubscriptionService.Trial(db, tenant.Id, ct);
        if (referralCode != "") await Refer(db, tenant.Id, email, phone, referralCode, ct);
        db.AuditEntries.Add(new AuditEntry { TenantId = tenant.Id, Action = "Register business", Entity = "account", Details = profile.PublicId });
        await db.SaveAcrossWorkspaces(ct);
    }

    // A wrong or misused code never stops a registration. It is written down and not counted.
    static async Task Refer(NestStayDbContext db, int tenantId, string email, string phone, string code, CancellationToken ct)
    {
        var from = await db.TenantProfiles.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(p => p.ReferralCode == code.Trim().ToUpper(), ct);
        if (from == null) return;
        static string Plain(string address) { var parts = address.Trim().ToLowerInvariant().Split('@'); return parts.Length == 2 ? parts[0].Split('+')[0].Replace(".", "") + "@" + parts[1] : address; }
        var (day, number) = (DateTimeOffset.UtcNow.AddDays(-1), OtpService.Normalize(phone));
        var problem = from.Status != "Active" ? "The referring business is not active."
            : Plain(from.Email) == Plain(email) || number != null && OtpService.Normalize(from.Phone) == number ? "The same contact details as the referring business."
            : number != null && await db.TenantProfiles.IgnoreQueryFilters().AnyAsync(p => p.Phone == phone && p.TenantId != tenantId, ct) ? "This phone number already belongs to another business."
            : await db.Referrals.IgnoreQueryFilters().CountAsync(r => r.ReferrerTenantId == from.TenantId && r.CreatedAt > day, ct) >= ReferralsPerDay ? "Too many registrations with this code in one day." : "";
        db.Referrals.Add(new Referral { TenantId = tenantId, ReferrerTenantId = from.TenantId, Code = from.ReferralCode, Status = problem == "" ? "Registered" : "Refused", Reason = problem });
    }
}
