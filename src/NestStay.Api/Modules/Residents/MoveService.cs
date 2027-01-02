using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Modules.Operations;
using NestStay.Api.Modules.Properties;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Residents;

// Moves between beds, notices to leave, and the vacancies they lead to.
public sealed class MoveService(NestStayDbContext db, ITenantContext tenant, AuditScope audit, Billing.InvoiceService invoices)
{
    void Log(OperationalRecord record, string from, string note, string kind = "Stage") =>
        db.RecordEvents.Add(new RecordEvent { TenantId = record.TenantId, RecordId = record.Id, Kind = kind, FromStatus = from, ToStatus = record.Status, Note = note, UserId = tenant.UserId == 0 ? null : tenant.UserId });

    async Task<OperationalRecord> Find(string module, int id) => await db.Records.SingleOrDefaultAsync(r => r.Id == id && r.Module == module) ?? throw ApiException.NotFound(module == "transfers" ? "Transfer not found." : "Notice not found.");
    async Task<Resident> Active(int? id) => await db.Residents.SingleOrDefaultAsync(r => r.Id == id && r.Status == "Active") ?? throw ApiException.Conflict("Resident is no longer active.");

    public async Task<object> Events(string module, int id)
    {
        await Find(module, id);
        return await (from e in db.RecordEvents.AsNoTracking()
                      join u in db.Users on new { e.TenantId, Id = e.UserId } equals new { u.TenantId, Id = (int?)u.Id } into people
                      from u in people.DefaultIfEmpty()
                      where e.RecordId == id
                      orderby e.Id
                      select new { e.Id, e.Kind, e.FromStatus, e.ToStatus, e.Note, e.CreatedAt, author = u == null ? "Automatic" : u.Name }).ToListAsync();
    }

    // ---- Transfers ----

    // What a move would change, before anyone agrees to it. Nothing here alters an invoice or the deposit.
    // The move itself adjusts the current invoice only where the property counts room changes by the day.
    public async Task<TransferPreview> Preview(int residentId, int roomId, int bed, DateOnly? effectiveOn, decimal? rent)
    {
        var resident = await db.Residents.AsNoTracking().Include(r => r.Room).SingleOrDefaultAsync(r => r.Id == residentId && r.Status == "Active") ?? throw ApiException.NotFound("Resident not found.");
        var room = await db.Rooms.AsNoTracking().Include(r => r.Property).SingleOrDefaultAsync(r => r.Id == roomId && !r.IsArchived && bed >= 1 && bed <= r.Capacity) ?? throw ApiException.Invalid("Choose a valid room and bed.");
        var on = effectiveOn ?? Clock.Today;
        var next = rent ?? await db.RentFor(room, bed);
        var expected = room.Deposit > 0 ? room.Deposit : room.Property!.DepositMonths * next;
        return new TransferPreview(resident.Name, resident.Room!.Number, resident.Bed ?? 0, room.Number, bed, on, resident.Rent, next, next - resident.Rent,
            RentBilling(next, on) - RentBilling(resident.Rent, on), resident.Deposit, expected, expected == 0 ? 0 : expected - resident.Deposit, !await db.Unavailable(roomId, bed));
    }
    static decimal RentBilling(decimal rent, DateOnly from) => Billing.RentBilling.Prorated(rent, from);

    static void Check(DateOnly on, decimal? rent)
    {
        if (on < Clock.Today || on > Clock.Today.AddDays(180)) throw ApiException.Invalid("Choose a date from today to 180 days ahead.");
        if (rent is { } r && !Money.Valid(r)) throw ApiException.Invalid("Enter a valid rent.");
    }

    public async Task<object> Plan(TransferPlan input)
    {
        Check(input.EffectiveOn, input.Rent);
        var resident = await Active(input.ResidentId);
        if (await db.Records.AnyAsync(r => r.Module == "transfers" && r.ResidentId == resident.Id && (r.Status == "Requested" || r.Status == "Scheduled"))) throw ApiException.Conflict("This resident already has a transfer waiting. Decide or cancel that one first.");
        var property = await db.Rooms.Where(r => r.Id == input.RoomId).Select(r => (int?)r.PropertyId).SingleOrDefaultAsync();
        var record = new OperationalRecord
        {
            Module = "transfers", Status = "Requested", ResidentId = resident.Id, PropertyId = property, RecordDate = input.EffectiveOn,
            DataJson = JsonSerializer.Serialize(new Dictionary<string, string> { ["roomId"] = input.RoomId.ToString(), ["bed"] = input.Bed.ToString(), ["reason"] = input.Reason.Trim() })
        };
        db.Records.Add(record);
        await db.SaveChangesAsync();
        Log(record, "", "Started by staff");
        await Approve(record, input.EffectiveOn, input.Rent);
        audit.EntityId = record.Id;
        return new { record.Id, record.Status };
    }

