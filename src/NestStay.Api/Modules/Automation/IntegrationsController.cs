using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NestStay.Api.Common;
using NestStay.Api.Files;

namespace NestStay.Api.Modules.Automation;

[ApiController, Route("api/integrations"), Authorize(Roles = Access.Owners)]
[Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("integrations")]
public sealed class IntegrationsController(IntegrationService integrations, StorageReport storage) : ControllerBase
{
    [HttpGet] public async Task<IActionResult> List(CancellationToken ct) => Ok(await integrations.List(ct));
    [HttpPost("{key}/test")] public async Task<IActionResult> Test(string key, CancellationToken ct) => Ok(await integrations.Test(key, ct));
    [HttpGet("storage")] public async Task<IActionResult> Storage(CancellationToken ct) => Ok(await storage.Get(ct));
}
