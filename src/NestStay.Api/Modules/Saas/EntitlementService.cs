using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using NestStay.Api.Common;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Saas;

public enum Limit { Properties, Beds, Staff, StorageMb, Notifications, Automations }

// Open: everything. ReadOnly: the plan has ended, so records can be seen and exported but not changed.
// Closed: the platform has stopped this workspace, which leaves the account, billing, support and export pages.
public enum AccessMode { Open, ReadOnly, Closed }

public sealed record Entitlements(AccessMode Mode, string Message, string Status, PlanTerms Terms)
{
    public bool Has(string key) => Terms.Modules.Contains(key) || Terms.Features.Contains(key);
}

// The one place that answers "may this workspace do that?". Nothing else compares a plan, a price or a limit.
public sealed class EntitlementService(NestStayDbContext db, ITenantContext tenant, IMemoryCache cache)
{
    static object Key(int tenantId) => ("entitlements", tenantId);
    static readonly TimeSpan Life = TimeSpan.FromSeconds(30);

    public const string StoppedMessage = "This workspace is suspended. Your records are safe. You can still see your plan, download your records and contact support.";

    public static Entitlements Describe(TenantProfile? profile, Subscription? subscription)
    {
        // A workspace that was never given a subscription is set up by SaasSetup when the app starts.
        if (profile == null || subscription == null) return new(AccessMode.Closed, "This workspace is still being prepared. Try again in a minute.", "None", new());
        var terms = PlanCatalog.Read(subscription.TermsJson);
        var closed = profile.Status switch
        {
            "Active" => null,
            "Pending" => "Your workspace is waiting for approval. We will email you when it is ready.",
            "Rejected" => "This registration was not approved. Contact support for help.",
            "Archived" => "This workspace is archived. Its records are kept. Contact support to open it again.",
            _ => StoppedMessage
        };
        // Only the owner is shown this message, so the reason stays between them and the platform.
        if (closed != null && profile.Status is "Suspended" or "Rejected" && profile.StatusReason != "") closed += $" Reason: {profile.StatusReason.TrimEnd('.')}.";
        if (closed != null) return new(AccessMode.Closed, closed, subscription.Status, terms);
        return subscription.Status is "Expired" or "Cancelled"
            ? new(AccessMode.ReadOnly, $"Your {(subscription.Cycle == "Trial" ? "free trial" : "plan")} has ended. Your records are safe, and you can still see and export them. Choose a plan to make changes.", subscription.Status, terms)
            : new(AccessMode.Open, "", subscription.Status, terms);
    }

    public void Forget(int tenantId) => cache.Remove(Key(tenantId));

    public async Task<Entitlements> Current(CancellationToken ct = default)
    {
        if (cache.TryGetValue(Key(tenant.TenantId), out Entitlements? known)) return known!;
        var found = await Fresh(ct);
        return cache.Set(Key(tenant.TenantId), found, Life);
    }

    // Straight from the database, for a decision made under the workspace lock.
    public async Task<Entitlements> Fresh(CancellationToken ct = default) =>
        Describe(await db.TenantProfiles.AsNoTracking().SingleOrDefaultAsync(ct), await db.Subscriptions.AsNoTracking().SingleOrDefaultAsync(ct));

    static ApiException Upgrade(string message) => new(StatusCodes.Status402PaymentRequired, message);

    // A module or feature. Callers that only read old records should not ask.
    public async Task Require(string key, CancellationToken ct = default)
    {
        var current = await Current(ct);
        if (!current.Has(key)) throw Upgrade($"{PlanCatalog.NameOf(key)} is not part of your {current.Terms.Plan} plan. Choose a plan that includes it under Subscription.");
    }
    public async Task<bool> Has(string key, CancellationToken ct = default) => (await Current(ct)).Has(key);

    public static int? Of(PlanTerms terms, Limit limit) => limit switch { Limit.Properties => terms.Properties, Limit.Beds => terms.Beds, Limit.Staff => terms.Staff, Limit.StorageMb => terms.StorageMb, Limit.Notifications => terms.Notifications, _ => terms.Automations };
    public static string Name(Limit limit, int count = 2) => limit switch
    {
        Limit.Properties => count == 1 ? "property" : "properties", Limit.Beds => count == 1 ? "bed" : "beds", Limit.Staff => count == 1 ? "staff account" : "staff accounts", Limit.StorageMb => "MB of storage",
        Limit.Notifications => count == 1 ? "message this month" : "messages this month", _ => count == 1 ? "automation" : "automations"
    };

    // ---- What is used now ----