    public async Task<object> ApproveTransfer(int id, TransferDecision input)
    {
        var on = input.EffectiveOn ?? Clock.Today;
        Check(on, input.Rent);
        var record = await Find("transfers", id);
        if (record.Status != "Requested") throw ApiException.Conflict("This transfer has already been decided.");
        await Approve(record, on, input.Rent);
        return new { record.Id, record.Status };
    }

    // The general records endpoint approves a move for today and leaves the record as "Approved", as it always has.
    public async Task ApproveNow(OperationalRecord record)
    {
        await Approve(record, Clock.Today, null, "Approved");
    }

    async Task Approve(OperationalRecord record, DateOnly on, decimal? rent, string done = "Completed")
    {
        var data = RecordService.Read(record.DataJson);
        if (!int.TryParse(data.GetValueOrDefault("roomId"), out var roomId) || !int.TryParse(data.GetValueOrDefault("bed"), out var bed) || bed < 1) throw ApiException.Invalid("Invalid transfer destination.");
        var resident = await Active(record.ResidentId);
        var room = await db.Rooms.Include(r => r.Property).SingleOrDefaultAsync(r => r.Id == roomId && !r.IsArchived && bed <= r.Capacity);
        if (room == null || await db.Unavailable(roomId, bed)) throw ApiException.Conflict("Requested bed is no longer available.");
        var next = rent ?? await db.RentFor(room, bed);
        var expected = room.Deposit > 0 ? room.Deposit : room.Property!.DepositMonths * next;
        var detail = await db.Transfers.SingleOrDefaultAsync(t => t.RecordId == record.Id);
        if (detail == null) db.Transfers.Add(detail = new TransferDetail { TenantId = record.TenantId, RecordId = record.Id, ResidentId = resident.Id });
        (detail.FromRoomId, detail.FromBed, detail.ToRoomId, detail.ToBed, detail.EffectiveOn, detail.OldRent, detail.NewRent, detail.DepositDifference) =
            (resident.RoomId!.Value, resident.Bed!.Value, roomId, bed, on, resident.Rent, next, expected == 0 ? 0 : expected - resident.Deposit);
        var from = record.Status;
        if (on > Clock.Today)
        {
            await db.Hold(new BedHold { TenantId = record.TenantId, RoomId = roomId, Bed = bed, Status = "Reserved", Note = $"Move: {resident.Name}"[..Math.Min(200, resident.Name.Length + 6)], RecordId = record.Id });
            (record.Status, record.RecordDate) = ("Scheduled", on);
            Log(record, from, $"Moves on {on:dd MMM yyyy}");
            await db.SaveChangesAsync();
            return;
        }
        await Carry(record, detail, resident, done);
    }

    async Task Carry(OperationalRecord record, TransferDetail detail, Resident resident, string done)
    {
        var from = record.Status;
        await db.Release(await db.BedHolds.SingleOrDefaultAsync(h => h.RecordId == record.Id));
        if (await db.Unavailable(detail.ToRoomId, detail.ToBed)) throw ApiException.Conflict("Requested bed is no longer available.");
        // A planned move takes the room and rent the resident has on the day, which may have changed since it was approved.
        (detail.FromRoomId, detail.FromBed, detail.OldRent) = (resident.RoomId!.Value, resident.Bed!.Value, resident.Rent);
        await db.Move(resident, detail.ToRoomId, detail.ToBed, detail.NewRent);
        await db.SaveChangesAsync();
        await invoices.Moved(resident.Id, detail.OldRent, detail.NewRent, Clock.Today);
        (record.Status, detail.CompletedAt) = (done, DateTimeOffset.UtcNow);
        Log(record, from, $"Rent {detail.OldRent:0.##} to {detail.NewRent:0.##}");
        audit.Details = $"Room {detail.FromRoomId} bed {detail.FromBed} to room {detail.ToRoomId} bed {detail.ToBed}";
        await db.SaveChangesAsync();
    }

