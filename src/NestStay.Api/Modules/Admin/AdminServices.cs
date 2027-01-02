using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Modules.Identity;
using NestStay.Api.Modules.Operations;
using NestStay.Api.Modules.Saas;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Admin;

// Staff accounts in the owner's workspace. Users have no query filter, so every lookup names the tenant.
public sealed class StaffService(NestStayDbContext db, ITenantContext tenant, UserManager<AppUser> users, SessionService sessions, MfaService mfa, AuditScope audit, EntitlementService entitlements)
{
    IQueryable<AppUser> Staff => db.Users.Where(u => u.TenantId == tenant.TenantId && StaffPermissions.StaffRoles.Contains(u.Role));
    async Task<AppUser> Find(int id) => await Staff.SingleOrDefaultAsync(u => u.Id == id) ?? throw ApiException.NotFound("Staff account not found.");

    public IQueryable<StaffRow> List(ListQuery query)
    {
        var now = DateTimeOffset.UtcNow;
        var source = Staff.AsNoTracking();
        if (query.Term is { } term) source = source.Where(u => u.Name.ToLower().Contains(term) || u.Email!.ToLower().Contains(term));
        if (query.PropertyId is { } property) source = source.Where(u => db.PropertyMemberships.Any(m => m.UserId == u.Id && m.PropertyId == property));
        source = query.Status switch
        {
            null or "" => source,
            "Enabled" => source.Where(u => u.LockoutEnd == null || u.LockoutEnd <= now),
            "Disabled" => source.Where(u => u.LockoutEnd > now),
            var role => source.Where(u => u.Role == role)
        };
        source = query.Sort switch { "email" => source.By(u => u.Email, query.Descending), "role" => source.By(u => u.Role, query.Descending).ThenBy(u => u.Name), _ => source.By(u => u.Name, query.Descending).ThenBy(u => u.Id) };
        return source.Select(u => new StaffRow
        {
            Id = u.Id, Name = u.Name, Email = u.Email, Role = u.Role, Enabled = u.LockoutEnd == null || u.LockoutEnd <= now, TwoFactorEnabled = u.TwoFactorEnabled,
            PropertyIds = db.PropertyMemberships.Where(m => m.UserId == u.Id).Select(m => m.PropertyId).ToArray(),
            Limits = db.PropertyMemberships.Where(m => m.UserId == u.Id && m.Modules != "").Select(m => new StaffLimit(m.PropertyId, m.Modules)).ToArray()
        });
    }

    public async Task<StaffRow> Create(ManagerAccount input)
    {
        if (!StaffPermissions.IsStaff(input.Role)) throw ApiException.Invalid("Choose a staff role.");
        var email = input.Email.Trim();
        var user = new AppUser { Name = input.Name.Trim(), Email = email, UserName = email, TenantId = tenant.TenantId, Role = input.Role, MustChangePassword = true, TemporaryPasswordUntil = AccountService.TemporaryUntil(), EmailConfirmed = true };
        await entitlements.Within(Saas.Limit.Staff, async () => AccountService.Check(await users.CreateAsync(user, input.TemporaryPassword)));
        (audit.EntityId, audit.Details) = (user.Id, input.Role);
        return new StaffRow { Id = user.Id, Name = user.Name, Email = user.Email, Role = user.Role, Enabled = true };
    }

    public async Task SetAccess(int id, StaffAccessChange input)
    {
        if (!StaffPermissions.IsStaff(input.Role)) throw ApiException.Invalid("Choose a staff role.");
        var user = await Find(id);
        await entitlements.Within(Saas.Limit.Staff, async () =>
        {
            (user.Role, user.LockoutEnabled, user.LockoutEnd) = (input.Role, true, input.Enabled ? null : DateTimeOffset.MaxValue);
            AccountService.Check(await users.UpdateAsync(user), conflict: true);
        });
        // A changed role or a disabled account must not keep working on an old sign-in.
        await sessions.EndAll(user);
        audit.Details = input.Enabled ? input.Role : "Disabled";
    }

