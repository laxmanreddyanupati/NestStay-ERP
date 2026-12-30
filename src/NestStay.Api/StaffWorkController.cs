using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api;
[ApiController, Route("api/staff-work"), Authorize(Roles = StaffPermissions.ManagementRoles)]
public sealed class StaffWorkController(NestStayDbContext db, ITenantContext tenant) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Dashboard()
    {
        var modules = OperationsController.Specs.Keys.Where(m => StaffPermissions.CanReadModule(tenant.Role, m)).ToArray();
        var canManageNotices = StaffPermissions.CanManageModule(tenant.Role, "notices");
        var totals = await db.Records.Where(r => modules.Contains(r.Module) && (r.Module != "notices" || canManageNotices || r.Status == "Published"))
            .GroupBy(r => new { r.Module, r.Status }).Select(g => new { g.Key.Module, g.Key.Status, count = g.Count() }).ToListAsync();
        return Ok(new { role = tenant.Role, modules = modules.Select(m => new { name = m, writable = StaffPermissions.CanManageModule(tenant.Role, m),
            spec = OperationsController.Specs[m] }), totals,
            properties = await db.Properties.Where(p => !p.IsArchived).Select(p => new { p.Id, p.Name }).ToListAsync() });
    }
}