    public async Task CompleteNow(int id)
    {
        var record = await Find("transfers", id);
        if (record.Status != "Scheduled") throw ApiException.Conflict("Only a scheduled transfer can be completed.");
        await Carry(record, await db.Transfers.SingleAsync(t => t.RecordId == id), await Active(record.ResidentId), "Completed");
    }

    public async Task EndTransfer(int id, string status, string? reason)
    {
        var record = await Find("transfers", id);
        if (status == "Rejected" ? record.Status != "Requested" : record.Status is not ("Requested" or "Scheduled")) throw ApiException.Conflict("This transfer can no longer be changed.");
        if (status == "Rejected" && string.IsNullOrWhiteSpace(reason)) throw ApiException.Invalid("Tell the resident why.");
        var from = record.Status;
        await db.Release(await db.BedHolds.SingleOrDefaultAsync(h => h.RecordId == id));
        record.Status = status;
        Log(record, from, reason?.Trim() ?? "");
        audit.Details = status;
        await db.SaveChangesAsync();
    }

    // Moves planned for today or earlier. Run by the scheduler, inside its own transaction.
    public async Task<int> CompleteDue(CancellationToken cancellationToken)
    {
        var today = Clock.Today;
        var due = await (from t in db.Transfers join r in db.Records on t.RecordId equals r.Id where r.Status == "Scheduled" && t.EffectiveOn <= today select new { t, r }).ToListAsync(cancellationToken);
        foreach (var move in due) await Carry(move.r, move.t, await Active(move.t.ResidentId), "Completed");
        return due.Count;
    }

    public async Task<object> Transfers(ListQuery query, CancellationToken cancellationToken)
    {
        var rows = from r in db.Records.AsNoTracking()
                   join p in db.Residents on r.ResidentId equals p.Id
                   join t in db.Transfers on r.Id equals t.RecordId into details
                   from t in details.DefaultIfEmpty()
                   where r.Module == "transfers" && r.Status != "Archived"
                   select new { r.Id, r.Status, r.ResidentId, Resident = p.Name, Room = p.Room!.Number, p.Bed, p.Rent, r.DataJson, r.CreatedAt, r.PropertyId, EffectiveOn = (DateOnly?)t.EffectiveOn, OldRent = (decimal?)t.OldRent, NewRent = (decimal?)t.NewRent, DepositDifference = (decimal?)t.DepositDifference, FromRoomId = (int?)t.FromRoomId, FromBed = (int?)t.FromBed, t.CompletedAt };
        if (query.PropertyId is { } property) rows = rows.Where(r => r.PropertyId == property);
        if (query.ResidentId is { } resident) rows = rows.Where(r => r.ResidentId == resident);
        if (query.Status is { Length: > 0 } status) rows = rows.Where(r => r.Status == status);
        if (query.Term is { } term) rows = rows.Where(r => r.Resident.ToLower().Contains(term));
        query.Page ??= 1;
        var page = await rows.OrderByDescending(r => r.Id).ToPage(query, cancellationToken);
        static int To(string json, string key) => int.TryParse(RecordService.Read(json).GetValueOrDefault(key), out var n) ? n : 0;
        var ids = page.Items.SelectMany(r => new[] { r.FromRoomId ?? 0, To(r.DataJson, "roomId") }).Distinct().ToList();
        var names = await db.Rooms.AsNoTracking().Where(r => ids.Contains(r.Id)).Select(r => new { r.Id, Name = r.Property!.Name + " · " + r.Number }).ToDictionaryAsync(r => r.Id, r => r.Name, cancellationToken);
        return new Paged<object>(page.Page, page.PageSize, page.Total, page.Items.Select(r => (object)new
        {
            r.Id, r.Status, r.ResidentId, r.Resident, from = r.FromRoomId is { } f ? names.GetValueOrDefault(f) : r.Room, fromBed = r.FromBed ?? r.Bed, to = names.GetValueOrDefault(To(r.DataJson, "roomId"), "Unknown room"), toRoomId = To(r.DataJson, "roomId"), toBed = To(r.DataJson, "bed"),
            reason = RecordService.Read(r.DataJson).GetValueOrDefault("reason", ""), r.EffectiveOn, r.OldRent, r.NewRent, r.DepositDifference, r.CompletedAt, r.CreatedAt
        }).ToList());
    }

    // ---- Notices ----

