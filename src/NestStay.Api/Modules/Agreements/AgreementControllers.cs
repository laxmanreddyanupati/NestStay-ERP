using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using NestStay.Api.Common;
using NestStay.Api.Modules.Residents;

namespace NestStay.Api.Modules.Agreements;

[ApiController, Route("api/agreements"), Authorize(Roles = Access.Owners)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AgreementsController(AgreementService agreements, IdentityReviews checks) : ControllerBase
{
    [HttpGet] public async Task<IActionResult> Agreements([FromQuery] ListQuery query, CancellationToken ct) => Ok(await agreements.List(query, ct));
    [HttpGet("templates/{id:int}")] public async Task<IActionResult> Template(int id) => Ok(await agreements.Template(id));
    [HttpPut("templates/{id:int}"), Transactional("Save agreement template", "agreements")]
    public async Task<IActionResult> Save(int id, TermsInput input) { await agreements.SaveTemplate(id, input); return NoContent(); }
    [HttpGet("prepare/{id:int}")] public async Task<IActionResult> Prepare(int id) => Ok(await agreements.Prepare(id));
    [HttpPost, EnableRateLimiting("accounts")] public async Task<IActionResult> Issue(IssueAgreement input, CancellationToken ct) => Ok(await agreements.Issue(input, ct));
    [HttpPost("{id:int}/approve"), Transactional("Approve agreement", "agreements")]
    public async Task<IActionResult> Approve(int id, Confirmation input, CancellationToken ct) { await agreements.Approve(id, input, ct); return NoContent(); }
    [HttpGet("~/api/kyc")] public async Task<IActionResult> Checks([FromQuery] ListQuery query, CancellationToken ct) => Ok(await checks.List(query, ct));
    [HttpPost("~/api/kyc/{id:int}/review"), Transactional("Manual review", "kyc")]
    public async Task<IActionResult> Review(int id, ReviewDecision input) { await checks.Review(id, input); return NoContent(); }
}

[ApiController, Route("api/resident"), Authorize(Roles = Access.Resident)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ResidentAgreementsController(PortalService portal, AgreementService agreements, IdentityReviews checks) : ControllerBase
{
    [HttpGet("agreements")]
    public async Task<IActionResult> Mine([FromQuery] int? page, CancellationToken ct)
    {
        var resident = await portal.Current();
        return Ok(new { agreements = await agreements.List(new ListQuery { ResidentId = resident.Id, Page = page, PageSize = 5 }, ct), identity = await checks.Mine(resident) });
    }

    [HttpPost("agreements/{id:int}/acknowledge"), Transactional("Acknowledge agreement", "agreements")]
    public async Task<IActionResult> Acknowledge(int id, Confirmation input) { await agreements.Respond(id, await portal.Current(), false, input); return NoContent(); }
    [HttpPost("agreements/{id:int}/renew"), Transactional("Request renewal", "agreements")]
    public async Task<IActionResult> Renew(int id, Confirmation input) { await agreements.Respond(id, await portal.Current(), true, input); return NoContent(); }
    [HttpPost("kyc"), EnableRateLimiting("accounts"), Transactional("Consent to check", "kyc")]
    public async Task<IActionResult> RequestCheck(IdentityConsent input) => Ok(new { id = await checks.Request(await portal.Current(), input) });
    [HttpPost("kyc/{id:int}/refresh"), EnableRateLimiting("accounts"), Transactional("Refresh check", "kyc")]
    public async Task<IActionResult> Refresh(int id) { await checks.Update(id, await portal.Current(), false); return NoContent(); }
    [HttpPost("kyc/{id:int}/withdraw"), Transactional("Withdraw consent", "kyc")]
    public async Task<IActionResult> Withdraw(int id) { await checks.Update(id, await portal.Current(), true); return NoContent(); }
}
