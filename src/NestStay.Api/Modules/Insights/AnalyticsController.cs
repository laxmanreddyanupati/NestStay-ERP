using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NestStay.Api.Common;
using NestStay.Api.Files;
using NestStay.Api.Modules.Saas;

namespace NestStay.Api.Modules.Insights;

// New analysis is part of a plan. The reports it is built from stay available to everyone who had them.
[ApiController, Route("api/analytics"), Authorize(Roles = Access.Management)]
public sealed class AnalyticsController(BusinessAnalytics analytics, EntitlementService entitlements) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get([FromQuery] ListQuery query, string? compare, CancellationToken ct) { await entitlements.Require(PlanCatalog.AdvancedReports, ct); return Ok(await analytics.Get(query, compare, ct)); }

    [HttpGet("{section}")]
    public async Task<IActionResult> Section(string section, [FromQuery] ListQuery query, string? compare, string? format, CancellationToken ct)
    {
        await entitlements.Require(PlanCatalog.AdvancedReports, ct);
        var table = await analytics.Table(section, query, compare, ct);
        return string.IsNullOrEmpty(format) ? Ok(table) : Tabular.File(Response, table, format, $"NestStay-{section}-{Clock.Today:yyyy-MM-dd}");
    }
}
