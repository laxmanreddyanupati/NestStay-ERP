using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api;

[ApiController, Route("api/staff-access"), Authorize(Roles = "Owner,SuperAdmin")]
public sealed class StaffAccessController(NestStayDbContext db, ITenantContext tenant, UserManager<AppUser> users) : ControllerBase
{
    [HttpPost]
    public async Task<IActionResult> Create(ManagerAccount input)
    {
        if (!StaffPermissions.IsStaff(input.Role)) return BadRequest("Choose a staff role.");
        await using var tx = await db.Database.BeginTransactionAsync();
        var user = new AppUser { Name = input.Name.Trim(), Email = input.Email.Trim(), UserName = input.Email.Trim(),
            TenantId = tenant.TenantId, Role = input.Role, MustChangePassword = true };
        var result = await users.CreateAsync(user, input.TemporaryPassword);
        if (!result.Succeeded) return BadRequest(string.Join(" ", result.Errors.Select(e => e.Description)));
        db.AuditEntries.Add(new AuditEntry { UserId = tenant.UserId, Entity = "StaffAccess", EntityId = user.Id, Action = "Create manager" });
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return Created($"/api/staff-access/{user.Id}", new { user.Id, user.Name, user.Email, user.Role, enabled = true, propertyIds = Array.Empty<int>() });
    }
    [HttpGet("permissions")]
    public IActionResult Permissions() => Ok(StaffPermissions.Modules);

    [HttpPut("{id:int}/access")]
    public async Task<IActionResult> Access(int id, StaffAccessChange input)
    {
        if (!StaffPermissions.IsStaff(input.Role)) return BadRequest("Choose a staff role.");
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == id && u.TenantId == tenant.TenantId && StaffPermissions.StaffRoles.Contains(u.Role));
        if (user == null) return NotFound();
        await using var tx = await db.Database.BeginTransactionAsync();
        user.Role = input.Role;
        user.LockoutEnabled = true;
        user.LockoutEnd = input.Enabled ? null : DateTimeOffset.MaxValue;
        if (!(await users.UpdateAsync(user)).Succeeded) return Conflict("Account changed. Refresh and retry.");
        if (!(await users.SetAuthenticationTokenAsync(user,"NestStay","SessionVersion",Guid.NewGuid().ToString("N"))).Succeeded)
            return Conflict("Account changed. Refresh and retry.");
        await db.RefreshTokens.Where(t=>t.UserId==id&&t.RevokedAt==null).ExecuteUpdateAsync(s=>s.SetProperty(t=>t.RevokedAt,DateTimeOffset.UtcNow));
        db.AuditEntries.Add(new AuditEntry { UserId=tenant.UserId, Entity="StaffAccess", EntityId=id,
            Action=input.Enabled?"Update role":"Revoke access", Details=input.Role });
        await db.SaveChangesAsync(); await tx.CommitAsync(); return NoContent();
    }
    [HttpGet]
    public async Task<IActionResult> List() => Ok(await db.Users
        .Where(u => u.TenantId == tenant.TenantId && StaffPermissions.StaffRoles.Contains(u.Role))
        .Select(u => new { u.Id, u.Name, u.Email, u.Role, enabled = u.LockoutEnd == null || u.LockoutEnd <= DateTimeOffset.UtcNow,
            propertyIds = db.PropertyMemberships.Where(m => m.UserId == u.Id).Select(m => m.PropertyId).ToArray() })
        .ToListAsync());

    [HttpPut("{id:int}/properties")]
    public async Task<IActionResult> Assign(int id, int[] propertyIds)
    {
        if (propertyIds.Length > 500 || propertyIds.Distinct().Count() != propertyIds.Length)
            return BadRequest("Choose distinct properties.");
        if (!await db.Users.AnyAsync(u => u.Id == id && u.TenantId == tenant.TenantId && StaffPermissions.StaffRoles.Contains(u.Role)))
            return NotFound();
        if (await db.Properties.CountAsync(p => propertyIds.Contains(p.Id) && !p.IsArchived) != propertyIds.Length)
            return BadRequest("Choose active properties belonging to your workspace.");
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        db.PropertyMemberships.RemoveRange(await db.PropertyMemberships.Where(m => m.UserId == id).ToListAsync());
        await db.SaveChangesAsync();
        db.PropertyMemberships.AddRange(propertyIds.Select(p => new PropertyMembership { UserId = id, PropertyId = p }));
        db.AuditEntries.Add(new AuditEntry { UserId = tenant.UserId, Entity = "StaffAccess", EntityId = id,
            Action = "Assign properties", Details = string.Join(",", propertyIds) });
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return NoContent();
    }
}
public sealed record ManagerAccount([Required, MaxLength(100)] string Name,
    [Required, EmailAddress, MaxLength(256)] string Email,
    [Required, MinLength(12), MaxLength(256)] string TemporaryPassword, string Role = "Manager");
public sealed record StaffAccessChange(string Role, bool Enabled);
