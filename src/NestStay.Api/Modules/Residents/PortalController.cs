using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using NestStay.Api.Common;
using NestStay.Api.Files;
using NestStay.Api.Modules.Billing;
using NestStay.Api.Modules.Operations;
using NestStay.Api.Modules.Properties;

namespace NestStay.Api.Modules.Residents;

[ApiController, Route("api/resident"), Authorize(Roles = Access.Resident)]
public sealed class PortalController(PortalService portal, MaintenanceService maintenance, BillingDocumentService documents, RoomService rooms, MoveService moves, ResidentAccessService access) : ControllerBase
{
    [HttpGet("dashboard")] public async Task<IActionResult> Dashboard() => Ok(await portal.Dashboard());
    [HttpPost("ratings")] public async Task<IActionResult> Rate(MealRating input) => Ok(await portal.Rate(input));
    [HttpGet("receipts/{id:int}")] public async Task<IActionResult> Receipt(int id) => Ok(await portal.Receipt(id));
    [HttpGet("transfer-rooms")] public async Task<IActionResult> TransferRooms() => Ok(await portal.TransferRooms());
    [HttpGet("transfer-rooms/{id:int}/free-beds")] public async Task<IActionResult> FreeBeds(int id) => Ok(await portal.FreeBeds(id, rooms));
    [RetryOnConflict, HttpPost("transfer-requests")] public async Task<IActionResult> RequestTransfer(ResidentTransferRequest input) => StatusCode(StatusCodes.Status201Created, await portal.RequestTransfer(input));

    [HttpPost("notice/withdraw"), Transactional("Withdraw notice", "vacating")] public async Task<IActionResult> WithdrawNotice() { await moves.WithdrawOwnNotice((await portal.Current()).Id); return NoContent(); }
    [HttpPost("phone"), EnableRateLimiting("accounts")] public async Task<IActionResult> RequestPhone(PhoneChange input, CancellationToken cancellationToken) => Accepted(await access.RequestPhoneChange(await portal.Current(), input.Phone, cancellationToken));
    [HttpPost("phone/verify"), EnableRateLimiting("accounts")] public async Task<IActionResult> VerifyPhone(PhoneCode input) { await access.ConfirmPhoneChange(await portal.Current(), input.Code); return NoContent(); }

    [RetryOnConflict, HttpPost("requests/{module}")]
    public async Task<IActionResult> Create(string module, SelfServiceRequest input, CancellationToken cancellationToken) => StatusCode(StatusCodes.Status201Created, await portal.Create(module, input.Data, cancellationToken));

    [HttpGet("payments/{id:int}/receipt")]
    public async Task<IActionResult> ReceiptPdf(int id, CancellationToken cancellationToken)
    {
        var (content, name) = await documents.Receipt(id, (await portal.Current()).Id, cancellationToken);
        return FileRules.Private(Response, content, "application/pdf", name);
    }

    [HttpGet("invoices/{id:int}/pdf")]
    public async Task<IActionResult> InvoicePdf(int id, CancellationToken cancellationToken)
    {
        var (content, name) = await documents.Invoice(id, (await portal.Current()).Id, cancellationToken);
        return FileRules.Private(Response, content, "application/pdf", name);
    }

    [HttpPost("complaints/{id:int}/photos"), RequestSizeLimit(MaintenanceService.MaxPhotoBytes + 64 * 1024)]
    public async Task<IActionResult> AddPhoto(int id, IFormFile? file, CancellationToken cancellationToken) =>
        StatusCode(StatusCodes.Status201Created, await maintenance.AddPhoto(id, (await portal.Current()).Id, file, cancellationToken));

    [HttpGet("complaints/{id:int}/photos/{photoId:int}")]
    public async Task<IActionResult> Photo(int id, int photoId, CancellationToken cancellationToken)
    {
        var (content, type, name) = await maintenance.ReadPhoto(id, photoId, (await portal.Current()).Id, cancellationToken);
        return FileRules.Private(Response, content, type, name);
    }

    [HttpGet("complaints/{id:int}/attachment")]
    public async Task<IActionResult> Embedded(int id)
    {
        var (content, type, name) = await maintenance.ReadEmbedded(id, (await portal.Current()).Id);
        return FileRules.Private(Response, content, type, name);
    }
}