    public async Task<object> GiveNotice(NoticeInput input)
    {
        var resident = await Active(input.ResidentId);
        if (input.Date < Clock.Today || input.Date > Clock.Today.AddDays(365)) throw ApiException.Invalid("Choose a checkout date within the next year.");
        if (await db.Records.AnyAsync(r => r.Module == "vacating" && r.ResidentId == resident.Id && (r.Status == "Requested" || r.Status == "Approved"))) throw ApiException.Conflict("This resident has already given notice.");
        var property = await db.Rooms.Where(r => r.Id == resident.RoomId).Select(r => r.PropertyId).SingleAsync();
        var record = new OperationalRecord
        {
            Module = "vacating", Status = "Requested", ResidentId = resident.Id, PropertyId = property, RecordDate = input.Date,
            DataJson = JsonSerializer.Serialize(new Dictionary<string, string> { ["date"] = input.Date.ToString("yyyy-MM-dd"), ["details"] = input.Reason.Trim() })
        };
        db.Records.Add(record);
        await db.SaveChangesAsync();
        Log(record, "", "Recorded by staff");
        await db.SaveChangesAsync();
        audit.EntityId = record.Id;
        return new { record.Id, record.Status };
    }

    // Keeps the resident's expected departure in step with the decision, whichever endpoint made it.
    public async Task NoticeDecided(OperationalRecord record, string from, string note)
    {
        if (await db.Residents.SingleOrDefaultAsync(r => r.Id == record.ResidentId && r.Status == "Active") is { } resident)
        {
            if (record.Status == "Approved") resident.ExpectedVacating = record.RecordDate;
            else if (from == "Approved") resident.ExpectedVacating = null;
        }
        Log(record, from, note);
        await db.SaveChangesAsync();
    }

    public async Task<object> DecideNotice(int id, string action, NoticeDecision input)
    {
        var record = await Find("vacating", id);
        var (from, note) = (record.Status, input.Note?.Trim() ?? "");
        var allowed = action switch { "approve" or "reject" => from == "Requested", "extend" => from == "Approved", "cancel" => from is "Requested" or "Approved", _ => throw ApiException.NotFound() };
        if (!allowed) throw ApiException.Conflict($"A notice that is {from.ToLowerInvariant()} cannot be changed this way.");
        if (action == "reject" && note == "") throw ApiException.Invalid("Tell the resident why.");
        if (action == "extend" && input.Date == null) throw ApiException.Invalid("Choose the new checkout date.");
        if (action is "approve" or "extend" && input.Date is { } date)
        {
            if (date < Clock.Today || date > Clock.Today.AddDays(365)) throw ApiException.Invalid("Choose a checkout date within the next year.");
            if (date != record.RecordDate) note = $"Checkout {record.RecordDate:dd MMM yyyy} changed to {date:dd MMM yyyy}. {note}".Trim();
            var data = RecordService.Read(record.DataJson);
            data["date"] = date.ToString("yyyy-MM-dd");
            (record.DataJson, record.RecordDate) = (JsonSerializer.Serialize(data), date);
        }
        record.Status = action switch { "reject" => "Rejected", "cancel" => "Cancelled", _ => "Approved" };
        audit.Details = record.Status;
        await NoticeDecided(record, from, note);
        return await Notice(id);
    }

    public async Task<object> Notice(int id)
    {
        var record = await Find("vacating", id);
        var stay = await db.Residents.AsNoTracking().Where(r => r.Id == record.ResidentId).Select(r => new { r.Id, r.Name, Room = r.Room!.Number, r.Bed, r.Room.Property!.NoticeDays }).SingleOrDefaultAsync();
        var given = DateOnly.FromDateTime(record.CreatedAt.ToOffset(TimeSpan.FromMinutes(330)).DateTime);
        var earliest = given.AddDays(stay?.NoticeDays ?? 0);
        return new { record.Id, record.Status, residentId = stay?.Id, resident = stay?.Name, room = stay?.Room, bed = stay?.Bed, givenOn = given, checkout = record.RecordDate, noticeDays = stay?.NoticeDays, earliest, shortNotice = record.RecordDate < earliest, reason = RecordService.Read(record.DataJson).GetValueOrDefault("details", ""), events = await Events("vacating", id) };
    }

    // A resident can take back a notice nobody has acted on yet.
    public async Task WithdrawOwnNotice(int residentId)
    {
        var record = await db.Records.SingleOrDefaultAsync(r => r.Module == "vacating" && r.ResidentId == residentId && r.Status == "Requested") ?? throw ApiException.Conflict("There is no notice waiting for review. Contact your property to change an approved one.");
        record.Status = "Cancelled";
        await NoticeDecided(record, "Requested", "Withdrawn by the resident");
    }