    public async Task Assign(int id, int[] propertyIds)
    {
        if (propertyIds.Length > 500 || propertyIds.Distinct().Count() != propertyIds.Length) throw ApiException.Invalid("Choose distinct properties.");
        await Find(id);
        if (await db.Properties.CountAsync(p => propertyIds.Contains(p.Id) && !p.IsArchived) != propertyIds.Length) throw ApiException.Invalid("Choose active properties belonging to your workspace.");
        // Properties that stay assigned keep their module limits.
        var current = await db.PropertyMemberships.Where(m => m.UserId == id).ToListAsync();
        db.PropertyMemberships.RemoveRange(current.Where(m => !propertyIds.Contains(m.PropertyId)));
        await db.Properties.Where(p => p.ManagerUserId == id && !propertyIds.Contains(p.Id)).ExecuteUpdateAsync(s => s.SetProperty(p => p.ManagerUserId, (int?)null));
        db.PropertyMemberships.AddRange(propertyIds.Except(current.Select(m => m.PropertyId)).Select(p => new PropertyMembership { UserId = id, PropertyId = p }));
        audit.Details = string.Join(",", propertyIds);
        await db.SaveChangesAsync();
    }

    // Narrows what someone may use at one property. An empty list gives back everything their role allows.
    public async Task Limit(int id, int propertyId, string[] modules)
    {
        var user = await Find(id);
        var membership = await db.PropertyMemberships.SingleOrDefaultAsync(m => m.UserId == id && m.PropertyId == propertyId) ?? throw ApiException.NotFound("Assign this property first.");
        var allowed = RecordCatalog.Modules.Keys.Where(m => StaffPermissions.CanReadModule(user.Role, m)).ToList();
        if (modules.Except(allowed).Any()) throw ApiException.Invalid("Choose modules that this role can use.");
        var chosen = allowed.Where(modules.Contains).ToList();
        membership.Modules = chosen.Count == allowed.Count ? "" : string.Join(",", chosen);
        audit.Details = $"Property {propertyId}: {(membership.Modules == "" ? "all modules" : membership.Modules)}";
        await db.SaveChangesAsync();
    }

    public async Task ResetMfa(int id) => await mfa.Reset(await Find(id));

    public async Task<object> Workspace() => await db.Tenants.Where(t => t.Id == tenant.TenantId).Select(t => new { t.Name, t.Slug }).SingleAsync();

    // The landing page for department staff.
    public async Task<object> Work()
    {
        var modules = RecordCatalog.Modules.Keys.Where(m => StaffPermissions.CanReadModule(tenant.Role, m)).ToArray();
        var allNotices = StaffPermissions.CanManageModule(tenant.Role, "notices");
        return new
        {
            role = tenant.Role, modules = modules.Select(m => new { name = m, writable = StaffPermissions.CanManageModule(tenant.Role, m), spec = RecordCatalog.Modules[m] }),
            totals = await db.Records.Where(r => modules.Contains(r.Module) && r.Status != "Archived" && (r.Module != "notices" || allNotices || r.Status == "Published"))
                .GroupBy(r => new { r.Module, r.Status }).Select(g => new { g.Key.Module, g.Key.Status, count = g.Count() }).OrderBy(x => x.Module).ThenBy(x => x.Status).ToListAsync(),
            assignedToMe = await db.MaintenanceTickets.CountAsync(t => t.AssigneeUserId == tenant.UserId && t.ResolvedAt == null) + await (from w in db.WorkItems join r in db.Records on w.RecordId equals r.Id where w.AssigneeUserId == tenant.UserId && w.CompletedAt == null && r.Status != "Cancelled" && r.Status != "Archived" select w).CountAsync(),
            properties = await db.Properties.Where(p => !p.IsArchived).OrderBy(p => p.Name).Select(p => new { p.Id, p.Name }).ToListAsync()
        };
    }
}