    static IQueryable<AppUser> ActiveStaff(NestStayDbContext db, int tenantId)
    {
        var now = DateTimeOffset.UtcNow;
        return db.Users.Where(u => u.TenantId == tenantId && StaffPermissions.StaffRoles.Contains(u.Role) && (u.LockoutEnd == null || u.LockoutEnd <= now));
    }

    public async Task<long> StorageBytes(CancellationToken ct = default) =>
        (await db.ResidentDocuments.IgnoreQueryFilters().Where(x => x.TenantId == tenant.TenantId).SumAsync(x => (long?)x.SizeBytes, ct) ?? 0) + (await db.OnboardingDocuments.IgnoreQueryFilters().Where(x => x.TenantId == tenant.TenantId).SumAsync(x => (long?)x.SizeBytes, ct) ?? 0)
        + (await db.Attachments.IgnoreQueryFilters().Where(x => x.TenantId == tenant.TenantId).SumAsync(x => (long?)x.SizeBytes, ct) ?? 0) + (await db.PropertyPhotos.IgnoreQueryFilters().Where(x => x.TenantId == tenant.TenantId).SumAsync(x => (long?)x.SizeBytes, ct) ?? 0);

    public static DateOnly Month => new(Clock.Today.Year, Clock.Today.Month, 1);

    public async Task<int> Used(Limit limit, CancellationToken ct = default)
    {
        // Filters by property must not hide what other properties use.
        switch (limit)
        {
            case Limit.Properties: return await db.Properties.IgnoreQueryFilters().CountAsync(p => p.TenantId == tenant.TenantId && !p.IsArchived, ct);
            case Limit.Beds: return await db.Rooms.IgnoreQueryFilters().Where(r => r.TenantId == tenant.TenantId && !r.IsArchived && !r.Property!.IsArchived).SumAsync(r => (int?)r.Capacity, ct) ?? 0;
            case Limit.Staff: return await ActiveStaff(db, tenant.TenantId).CountAsync(ct);
            case Limit.StorageMb: return (int)Math.Min(int.MaxValue, (await StorageBytes(ct) + 1024 * 1024 - 1) / (1024 * 1024));
            case Limit.Notifications:
                var start = Clock.StartOf(Month);
                // Counted when a provider accepts it, or while it is being sent. What NestStay itself writes to an owner is free.
                return await db.NotificationDeliveries.CountAsync(d => (d.SentAt >= start || d.Status == "Sending") && d.Channel != "InApp" && (d.Template == null || d.Template != "platform"), ct);
            default: return await db.AutomationSettings.CountAsync(s => s.Enabled, ct);
        }
    }

    // Does the work, then compares what is used before and after. It must run under the workspace lock, where nobody else can
    // add anything in between, so requests sent together cannot pass the limit. Throwing leaves the transaction uncommitted.
    public async Task Within(Limit limit, Func<Task> work, CancellationToken ct = default)
    {
        if (db.Database.CurrentTransaction == null) throw new InvalidOperationException("A limit is checked inside the workspace's transaction.");
        var current = await Fresh(ct);
        if (Of(current.Terms, limit) is not { } most) { await work(); return; }
        var before = await Used(limit, ct);
        await work();
        var after = await Used(limit, ct);
        if (after > before && after > most) throw Upgrade($"Your {current.Terms.Plan} plan includes {most} {Name(limit, most)}, and this would make {after}. Choose a larger plan under Subscription.");
    }

    // Called with the lock held, before the row for the file is saved. The answer is how much one kind of file may use at most:
    // what the server's settings say or, for a workspace from before plans existed, the limit it always had.
    public async Task<long> RequireStorage(long bytes, long? configured = null, long earlier = long.MaxValue, CancellationToken ct = default)
    {
        var current = await Fresh(ct);
        if (current.Terms.StorageMb is { } most && await StorageBytes(ct) + bytes > most * 1024L * 1024) throw tenant.Role != "Owner" ? ApiException.Conflict("The property cannot accept more files right now. Contact them for help.") : Upgrade($"Your {current.Terms.Plan} plan includes {most} MB of storage, and there is not enough left for this file. Remove files you no longer need, or choose a larger plan under Subscription.");
        return configured ?? (current.Status == "Legacy" ? earlier : long.MaxValue);
    }

    // For showing: null is no limit.
    public async Task<long?> DocumentLimit(long? configured, long earlier, CancellationToken ct) =>
        await Current(ct) is var current && configured != null ? configured : current.Status == "Legacy" ? earlier : current.Terms.StorageMb * 1024L * 1024;

