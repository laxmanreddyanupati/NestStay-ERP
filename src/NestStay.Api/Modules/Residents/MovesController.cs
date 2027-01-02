using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NestStay.Api.Common;

namespace NestStay.Api.Modules.Residents;

[ApiController, Route("api"), Authorize(Roles = Access.Management)]
public sealed class MovesController(MoveService moves) : ControllerBase
{
    [HttpGet("transfers")] public async Task<IActionResult> Transfers([FromQuery] ListQuery query, CancellationToken cancellationToken) => Ok(await moves.Transfers(query, cancellationToken));
    [HttpGet("transfers/preview")] public async Task<IActionResult> Preview(int residentId, int roomId, int bed, DateOnly? effectiveOn, decimal? rent) => Ok(await moves.Preview(residentId, roomId, bed, effectiveOn, rent));
    [HttpGet("transfers/{id:int}/events")] public async Task<IActionResult> TransferEvents(int id) => Ok(await moves.Events("transfers", id));
    [HttpPost("transfers"), Transactional("Plan", "transfers")] public async Task<IActionResult> Plan(TransferPlan input) => StatusCode(StatusCodes.Status201Created, await moves.Plan(input));
    [HttpPost("transfers/{id:int}/approve"), Transactional("Approve", "transfers")] public async Task<IActionResult> Approve(int id, TransferDecision input) => Ok(await moves.ApproveTransfer(id, input));
    [HttpPost("transfers/{id:int}/reject"), Transactional("Reject", "transfers")] public async Task<IActionResult> Reject(int id, EndReason input) { await moves.EndTransfer(id, "Rejected", input.Reason); return NoContent(); }
    [HttpPost("transfers/{id:int}/cancel"), Transactional("Cancel", "transfers")] public async Task<IActionResult> Cancel(int id, EndReason input) { await moves.EndTransfer(id, "Cancelled", input.Reason); return NoContent(); }
    [HttpPost("transfers/{id:int}/complete"), Transactional("Complete", "transfers")] public async Task<IActionResult> Complete(int id) { await moves.CompleteNow(id); return NoContent(); }

    [HttpGet("move-outs/{id:int}")] public async Task<IActionResult> Notice(int id) => Ok(await moves.Notice(id));
    [HttpPost("move-outs"), Transactional("Give notice", "vacating")] public async Task<IActionResult> GiveNotice(NoticeInput input) => StatusCode(StatusCodes.Status201Created, await moves.GiveNotice(input));
    [HttpPost("move-outs/{id:int}/{decision}"), Transactional("Decide notice", "vacating")] public async Task<IActionResult> Decide(int id, string decision, NoticeDecision input) => Ok(await moves.DecideNotice(id, decision, input));

    [HttpGet("vacancies")] public async Task<IActionResult> Vacancies(int? propertyId, CancellationToken cancellationToken, int days = 60) => Ok(await moves.Forecast(propertyId, Math.Clamp(days, 1, 180), cancellationToken));
}
