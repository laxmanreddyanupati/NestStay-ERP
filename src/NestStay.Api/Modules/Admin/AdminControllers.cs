using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NestStay.Api.Common;
using NestStay.Api.Modules.Saas;
using NestStay.Domain;

namespace NestStay.Api.Modules.Admin;

[ApiController, Route("api/staff-access"), Authorize(Roles = Access.Owners)]
public sealed class StaffAccessController(StaffService staff) : ControllerBase
{
    [HttpGet] public Task<IActionResult> List([FromQuery] ListQuery query, CancellationToken cancellationToken) => staff.List(query).ToResult(query, "staff-accounts", cancellationToken);
    [HttpGet("permissions")] public IActionResult Permissions() => Ok(StaffPermissions.Modules);
    [HttpPost, Transactional("Create account", "StaffAccess")] public async Task<IActionResult> Create(ManagerAccount input) => StatusCode(StatusCodes.Status201Created, await staff.Create(input));
    [HttpPut("{id:int}/access"), OpenWhenExpired, Transactional("Change access", "StaffAccess")] public async Task<IActionResult> SetAccess(int id, StaffAccessChange input) { await staff.SetAccess(id, input); return NoContent(); }
    [HttpPut("{id:int}/properties"), Transactional("Assign properties", "StaffAccess")] public async Task<IActionResult> Assign(int id, int[] propertyIds) { await staff.Assign(id, propertyIds); return NoContent(); }
    [HttpPut("{id:int}/properties/{propertyId:int}/modules"), Transactional("Limit modules", "StaffAccess")] public async Task<IActionResult> Limit(int id, int propertyId, string[] modules) { await staff.Limit(id, propertyId, modules); return NoContent(); }
    [HttpPost("{id:int}/reset-mfa"), OpenWhenExpired, Transactional("Reset two-step verification", "StaffAccess")] public async Task<IActionResult> ResetMfa(int id) { await staff.ResetMfa(id); return NoContent(); }
}

[ApiController, Route("api/workspace"), Authorize(Roles = Access.Owners)]
public sealed class WorkspaceController(StaffService staff) : ControllerBase
{
    [HttpGet] public async Task<IActionResult> Get() => Ok(await staff.Workspace());
}

[ApiController, Route("api/staff-work"), Authorize(Roles = Access.Staff)]
public sealed class StaffWorkController(StaffService staff) : ControllerBase
{
    [HttpGet] public async Task<IActionResult> Work() => Ok(await staff.Work());
}

[ApiController, Route("api/admin/audit"), Authorize(Roles = Access.Owners)]
public sealed class AuditController(AuditService audit) : ControllerBase
{
    [HttpGet] public async Task<IActionResult> List([FromQuery] ListQuery query, string? module, string? action, CancellationToken cancellationToken) => Ok(await audit.List(query, module, action, cancellationToken));
}

[ApiController, Route("api/super-admin"), Authorize(Roles = Access.Platform)]
public sealed class PlatformController(PlatformService platform) : ControllerBase
{
    [HttpGet("overview"), PlatformPermission(PlatformPermissions.Overview)] public async Task<IActionResult> Overview([FromQuery] ListQuery query, CancellationToken cancellationToken) => Ok(await platform.Overview(query, cancellationToken));
    [HttpPost("reset-mfa")] public async Task<IActionResult> ResetMfa(AccountEmail input) { await platform.ResetMfa(input.Email); return NoContent(); }
}

public sealed record ManagerAccount([Required, MaxLength(100)] string Name, [Required, EmailAddress, MaxLength(256)] string Email, [Required, MinLength(12), MaxLength(256)] string TemporaryPassword, string Role = "Manager");
public sealed record StaffAccessChange(string Role, bool Enabled);
public sealed record AccountEmail([Required, EmailAddress, MaxLength(256)] string Email);