public sealed class AuditService(NestStayDbContext db)
{
    public async Task<Paged<AuditRow>> List(ListQuery query, string? module, string? action, CancellationToken cancellationToken)
    {
        var rows = from a in db.AuditEntries.AsNoTracking()
                   join u in db.Users on new { a.TenantId, Id = a.UserId } equals new { u.TenantId, Id = (int?)u.Id } into people
                   from u in people.DefaultIfEmpty()
                   select new AuditRow { Id = a.Id, UserId = a.UserId, User = u.Name ?? "System", Action = a.Action, Entity = a.Entity, EntityId = a.EntityId, CreatedAt = a.CreatedAt, Details = a.Details };
        if (query.Term is { } term) rows = rows.Where(a => a.User.ToLower().Contains(term) || a.Entity.ToLower().Contains(term) || a.Action.ToLower().Contains(term) || a.Details.ToLower().Contains(term) || a.EntityId.ToString() == term);
        if (!string.IsNullOrWhiteSpace(module)) rows = rows.Where(a => a.Entity == module);
        if (!string.IsNullOrWhiteSpace(action)) rows = rows.Where(a => a.Action == action);
        if (query.From is { } from) { var start = Clock.StartOf(from); rows = rows.Where(a => a.CreatedAt >= start); }
        if (query.To is { } to) { var end = Clock.StartOf(to.AddDays(1)); rows = rows.Where(a => a.CreatedAt < end); }
        return await rows.OrderByDescending(a => a.Id).ToPage(query, cancellationToken);
    }
}

// Platform administrators see totals for each workspace, never its residents or records.
public sealed class PlatformService(NestStayDbContext db, MfaService mfa, ITenantContext tenant, ILogger<PlatformService> logger)
{
    public async Task<object> Overview(ListQuery query, CancellationToken cancellationToken)
    {
        var source = db.Tenants.AsNoTracking().Where(t => t.Slug != "platform");
        if (query.Term is { } term) source = source.Where(t => t.Name.ToLower().Contains(term));
        source = query.Sort == "name" ? source.By(t => t.Name, query.Descending).ThenBy(t => t.Id) : source.OrderByDescending(t => t.Id);
        query.Page ??= 1;
        var page = await source.Select(t => new
        {
            t.Id, t.Name, t.Slug, properties = db.Properties.IgnoreQueryFilters().Count(p => p.TenantId == t.Id && !p.IsArchived),
            residents = db.Residents.IgnoreQueryFilters().Count(r => r.TenantId == t.Id && r.Status == "Active"), users = db.Users.Count(u => u.TenantId == t.Id)
        }).ToPage(query, cancellationToken);
        return new
        {
            totalTenants = await db.Tenants.CountAsync(t => t.Slug != "platform", cancellationToken), totalProperties = await db.Properties.IgnoreQueryFilters().CountAsync(p => !p.IsArchived, cancellationToken),
            totalResidents = await db.Residents.IgnoreQueryFilters().CountAsync(r => r.Status == "Active", cancellationToken), tenants = page.Items, page.Page, page.PageSize, page.Total
        };
    }

    public async Task ResetMfa(string email)
    {
        var user = await db.Users.IgnoreQueryFilters().SingleOrDefaultAsync(u => u.NormalizedEmail == email.Trim().ToUpperInvariant()) ?? throw ApiException.NotFound("Account not found.");
        if (user.Id == tenant.UserId) throw ApiException.Invalid("Use your own security settings for your account.");
        if (!user.TwoFactorEnabled) throw ApiException.Conflict("Two-step verification is already off for this account.");
        await mfa.Reset(user);
        // Recorded in the account's own workspace, so its owner can see that this happened.
        db.AuditEntries.Add(new AuditEntry { TenantId = user.TenantId, Action = "Two-step verification reset by platform", Entity = "accounts", EntityId = user.Id });
        await db.SaveAcrossWorkspaces();
        logger.LogWarning("Platform administrator {AdminId} reset two-step verification for user {UserId}", tenant.UserId, user.Id);
    }
}

public sealed class StaffRow
{
    public int Id { get; init; }
    public string Name { get; init; } = "";
    public string? Email { get; init; }
    public string Role { get; init; } = "";
    public bool Enabled { get; init; }
    public bool TwoFactorEnabled { get; init; }
    public int[] PropertyIds { get; init; } = [];
    public StaffLimit[] Limits { get; init; } = [];
}
public sealed record StaffLimit(int PropertyId, string Modules);
public sealed class AuditRow
{
    public int Id { get; init; }
    public int? UserId { get; init; }
    public string User { get; init; } = "";
    public string Action { get; init; } = "";
    public string Entity { get; init; } = "";
    public int? EntityId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public string Details { get; init; } = "";
}
