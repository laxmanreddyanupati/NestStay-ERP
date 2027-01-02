using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NestStay.Api.Common;
using NestStay.Api.Files;
using NestStay.Api.Modules.Billing;

namespace NestStay.Api.Modules.Residents;

[ApiController, Route("api"), Authorize(Roles = Access.Management)]
public sealed class ResidentsController(ResidentService residents, ResidentAccessService access, DepositService deposits) : ControllerBase
{
    [HttpGet("residents")]
    public Task<IActionResult> List([FromQuery] ListQuery query, CancellationToken cancellationToken) => residents.List(query).ToResult(query, "residents", cancellationToken);

    [HttpGet("residents/lookup")]
    public async Task<IActionResult> Lookup([FromQuery] ListQuery query, CancellationToken cancellationToken) => Ok(await residents.Lookup(query, cancellationToken));

    [HttpPost("residents"), Transactional("Create", "residents")]
    public async Task<IActionResult> Admit(AdmissionRequest input, CancellationToken cancellationToken) => StatusCode(StatusCodes.Status201Created, await residents.Admit(input, cancellationToken));

    [Authorize(Roles = Access.Owners), HttpPost("residents/{id:int}/portal"), Transactional("Portal access", "residents")]
    public async Task<IActionResult> SetPortal(int id, PortalAccess input, CancellationToken cancellationToken) =>
        await residents.SetPortal(id, input.Enabled, input.Method, cancellationToken) is { } result ? Ok(result) : NoContent();

    [HttpPatch("admin/residents/{id:int}"), Transactional("Edit", "residents")]
    public async Task<IActionResult> UpdateProfile(int id, ProfileInput input) => Ok(await residents.UpdateProfile(id, input));

    [HttpPost("residents/{id:int}/transfer"), Transactional("Transfer", "residents")]
    public async Task<IActionResult> Transfer(int id, TransferRequest input) => Ok(await residents.Transfer(id, input));

    [HttpPost("residents/{id:int}/deposit"), Transactional("Collect", "residents")]
    public async Task<IActionResult> Collect(int id, DepositCollection input) => Ok(await deposits.Collect(id, input, IdempotencyKey.From(Request)));

    [HttpPost("residents/{id:int}/checkout"), Transactional("Checkout", "residents")]
    public async Task<IActionResult> Checkout(int id, CheckoutRequest input) => Ok(await residents.Checkout(id, input));

    [HttpGet("residents/{id:int}/profile")] public async Task<IActionResult> Profile(int id) => Ok(await access.Profile(id));
    [HttpPost("residents/{id:int}/notes"), Transactional("Add note", "residents")] public async Task<IActionResult> AddNote(int id, ResidentNoteInput input) { await access.AddNote(id, input); return NoContent(); }
    [HttpPost("residents/{id:int}/receipt-link"), Saas.OpenWhenExpired, Transactional("Share receipts", "residents")] public async Task<IActionResult> ShareReceipts(int id) => Ok(await access.ShareReceipts(id));
    [HttpDelete("residents/{id:int}/receipt-link"), Transactional("Stop sharing receipts", "residents")] public async Task<IActionResult> StopSharing(int id) { await access.StopSharing(id); return NoContent(); }

    [HttpGet("residents/{id:int}/stay")]
    public async Task<IActionResult> Stay(int id) => Ok(await residents.Stay(id));

    [HttpPatch("residents/{id:int}/stay"), Transactional("Edit", "residents")]
    public async Task<IActionResult> ChangeStay(int id, StayChange input) { await residents.ChangeStay(id, input); return NoContent(); }
}

[ApiController, Route("api/resident-documents"), Authorize(Roles = Access.ManagementAndResident)]
public sealed class ResidentDocumentsController(DocumentService documents) : ControllerBase
{
    [Authorize(Roles = Access.Management), HttpGet("pending")]
    public async Task<IActionResult> Pending([FromQuery] ListQuery query, CancellationToken cancellationToken) { query.Page ??= 1; return await documents.Pending(query).ToResult(query, "pending-documents", cancellationToken); }