    // How many more messages may be sent this month. Null is no limit.
    public async Task<int?> MessagesLeft(CancellationToken ct = default) =>
        (await Current(ct)).Terms.Notifications is { } most ? Math.Max(0, most - await Used(Limit.Notifications, ct)) : null;
}

// Pages that work whatever state the workspace is in: signing in, the account, billing, support and export.
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class AlwaysOpenAttribute : Attribute;

// Changes that stay possible after a plan has ended, such as a resident paying rent.
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class OpenWhenExpiredAttribute : Attribute;

// What a platform account may do before it has set up two-step verification: only set it up.
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class BeforeTwoStepAttribute : Attribute;

// The permission a PlatformStaff account needs. A platform action without one is for a SuperAdmin.
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class PlatformPermissionAttribute(string permission) : Attribute { public string Permission => permission; }

public static class PlatformPermissions
{
    public const string Businesses = "businesses", Billing = "billing", Plans = "plans", Support = "support", Marketing = "marketing", Health = "health", Audit = "audit", Overview = "overview";
    public static readonly PlanItem[] All =
    [
        new(Overview, "Overview and analytics", "Totals for the whole platform"), new(Businesses, "Businesses", "Approve, suspend and look after customer accounts"), new(Billing, "Billing", "Invoices, payments, credits and refunds"),
        new(Plans, "Plans and offers", "Plans, prices and promotional codes"), new(Support, "Support", "Customer tickets"), new(Marketing, "Announcements and enquiries", "Messages to customers and website enquiries"),
        new(Health, "System health", "Integrations, background work and retries"), new(Audit, "Audit log", "What platform administrators did")
    ];
}

// Runs for every signed-in request, after the role has been checked.
public sealed class WorkspaceGate(NestStayDbContext db, ITenantContext tenant, EntitlementService entitlements, UsageCounter usage) : IAsyncAuthorizationFilter
{
    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var endpoint = context.ActionDescriptor.EndpointMetadata;
        if (tenant.UserId == 0 || endpoint.OfType<IAllowAnonymous>().Any()) return;
        var (http, ct) = (context.HttpContext, context.HttpContext.RequestAborted);
        if (Access.IsPlatform(tenant.Role)) { await Platform(endpoint, ct); return; }

        usage.Call(tenant.TenantId);
        if (endpoint.OfType<AlwaysOpenAttribute>().Any()) return;
        var current = await entitlements.Current(ct);
        if (current.Mode == AccessMode.Closed) throw ApiException.Forbidden(tenant.Role == "Owner" ? current.Message : "This workspace is not available at the moment. Contact your property.");
        var route = (http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "";
        if (HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method))
        {
            if (http.Request.Query.ContainsKey("format")) usage.Report(tenant.TenantId);
            return;
        }
        if (current.Mode == AccessMode.ReadOnly && !endpoint.OfType<OpenWhenExpiredAttribute>().Any())
            throw new ApiException(StatusCodes.Status402PaymentRequired, tenant.Role == "Owner" ? current.Message : "Changes are paused for this property at the moment. Contact the property's owner.");
        // A resident uses what the property already runs, and is not asked to buy a plan.
        if (tenant.Role == "Resident") return;
        if (PlanCatalog.ModuleOf(route, http.Request.RouteValues["module"]?.ToString()) is { } module) await entitlements.Require(module, ct);
    }

    async Task Platform(IList<object> endpoint, CancellationToken ct)
    {
        if (!endpoint.OfType<BeforeTwoStepAttribute>().Any() && !endpoint.OfType<AllowTemporaryPasswordAttribute>().Any()
            && !await db.Users.AnyAsync(u => u.Id == tenant.UserId && u.TwoFactorEnabled, ct))
            throw ApiException.Forbidden("Set up two-step verification first. Platform accounts cannot be used without it.");
        if (tenant.Role == "SuperAdmin") return;
        // The closest attribute decides, so one action can ask for more than its controller does.
        if (endpoint.OfType<PlatformPermissionAttribute>().LastOrDefault() is not { } needed)
        {
            if (endpoint.OfType<IAuthorizeData>().Any(a => a.Roles == Access.Platform)) throw ApiException.Forbidden("Only a platform owner can do this.");
            return;
        }
        var granted = await db.PlatformMembers.Where(m => m.UserId == tenant.UserId).Select(m => m.Permissions).SingleOrDefaultAsync(ct) ?? "";
        if (!granted.Split(',').Contains(needed.Permission)) throw ApiException.Forbidden("Your platform account does not include this. Ask a platform owner.");
    }
}
