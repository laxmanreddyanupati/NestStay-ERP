using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using NestStay.Api.Common;
using NestStay.Api.Files;
using NestStay.Api.Modules.Residents;

namespace NestStay.Api.Modules.Onboarding;

[ApiController, Route("api/onboarding"), Authorize(Roles = Access.Management)]
public sealed class OnboardingController(OnboardingService onboarding) : ControllerBase
{
    [HttpGet] public async Task<IActionResult> List([FromQuery] ListQuery query, CancellationToken cancellationToken) { query.Page ??= 1; return await onboarding.List(query).ToResult(query, "registrations", cancellationToken); }
    [HttpGet("{id:int}")] public async Task<IActionResult> Get(int id) => Ok(await onboarding.Get(id));
    [HttpPost, Transactional("Invite", "onboarding")] public async Task<IActionResult> Invite(InviteInput input) => StatusCode(StatusCodes.Status201Created, await onboarding.Invite(input));
    [HttpPost("{id:int}/link"), Transactional("New link", "onboarding")] public async Task<IActionResult> Renew(int id, RenewInput input) => Ok(await onboarding.Renew(id, input.Days));
    [HttpPost("{id:int}/review"), Transactional("Review", "onboarding")] public async Task<IActionResult> Review(int id, ReviewInput input) { await onboarding.Review(id, input); return Ok(await onboarding.Get(id)); }
    [HttpPost("{id:int}/documents/{documentId:int}/verify"), Transactional("Verify document", "onboarding")] public async Task<IActionResult> Verify(int id, int documentId, DocumentVerification input) { await onboarding.VerifyDocument(id, documentId, input); return Ok(await onboarding.Get(id)); }
    [HttpPost("{id:int}/allocate"), Transactional("Allocate bed", "onboarding")] public async Task<IActionResult> Allocate(int id, BedChoice input) { await onboarding.Allocate(id, input.RoomId, input.Bed); return Ok(await onboarding.Get(id)); }
    [HttpPost("{id:int}/check-in"), Transactional("Check in", "onboarding")] public async Task<IActionResult> CheckIn(int id, OnboardingCheckIn input, CancellationToken cancellationToken) => StatusCode(StatusCodes.Status201Created, await onboarding.CheckIn(id, input, cancellationToken));

    [HttpGet("{id:int}/documents/{documentId:int}")]
    public async Task<IActionResult> Document(int id, int documentId, CancellationToken cancellationToken)
    {
        var (content, type, name) = await onboarding.ReadDocument(id, documentId, cancellationToken);
        return FileRules.Private(Response, content, type, name);
    }
}

// The token travels in a header. In the address it would reach proxy logs and browser history.
[ApiController, Route("api/public/registration"), AllowAnonymous, EnableRateLimiting("public")]
public sealed class RegistrationController(RegistrationService registration) : ControllerBase
{
    const string Header = "X-Registration-Token";

    [HttpGet] public async Task<IActionResult> Get([FromHeader(Name = Header)] string? token) { Response.Headers.CacheControl = "no-store"; return Ok(await registration.Get(token)); }

    [RetryOnConflict, HttpPost("documents"), RequestSizeLimit(DocumentService.MaxBytes + 1024 * 1024)]
    public async Task<IActionResult> Upload([FromHeader(Name = Header)] string? token, [FromForm] string? documentType, IFormFile? file, CancellationToken cancellationToken) => Ok(await registration.AddDocument(token, documentType, file, cancellationToken));

    [RetryOnConflict, HttpPost] public async Task<IActionResult> Submit([FromHeader(Name = Header)] string? token, RegistrationInput input, CancellationToken cancellationToken) => Ok(await registration.Submit(token, input, cancellationToken));
}
