using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NestStay.Infrastructure;

namespace NestStay.Api;

[ApiController, Route("api/super-admin"), Authorize(Roles = "SuperAdmin")]
public sealed class SuperAdminController(NestStayDbContext db) : ControllerBase
{
    [HttpGet("overview")]
    public async Task<IActionResult> Overview()
    {
        var tenants = await db.Tenants.AsNoTracking().Select(t => new { t.Id, t.Name, t.Slug, properties = db.Properties.IgnoreQueryFilters().Count(p => p.TenantId == t.Id && !p.IsArchived), residents = db.Residents.IgnoreQueryFilters().Count(r => r.TenantId == t.Id && r.Status == "Active"), users = db.Users.IgnoreQueryFilters().Count(u => u.TenantId == t.Id) }).ToListAsync();
        return Ok(new { totalTenants = tenants.Count, totalProperties = tenants.Sum(x => x.properties), totalResidents = tenants.Sum(x => x.residents), tenants });
    }
}