    [HttpGet("kinds")] public async Task<IActionResult> Kinds() => Ok(await documents.Kinds());
    [Authorize(Roles = Access.Owners), HttpPut("kinds"), Transactional("Document rules", "documents")] public async Task<IActionResult> SaveKinds(List<DocumentKindInput> input) => Ok(await documents.SaveKinds(input));

    [HttpGet("resident/{residentId:int}")]
    public async Task<IActionResult> List(int residentId) => Ok(await documents.List(residentId));

    [RetryOnConflict, HttpPost("resident/{residentId:int}"), RequestSizeLimit(DocumentService.MaxBytes + 1024 * 1024)]
    public async Task<IActionResult> Upload(int residentId, IFormFile? file, [FromForm] string documentType = "Supporting", [FromForm] string? notes = null,
        [FromForm] DateOnly? expiresOn = null, CancellationToken cancellationToken = default) =>
        StatusCode(StatusCodes.Status201Created, await documents.Upload(residentId, file, documentType, notes, expiresOn, cancellationToken));

    [HttpGet("{id:int}/download")]
    public async Task<IActionResult> Download(int id, CancellationToken cancellationToken)
    {
        var (content, type, name) = await documents.Download(id, cancellationToken);
        return FileRules.Private(Response, content, type, name);
    }

    [HttpPost("{id:int}/link"), Saas.OpenWhenExpired] public async Task<IActionResult> Link(int id, CancellationToken cancellationToken) => Ok(await documents.Link(id, cancellationToken));

    [AllowAnonymous, Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("public-files"), HttpGet("~/api/public/files/{token}")]
    public async Task<IActionResult> Open([FromServices] FileLinks links, string token, CancellationToken cancellationToken)
    {
        var (content, type, name) = await links.Open(token, cancellationToken);
        Response.Headers["Referrer-Policy"] = "no-referrer";
        var file = FileRules.Private(Response, content, type, null);
        // A sandboxed page cannot show a PDF. The stored type was checked against the bytes, and nothing here may load or run.
        Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; img-src 'self'; frame-ancestors 'none'";
        Response.Headers.ContentDisposition = $"inline; filename*=UTF-8''{Uri.EscapeDataString(name)}";
        return file;
    }

    [Authorize(Roles = Access.Management), HttpPatch("{id:int}/verify")]
    public async Task<IActionResult> Verify(int id, DocumentVerification input) => Ok(await documents.Verify(id, input.Status, input.Notes));
}

public sealed record AdmissionRequest([MaxLength(150)] string Name, [MaxLength(30)] string Phone, [EmailAddress, MaxLength(256)] string? Email, int RoomId, int Bed, DateOnly JoinedOn, decimal? Rent,
    decimal Deposit, [MaxLength(200)] string? Organization, [MaxLength(200)] string? EmergencyContact, bool PortalEnabled = false, string? PhotoUrl = null, DateOnly? ExpectedVacating = null, string? PortalMethod = null, [MaxLength(10)] string? RentPlan = null, [MaxLength(10)] string? BillingCycle = null, [MaxLength(20)] string? DepositMethod = null);
public sealed record ProfileInput([MaxLength(150)] string Name, [MaxLength(30)] string Phone, [EmailAddress, MaxLength(256)] string? Email, [MaxLength(200)] string? Organization, [MaxLength(200)] string? EmergencyContact,
    DateOnly? DateOfBirth = null, [MaxLength(500)] string? Address = null, [MaxLength(60)] string? Occupation = null, [MaxLength(150)] string? GuardianName = null, [MaxLength(30)] string? GuardianPhone = null);
public sealed class PendingDocument
{
    public int Id { get; init; }
    public int ResidentId { get; init; }
    public string Resident { get; init; } = "";
    public string? Property { get; init; }
    public string? Room { get; init; }
    public string DocumentType { get; init; } = "";
    public string FileName { get; init; } = "";
    public DateTimeOffset CreatedAt { get; init; }
}
public sealed record TransferRequest(int RoomId, int Bed, decimal Rent);
public sealed record CheckoutRequest(DateOnly CheckoutDate, decimal Refund, decimal Damage = 0, decimal ApplyRent = 0);
public sealed record StayChange(DateOnly? ExpectedVacating, string? PhotoUrl);
public sealed record PortalAccess(bool Enabled, string? Method = null);
public sealed record DocumentVerification(string Status, string? Notes);