    // ---- Vacancies ----

    // Beds that will be free, and when. A confirmed date comes from an approved notice; an expected one is only the
    // resident's plan. An occupied bed is listed here, never as available.
    public async Task<List<Vacancy>> Vacancies(int? propertyId, int days, CancellationToken cancellationToken)
    {
        var until = Clock.Today.AddDays(Math.Clamp(days, 1, 180));
        var rows = await db.Residents.AsNoTracking().Where(r => r.Status == "Active" && r.RoomId != null && (propertyId == null || r.Room!.PropertyId == propertyId)).Select(r => new
        {
            r.Id, r.Name, RoomId = r.RoomId!.Value, Bed = r.Bed ?? 0, r.Room!.Number, r.Room.Capacity, r.Room.IsAc, r.Room.Rent, r.Room.PropertyId, Property = r.Room.Property!.Name, r.ExpectedVacating,
            Confirmed = db.Records.Where(v => v.Module == "vacating" && v.Status == "Approved" && v.ResidentId == r.Id).Max(v => (DateOnly?)v.RecordDate)
        }).Where(r => r.Confirmed != null && r.Confirmed <= until || r.Confirmed == null && r.ExpectedVacating != null && r.ExpectedVacating <= until).ToListAsync(cancellationToken);
        return rows.Select(r => new Vacancy(r.Id, r.Name, r.RoomId, r.Number, r.Bed, r.PropertyId, r.Property, r.Capacity, r.IsAc, r.Rent, r.Confirmed ?? r.ExpectedVacating!.Value, r.Confirmed != null)).OrderBy(v => v.Date).ThenBy(v => v.Property).ThenBy(v => v.Room).ToList();
    }

    public async Task<object> Forecast(int? propertyId, int days, CancellationToken cancellationToken)
    {
        var today = Clock.Today;
        var all = await Vacancies(propertyId, Math.Max(days, 60), cancellationToken);
        var upcoming = all.Where(v => v.Date >= today).ToList();
        var rooms = db.Rooms.Where(r => !r.IsArchived && !r.Property!.IsArchived && (propertyId == null || r.PropertyId == propertyId));
        var beds = await rooms.SumAsync(r => (int?)r.Capacity, cancellationToken) ?? 0;
        var occupied = await db.Residents.CountAsync(x => x.Status == "Active" && rooms.Any(r => r.Id == x.RoomId), cancellationToken);
        var held = await db.BedHolds.CountAsync(h => rooms.Any(r => r.Id == h.RoomId), cancellationToken);
        return new
        {
            today, freeNow = Math.Max(0, beds - occupied - held), beds, occupied,
            windows = new[] { 7, 15, 30, 60 }.Select(n => { var within = upcoming.Where(v => v.Date <= today.AddDays(n)).ToList(); return new { days = n, confirmed = within.Count(v => v.Confirmed), expected = within.Count(v => !v.Confirmed) }; }),
            // The date has passed but the person has not been checked out, so the bed is still theirs.
            overdue = all.Where(v => v.Date < today), items = upcoming.Where(v => v.Date <= today.AddDays(days)),
            waiting = await db.Records.CountAsync(r => r.Module == "bookings" && r.Status == "Waitlisted" && (propertyId == null || r.PropertyId == propertyId), cancellationToken)
        };
    }
}

public sealed record TransferPreview(string Resident, string FromRoom, int FromBed, string ToRoom, int ToBed, DateOnly EffectiveOn, decimal CurrentRent, decimal NewRent, decimal MonthlyDifference, decimal ThisMonthDifference, decimal DepositHeld, decimal DepositExpected, decimal DepositDifference, bool Available);
public sealed record Vacancy(int ResidentId, string Resident, int RoomId, string Room, int Bed, int PropertyId, string Property, int Sharing, bool IsAc, decimal Rent, DateOnly Date, bool Confirmed);
public sealed record TransferPlan(int ResidentId, int RoomId, int Bed, DateOnly EffectiveOn, decimal? Rent, [Required, MaxLength(500)] string Reason);
public sealed record TransferDecision(DateOnly? EffectiveOn, decimal? Rent);
public sealed record EndReason([MaxLength(500)] string? Reason);
public sealed record NoticeInput(int ResidentId, DateOnly Date, [Required, MaxLength(500)] string Reason);
public sealed record NoticeDecision(DateOnly? Date, [MaxLength(400)] string? Note);
