using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NestStay.Api.Common;
using NestStay.Api.Modules.Billing;
using NestStay.Api.Modules.Operations;

namespace NestStay.Api.Modules.Bookings;

[ApiController, Route("api/bookings"), Authorize(Roles = Access.FrontDesk)]
public sealed class BookingsController(BookingService bookings) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] BookingQuery query, CancellationToken cancellationToken)
    {
        if (!string.Equals(query.Format, "csv", StringComparison.OrdinalIgnoreCase)) return Ok(await bookings.List(query, cancellationToken));
        return Csv.File("bookings", ["Id", "Name", "Phone", "Email", "Property", "Sharing", "Joining", "Budget", "Source", "Assigned to", "Follow up", "Stage", "Created"], (await bookings.Export(query, cancellationToken)).Select(l =>
        {
            var data = RecordService.Read(l.DataJson);
            string? Field(string key) => data.GetValueOrDefault(key);
            return new object?[] { l.Id, Field("name"), Field("phone"), Field("email"), l.Property, Field("sharing"), Field("date"), l.Budget, l.Source, l.Assignee, l.FollowUpOn, l.Status, l.CreatedAt };
        }));
    }

    [HttpGet("board")] public async Task<IActionResult> Board([FromQuery] BookingQuery query, CancellationToken cancellationToken) => Ok(await bookings.Board(query, cancellationToken));
    [HttpGet("report")] public async Task<IActionResult> Report(int? propertyId, DateOnly? from, DateOnly? to, CancellationToken cancellationToken) => Ok(await bookings.Report(propertyId, from, to, cancellationToken));
    [HttpGet("waitlist")] public async Task<IActionResult> Waitlist(int? propertyId, CancellationToken cancellationToken) => Ok(await bookings.Waiting(propertyId, cancellationToken));
    [HttpGet("free-beds")] public async Task<IActionResult> FreeBeds(int? propertyId, int? sharing, CancellationToken cancellationToken) => Ok(await bookings.FreeBeds(propertyId, sharing, cancellationToken));
    [HttpGet("assignees")] public async Task<IActionResult> Assignees(int? propertyId) => Ok(await bookings.Assignees(propertyId));
    [HttpGet("{id:int}")] public async Task<IActionResult> Get(int id, CancellationToken cancellationToken) => Ok(await bookings.Get(id, cancellationToken));

    [HttpPost, Transactional("Create", "bookings")]
    public async Task<IActionResult> Create(BookingInput input, CancellationToken cancellationToken) => StatusCode(StatusCodes.Status201Created, await bookings.Save(null, input, cancellationToken));

    [HttpPut("{id:int}"), Transactional("Edit", "bookings")]
    public async Task<IActionResult> Update(int id, BookingInput input, CancellationToken cancellationToken) => Ok(await bookings.Save(id, input, cancellationToken));

    [HttpPost("{id:int}/stage"), Transactional("Stage", "bookings")]
    public async Task<IActionResult> Stage(int id, StageChange input, CancellationToken cancellationToken) { await bookings.SetStage(id, input); return Ok(await bookings.Get(id, cancellationToken)); }

    [HttpPost("{id:int}/notes"), Transactional("Note", "bookings")]
    public async Task<IActionResult> Note(int id, BookingNote input, CancellationToken cancellationToken) { await bookings.AddNote(id, input); return Ok(await bookings.Get(id, cancellationToken)); }

    [HttpPost("{id:int}/reserve"), Transactional("Reserve bed", "bookings")]
    public async Task<IActionResult> Reserve(int id, ReserveRequest input, CancellationToken cancellationToken) { await bookings.Reserve(id, input); return Ok(await bookings.Get(id, cancellationToken)); }

    [HttpPost("{id:int}/advances"), Transactional("Advance", "bookings")]
    public async Task<IActionResult> Advance(int id, AdvanceRequest input) => Ok(await bookings.AddAdvance(id, input, IdempotencyKey.From(Request)));

    [HttpPost("{id:int}/advances/{advanceId:int}/refund"), Transactional("Refund advance", "bookings")]
    public async Task<IActionResult> Refund(int id, int advanceId) { await bookings.RefundAdvance(id, advanceId); return NoContent(); }

    [Authorize(Roles = Access.Management), HttpPost("{id:int}/check-in"), Transactional("Check in", "bookings")]
    public async Task<IActionResult> CheckIn(int id, CheckInRequest input, CancellationToken cancellationToken) => StatusCode(StatusCodes.Status201Created, await bookings.CheckIn(id, input, cancellationToken));
}
