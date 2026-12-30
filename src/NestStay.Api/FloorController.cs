using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api;

[ApiController, Route("api"), Authorize(Roles = "Owner,Manager,SuperAdmin")]
public sealed class FloorController(NestStayDbContext db) : ControllerBase
{
    [HttpPut("rooms/{id:int}/beds/{bed:int}")]
    public async Task<IActionResult> SetBed(int id, int bed, BedChange change)
    {
        if (change.Status is not ("Available" or "Reserved" or "Maintenance" or "Inactive")
            || change.Note.Length > 200 || change.Status == "Reserved" && string.IsNullOrWhiteSpace(change.Note))
            return BadRequest("Choose a bed status and provide a name for a reservation.");
        if (!await db.Rooms.AnyAsync(r => r.Id == id && !r.IsArchived && bed >= 1 && bed <= r.Capacity))
            return NotFound("Room or bed not found.");
        if (await db.Residents.AnyAsync(r => r.RoomId == id && r.Bed == bed && r.Status == "Active"))
            return Conflict("An occupied bed must be vacated first.");

        var hold = await db.BedHolds.SingleOrDefaultAsync(h => h.RoomId == id && h.Bed == bed);
        if ((hold?.Status ?? "Available") != change.PreviousStatus || (hold?.Note ?? "") != change.PreviousNote)
            return Conflict("This bed changed. Refresh the floor plan and try again.");
        if ((change.Status is "Maintenance" or "Inactive" || hold?.Status is "Maintenance" or "Inactive")
            && !User.IsInRole("Owner") && !User.IsInRole("SuperAdmin"))
            return Forbid();
        if (change.Status == "Available")
        {
            if (hold == null) return Conflict("Bed already available.");
            db.BedHolds.Remove(hold);
        }
        else
        {
            if (hold != null) return Conflict("Release the existing hold first.");
            db.BedHolds.Add(new BedHold { RoomId = id, Bed = bed, Status = change.Status, Note = change.Note.Trim() });
        }
        db.BedEvents.Add(new BedEvent
        {
            RoomId = id, Bed = bed, Action = hold == null ? change.Status : $"Released · {hold.Status}",
            Note = hold?.Note ?? change.Note.Trim()
        });
        await db.SaveChangesAsync();
        return NoContent();
    }

    [HttpGet("rooms/{id:int}/history")]
    public async Task<IActionResult> History(int id)
    {
        if (!await db.Rooms.AnyAsync(r => r.Id == id)) return NotFound();
        return Ok(await db.BedEvents.Where(e => e.RoomId == id).OrderByDescending(e => e.Id)
            .Select(e => new { e.Bed, e.Action, e.ResidentName, e.Note, e.CreatedAt }).ToListAsync());
    }

    [HttpGet("residents/{id:int}/stay")]
    public async Task<IActionResult> Stay(int id)
    {
        var resident = await db.Residents.Where(r => r.Id == id && r.Status == "Active")
            .Select(r => new { r.Id, r.Name, r.Phone, r.Email, r.JoinedOn, r.Rent, r.Deposit,
                r.Organization, r.EmergencyContact, r.PhotoUrl, r.ExpectedVacating })
            .SingleOrDefaultAsync();
        if (resident == null) return NotFound("This resident is no longer active.");
        var notice = await db.Records.Where(x => x.ResidentId == id && x.Module == "vacating"
                && (x.Status == "Approved" || x.Status == "Requested"))
            .OrderByDescending(x => x.Id).Select(x => (DateOnly?)x.RecordDate).FirstOrDefaultAsync();
        var invoices = await db.Invoices.Where(i => i.ResidentId == id).OrderByDescending(i => i.Month)
            .Select(i => new { i.Id, i.Month, i.Amount, balance = i.Amount - i.Payments.Sum(p => p.Amount),
                payments = i.Payments.OrderByDescending(p => p.PaidOn)
                    .Select(p => new { p.PaidOn, p.Amount, p.Method, p.Reference }) }).ToListAsync();
        return Ok(new { resident.Id, resident.Name, resident.Phone, resident.Email, resident.JoinedOn,
            resident.Rent, resident.Deposit, resident.Organization, resident.EmergencyContact,
            resident.PhotoUrl, expectedVacating = resident.ExpectedVacating ?? notice, invoices });
    }

    [HttpPatch("residents/{id:int}/stay")]
    public async Task<IActionResult> ChangeStay(int id, StayChange input)
    {
        var resident = await db.Residents.SingleOrDefaultAsync(r => r.Id == id && r.Status == "Active");
        if (resident == null) return NotFound();
        if (input.ExpectedVacating is DateOnly date && resident.ExpectedVacating != date)
        {
            if (date < DateOnly.FromDateTime(DateTime.UtcNow.AddMinutes(330)) || date < resident.ExpectedVacating)
                return BadRequest("Choose a later departure date.");
            resident.ExpectedVacating = date;
        }
        if (input.PhotoUrl != null && !BedInventory.ValidPhoto(input.PhotoUrl))
            return BadRequest("Use an HTTPS photo URL.");
        resident.PhotoUrl = input.PhotoUrl;
        await db.SaveChangesAsync();
        return NoContent();
    }
}

public sealed record BedChange(string Status, string Note, string PreviousStatus, string PreviousNote);
public sealed record StayChange(DateOnly? ExpectedVacating, string? PhotoUrl);
