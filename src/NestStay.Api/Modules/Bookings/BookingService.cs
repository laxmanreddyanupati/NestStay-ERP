using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Modules.Operations;
using NestStay.Api.Modules.Properties;
using NestStay.Api.Modules.Residents;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Bookings;

// The stages a lead moves through. "Closed" is the earlier name for a lead that went nowhere; old records still use it.
public static class BookingStages
{
    public const string Module = "bookings";
    public static readonly string[] Pipeline = ["New", "Contacted", "Visit scheduled", "Visited", "Reserved", "Confirmed", "Checked in"];
    public static readonly string[] Open = ["New", "Contacted", "Visit scheduled", "Visited", "Reserved", "Confirmed", "Waitlisted"];
    public static readonly string[] Ended = ["Cancelled", "Lost", "Closed"];

    public static string[] Next(string stage) => stage switch
    {
        "Checked in" or "Archived" => [],
        "Cancelled" or "Lost" or "Closed" => ["Contacted"],
        "Waitlisted" => ["Contacted", "Visit scheduled", "Reserved", "Confirmed", "Checked in", "Cancelled", "Lost"],
        "Confirmed" => ["Checked in", "Cancelled", "Waitlisted"],
        _ => [.. Pipeline.Skip(Array.IndexOf(Pipeline, stage) + 1), "Cancelled", "Lost", "Waitlisted"]
    };

    // Steps that need nothing more than the new status, for the general records endpoint.
    public static string[] Simple(string stage) => Next(stage).Where(s => s is "Contacted" or "Visited" or "Confirmed" or "Waitlisted").Concat(Open.Contains(stage) ? ["Closed"] : []).ToArray();
}

public sealed class BookingService(NestStayDbContext db, ITenantContext tenant, ResidentService residents, AuditScope audit)
{
    public static readonly string[] Sources = ["Walk-in", "Phone", "WhatsApp", "Website", "Referral", "Listing site", "Social media", "Other"];
    static readonly string[] Contacts = ["Call", "WhatsApp", "Email", "Meeting", "Note"];
    const int LaneSize = 20, MaxHoldDays = 60;

    void RequireAccess() { if (!StaffPermissions.CanManageModule(tenant.Role, BookingStages.Module)) throw ApiException.Forbidden(); }

    public static string PhoneKey(string? phone)
    {
        var digits = new string((phone ?? "").Where(char.IsAsciiDigit).ToArray());
        return digits.Length > 10 ? digits[^10..] : digits;
    }

    IQueryable<OperationalRecord> Records => db.Records.Where(r => r.Module == BookingStages.Module);
    async Task<OperationalRecord> Find(int id) => await Records.SingleOrDefaultAsync(r => r.Id == id) ?? throw ApiException.NotFound("Booking not found.");

    public void Log(OperationalRecord record, string kind, string note, string from = "", string to = "") =>
        db.RecordEvents.Add(new RecordEvent { TenantId = record.TenantId, RecordId = record.Id, Kind = kind, Note = note.Length > 500 ? note[..500] : note, FromStatus = from, ToStatus = to, UserId = tenant.UserId == 0 ? null : tenant.UserId });

    // Enquiries recorded before this existed get their typed half the first time they are worked on.
    async Task<BookingDetail> Detail(OperationalRecord record)
    {
        var detail = await db.Bookings.SingleOrDefaultAsync(b => b.RecordId == record.Id);
        if (detail != null) return detail;
        var data = RecordService.Read(record.DataJson);
        db.Bookings.Add(detail = new BookingDetail { TenantId = record.TenantId, RecordId = record.Id, PhoneKey = PhoneKey(data.GetValueOrDefault("phone")), EmailKey = (data.GetValueOrDefault("email") ?? "").Trim().ToLowerInvariant() });
        return detail;
    }

    // ---- Called by RecordService, so changes made through the general endpoint follow the same rules ----

    public async Task Saved(OperationalRecord record, bool created)
    {
        var detail = await Detail(record);
        var data = RecordService.Read(record.DataJson);
        (detail.PhoneKey, detail.EmailKey) = (PhoneKey(data.GetValueOrDefault("phone")), (data.GetValueOrDefault("email") ?? "").Trim().ToLowerInvariant());
        if (created) Log(record, "Stage", "Enquiry recorded", "", record.Status);
        await db.SaveChangesAsync();
    }

    public async Task Moved(OperationalRecord record, string from, string note)
    {
        await Detail(record);
        Log(record, "Stage", note, from, record.Status);
        var hold = await HoldOf(record.Id);
        if (record.Status == "Confirmed" && hold != null) hold.ExpiresAt = null;
        else if (record.Status is "Waitlisted" or "Archived" || BookingStages.Ended.Contains(record.Status)) await db.Release(hold);
        await db.SaveChangesAsync();
    }

    Task<BedHold?> HoldOf(int recordId) => db.BedHolds.SingleOrDefaultAsync(h => h.RecordId == recordId);

    // ---- Leads ----

    IQueryable<Lead> Query(BookingQuery query)
    {
        var today = Clock.Today;
        var records = Records.AsNoTracking();
        if (query.PropertyId is { } property) records = records.Where(r => r.PropertyId == property);
        if (query.From is { } from) records = records.Where(r => r.RecordDate >= from);
        if (query.To is { } to) records = records.Where(r => r.RecordDate <= to);
        if (query.Term is { } term) records = records.Where(r => r.SearchText.Contains(term));
        var leads = from r in records
                    join b in db.Bookings on r.Id equals b.RecordId into details
                    from b in details.DefaultIfEmpty()
                    select new Lead
                    {
                        Id = r.Id, Status = r.Status, RecordDate = r.RecordDate, CreatedAt = r.CreatedAt, DataJson = r.DataJson, PropertyId = r.PropertyId, Property = db.Properties.Where(p => p.Id == r.PropertyId).Select(p => p.Name).FirstOrDefault(),
                        Cooling = b.Cooling ?? "", Budget = b.Budget, Source = b.Source ?? "", AssigneeUserId = b.AssigneeUserId, Assignee = db.Users.Where(u => u.Id == b.AssigneeUserId).Select(u => u.Name).FirstOrDefault(),
                        FollowUpOn = b.FollowUpOn, VisitAt = b.VisitAt, CloseReason = b.CloseReason ?? "", ResidentId = b.ResidentId, PhoneKey = b.PhoneKey ?? "", EmailKey = b.EmailKey ?? "",
                        Advance = db.BookingAdvances.Where(a => a.RecordId == r.Id && a.Status == "Held").Sum(a => (decimal?)a.Amount) ?? 0m
                    };
        if (query.Source is { Length: > 0 } source) leads = leads.Where(l => l.Source == source);
        if (query.AssigneeId is { } assignee) leads = leads.Where(l => l.AssigneeUserId == (assignee == 0 ? null : assignee));
        return leads.Where(query.Status switch
        {
            null or "" => l => l.Status != "Archived",
            "Open" => l => BookingStages.Open.Contains(l.Status),
            "Follow-up due" => l => BookingStages.Open.Contains(l.Status) && l.FollowUpOn != null && l.FollowUpOn <= today,
            "Arriving" => l => l.Status == "Confirmed" && l.RecordDate >= today,
            var status => l => l.Status == status
        });
    }

    public async Task<Paged<object>> List(BookingQuery query, CancellationToken cancellationToken)
    {
        RequireAccess();
        var leads = Query(query);
        leads = query.Sort switch
        {
            "date" => leads.By(l => l.RecordDate, query.Descending).ThenByDescending(l => l.Id),
            "budget" => leads.By(l => l.Budget, query.Descending).ThenByDescending(l => l.Id),
            "followUpOn" => leads.By(l => l.FollowUpOn, query.Descending).ThenByDescending(l => l.Id),
            "source" => leads.By(l => l.Source, query.Descending).ThenByDescending(l => l.Id),
            "property" => leads.By(l => l.Property, query.Descending).ThenByDescending(l => l.Id),
            "status" => leads.By(l => l.Status, query.Descending).ThenByDescending(l => l.Id),
            _ => leads.OrderByDescending(l => l.Id)
        };
        query.Page ??= 1;
        var page = await leads.ToPage(query, cancellationToken);
        return new Paged<object>(page.Page, page.PageSize, page.Total, await View(page.Items, cancellationToken));
    }

    public async Task<IReadOnlyList<Lead>> Export(BookingQuery query, CancellationToken cancellationToken)
    {
        RequireAccess();
        return await Query(query).OrderByDescending(l => l.Id).Take(Paging.ExportLimit).ToListAsync(cancellationToken);
    }

    // Each stage's count and its newest leads, in two queries however many leads there are.
    public async Task<object> Board(BookingQuery query, CancellationToken cancellationToken)
    {
        RequireAccess();
        query.Status = null;
        var counts = await Query(query).GroupBy(l => l.Status).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken);
        var newest = await Query(query).Select(l => l.Status).Distinct().SelectMany(status => Query(query).Where(l => l.Status == status).OrderByDescending(l => l.Id).Take(LaneSize)).ToListAsync(cancellationToken);
        var views = (await View(newest, cancellationToken)).Zip(newest).ToLookup(x => x.Second.Status, x => x.First);
        return BookingStages.Pipeline.Concat(["Waitlisted", "Cancelled", "Lost"]).Select(stage => new { stage, count = counts.GetValueOrDefault(stage), items = views[stage] });
    }

    async Task<List<object>> View(IReadOnlyList<Lead> leads, CancellationToken cancellationToken)
    {
        var ids = leads.Select(l => (int?)l.Id).ToList();
        var holds = (await (from h in db.BedHolds.AsNoTracking() join r in db.Rooms on h.RoomId equals r.Id where ids.Contains(h.RecordId) select new { h.RecordId, h.RoomId, h.Bed, h.ExpiresAt, r.Number }).ToListAsync(cancellationToken)).ToDictionary(h => h.RecordId!.Value);
        // Other open leads from the same person, so staff can see it before calling twice.
        var phones = leads.Select(l => l.PhoneKey).Where(p => p.Length == 10).Distinct().ToList();
        var repeated = (await (from b in db.Bookings.AsNoTracking() join r in db.Records on b.RecordId equals r.Id where phones.Contains(b.PhoneKey) && BookingStages.Open.Contains(r.Status) select new { b.PhoneKey, r.Id }).ToListAsync(cancellationToken)).ToLookup(x => x.PhoneKey, x => x.Id);
        return leads.Select(l =>
        {
            var data = RecordService.Read(l.DataJson);
            var hold = holds.GetValueOrDefault(l.Id);
            return (object)new
            {
                l.Id, name = data.GetValueOrDefault("name", ""), phone = data.GetValueOrDefault("phone", ""), email = data.GetValueOrDefault("email"), preference = data.GetValueOrDefault("property", ""), sharing = data.GetValueOrDefault("sharing", ""), message = data.GetValueOrDefault("message"),
                date = data.GetValueOrDefault("date"), l.PropertyId, l.Property, l.Cooling, l.Budget, l.Source, l.AssigneeUserId, l.Assignee, l.FollowUpOn, l.VisitAt, l.CloseReason, l.ResidentId, l.Advance, l.Status, l.CreatedAt, next = BookingStages.Next(l.Status),
                hold = hold == null ? null : new { hold.RoomId, room = hold.Number, hold.Bed, hold.ExpiresAt }, duplicates = BookingStages.Open.Contains(l.Status) ? repeated[l.PhoneKey].Where(id => id != l.Id).ToArray() : []
            };
        }).ToList();
    }

    public async Task<object> Get(int id, CancellationToken cancellationToken)
    {
        RequireAccess();
        await Find(id);
        var lead = await Query(new BookingQuery { Status = null }).Concat(Query(new BookingQuery { Status = "Archived" })).Where(l => l.Id == id).SingleAsync(cancellationToken);
        return new
        {
            lead = (await View([lead], cancellationToken))[0], events = await Events(id),
            advances = await db.BookingAdvances.AsNoTracking().Where(a => a.RecordId == id).OrderBy(a => a.Id).Select(a => new { a.Id, a.Amount, a.Method, a.PaidOn, a.Reference, a.Status }).ToListAsync(cancellationToken)
        };
    }

    async Task<object> Events(int id) => await (from e in db.RecordEvents.AsNoTracking()
                                               join u in db.Users on new { e.TenantId, Id = e.UserId } equals new { u.TenantId, Id = (int?)u.Id } into people
                                               from u in people.DefaultIfEmpty()
                                               where e.RecordId == id
                                               orderby e.Id descending
                                               select new { e.Id, e.Kind, e.FromStatus, e.ToStatus, e.Note, e.CreatedAt, author = u == null ? "Automatic" : u.Name }).ToListAsync();

    async Task<int[]> Duplicates(string phone, string email, int? except) => await (from b in db.Bookings
        join r in db.Records on b.RecordId equals r.Id
        where BookingStages.Open.Contains(r.Status) && r.Id != except && (phone.Length == 10 && b.PhoneKey == phone || email != "" && b.EmailKey == email)
        select r.Id).Take(5).ToArrayAsync();

    public async Task<object> Save(int? id, BookingInput input, CancellationToken cancellationToken)
    {
        RequireAccess();
        var phone = PhoneKey(input.Phone);
        var email = input.Email?.Trim().ToLowerInvariant() ?? "";
        if (phone.Length < 7) throw ApiException.Invalid("Enter a phone number.");
        if (input.Budget is { } budget && !Money.Valid(budget) || input.Cooling is not (null or "" or "AC" or "Non-AC") || !string.IsNullOrEmpty(input.Source) && !Sources.Contains(input.Source)) throw ApiException.Invalid("Check the budget, cooling and source.");
        if (input.PropertyId is { } property)
        {
            if (!await db.Properties.AnyAsync(p => p.Id == property && !p.IsArchived, cancellationToken)) throw ApiException.Invalid("Choose an assigned active property.");
            await db.RequireModule(tenant, property, BookingStages.Module);
        }
        else if (!StaffPermissions.IsOwner(tenant.Role)) throw ApiException.Invalid("Choose a property.");
        if (input.AssigneeUserId is { } assignee && !await Assignable(input.PropertyId).AnyAsync(u => u.Id == assignee, cancellationToken)) throw ApiException.Invalid("Choose a staff member who handles bookings at this property.");
        var others = input.AllowDuplicate ? [] : await Duplicates(phone, email, id);
        if (id == null && others.Length > 0) throw ApiException.Conflict($"This person already has an open enquiry ({string.Join(", ", others.Select(Reference))}). Update that one, or save this as a separate enquiry.");

        OperationalRecord record;
        if (id is { } existing)
        {
            record = await Find(existing);
            if (!BookingStages.Open.Contains(record.Status)) throw ApiException.Conflict("Reopen this enquiry before changing it.");
            if (input.PropertyId != record.PropertyId && await HoldOf(existing) != null) throw ApiException.Conflict("Release the held bed before changing the property.");
        }
        else db.Records.Add(record = new OperationalRecord { Module = BookingStages.Module, Status = "New" });
        var data = RecordService.Read(record.DataJson);
        void Put(string key, string? value) { if (string.IsNullOrWhiteSpace(value)) data.Remove(key); else data[key] = value.Trim(); }
        Put("name", input.Name); Put("phone", input.Phone); Put("email", input.Email); Put("property", input.Property); Put("sharing", input.Sharing); Put("date", input.Date?.ToString("yyyy-MM-dd"));
        (record.PropertyId, record.DataJson, record.RecordDate) = (input.PropertyId, JsonSerializer.Serialize(data), input.Date ?? Clock.Today);
        await db.SaveChangesAsync(cancellationToken);
        var detail = await Detail(record);
        (detail.PhoneKey, detail.EmailKey, detail.Cooling, detail.Budget, detail.Source, detail.AssigneeUserId, detail.FollowUpOn) = (phone, email, input.Cooling ?? "", input.Budget, input.Source ?? "", input.AssigneeUserId, input.FollowUpOn);
        if (id == null) Log(record, "Stage", "Enquiry recorded", "", "New");
        if (!string.IsNullOrWhiteSpace(input.Notes)) Log(record, "Note", input.Notes.Trim());
        await db.SaveChangesAsync(cancellationToken);
        audit.EntityId = record.Id;
        return await Get(record.Id, cancellationToken);
    }

    public static string Reference(int id) => $"ENQ-{id:D6}";

    IQueryable<AppUser> Assignable(int? propertyId) => db.Users.Where(u => u.TenantId == tenant.TenantId && (u.LockoutEnd == null || u.LockoutEnd <= DateTimeOffset.UtcNow)
        && (u.Role == "Owner" || (u.Role == "Manager" || u.Role == "Receptionist") && (propertyId == null || db.PropertyMemberships.Any(m => m.UserId == u.Id && m.PropertyId == propertyId))));

    public async Task<object> Assignees(int? propertyId)
    {
        RequireAccess();
        return await Assignable(propertyId).OrderBy(u => u.Name).Select(u => new { u.Id, u.Name, u.Role }).ToListAsync();
    }

    public async Task AddNote(int id, BookingNote input)
    {
        RequireAccess();
        var record = await Find(id);
        if (!Contacts.Contains(input.Kind) || string.IsNullOrWhiteSpace(input.Note)) throw ApiException.Invalid("Choose how you were in touch and write what was said.");
        var detail = await Detail(record);
        if (input.FollowUpOn is { } next) detail.FollowUpOn = next;
        else if (input.Kind != "Note") detail.FollowUpOn = null;
        Log(record, input.Kind, input.Note.Trim());
        await db.SaveChangesAsync();
    }

    // ---- Stages ----

    public async Task SetStage(int id, StageChange input)
    {
        RequireAccess();
        var record = await Find(id);
        // A visit can be moved to another time without changing stage.
        var reschedule = input.Status == "Visit scheduled" && record.Status == "Visit scheduled";
        if (!reschedule && !BookingStages.Next(record.Status).Contains(input.Status)) throw ApiException.Invalid($"An enquiry that is {record.Status.ToLowerInvariant()} cannot become {input.Status?.ToLowerInvariant()}.");
        if (input.Status is "Reserved") throw ApiException.Invalid("Choose a bed to reserve.");
        if (input.Status is "Checked in") throw ApiException.Invalid("Use check-in to admit this person.");
        var detail = await Detail(record);
        var note = input.Note?.Trim() ?? "";
        if (input.Status == "Visit scheduled")
        {
            if (input.VisitAt is not { } at || at < DateTimeOffset.UtcNow.AddMinutes(-5) || at > DateTimeOffset.UtcNow.AddDays(180)) throw ApiException.Invalid("Choose a future date and time for the visit.");
            detail.VisitAt = at.ToUniversalTime();
            var local = at.ToOffset(TimeSpan.FromMinutes(330));
            detail.FollowUpOn = DateOnly.FromDateTime(local.DateTime);
            note = $"Visit on {local:dd MMM yyyy, h:mm tt}. {note}".Trim();
        }
        if (input.Status is "Cancelled" or "Lost")
        {
            if (string.IsNullOrWhiteSpace(input.Reason)) throw ApiException.Invalid("Give the reason.");
            detail.CloseReason = input.Reason.Trim();
            detail.FollowUpOn = null;
            note = $"{detail.CloseReason}. {note}".Trim();
        }
        if (input.Status == "Waitlisted") detail.MatchedOn = null;
        var from = record.Status;
        record.Status = input.Status!;
        audit.Details = $"{from} to {record.Status}";
        await Moved(record, from, note);
    }

    // Holds a bed for this person. It lapses by itself unless the booking is confirmed first.
    public async Task Reserve(int id, ReserveRequest input)
    {
        RequireAccess();
        var record = await Find(id);
        var confirmed = record.Status == "Confirmed";
        if (!confirmed && record.Status != "Reserved" && !BookingStages.Next(record.Status).Contains("Reserved")) throw ApiException.Conflict("Reopen this enquiry before reserving a bed.");
        var until = DateTimeOffset.UtcNow.AddHours(input.Hours);
        if (input.Hours is < 1 or > MaxHoldDays * 24) throw ApiException.Invalid($"Hold a bed for 1 hour to {MaxHoldDays} days.");
        var property = await db.Rooms.Where(r => r.Id == input.RoomId && !r.IsArchived).Select(r => (int?)r.PropertyId).SingleOrDefaultAsync() ?? throw ApiException.Invalid("Choose a valid room and bed.");
        await db.RequireModule(tenant, property, BookingStages.Module);
        await db.Release(await HoldOf(id));
        var name = RecordService.Read(record.DataJson).GetValueOrDefault("name", "Booking");
        await db.Hold(new BedHold { TenantId = tenant.TenantId, RoomId = input.RoomId, Bed = input.Bed, Status = "Reserved", Note = name.Length > 200 ? name[..200] : name, RecordId = id, ExpiresAt = confirmed ? null : until });
        var from = record.Status;
        (record.PropertyId, record.Status) = (property, confirmed ? "Confirmed" : "Reserved");
        await Detail(record);
        var room = await db.Rooms.Where(r => r.Id == input.RoomId).Select(r => r.Number).SingleAsync();
        Log(record, "Stage", $"Room {room}, bed {input.Bed}" + (confirmed ? "" : $" held until {until.ToOffset(TimeSpan.FromMinutes(330)):dd MMM, h:mm tt}"), from, record.Status);
        audit.Details = $"Room {input.RoomId} bed {input.Bed}";
        await db.SaveChangesAsync();
    }

    // Beds the front desk can offer. It names rooms and prices only, never who lives there.
    public async Task<object> FreeBeds(int? propertyId, int? sharing, CancellationToken cancellationToken)
    {
        RequireAccess();
        var rooms = await db.Rooms.AsNoTracking().Where(r => !r.IsArchived && !r.Property!.IsArchived && (propertyId == null || r.PropertyId == propertyId) && (sharing == null || r.Capacity == sharing)
                && r.Capacity > r.Residents.Count(x => x.Status == "Active") + db.BedHolds.Count(h => h.RoomId == r.Id))
            .OrderBy(r => r.Property!.Name).ThenBy(r => r.Number).Take(200).Select(r => new
            {
                r.Id, Property = r.Property!.Name, r.PropertyId, r.Number, r.Capacity, r.Rent, r.Deposit, r.IsAc, Taken = r.Residents.Where(x => x.Status == "Active").Select(x => x.Bed ?? 0).ToList(),
                Held = db.BedHolds.Where(h => h.RoomId == r.Id).Select(h => h.Bed).ToList(), Own = db.BedProfiles.Where(b => b.RoomId == r.Id).Select(b => new { b.Bed, b.Label, b.Rent }).ToList()
            }).ToListAsync(cancellationToken);
        return rooms.Select(r => new
        {
            r.Id, r.Property, r.PropertyId, r.Number, r.Capacity, r.Rent, r.Deposit, r.IsAc,
            beds = Enumerable.Range(1, r.Capacity).Except(r.Taken).Except(r.Held).Select(bed => { var own = r.Own.FirstOrDefault(o => o.Bed == bed); return new { bed, label = BedInventory.Label(r.Number, bed, own?.Label), rent = own?.Rent ?? r.Rent }; })
        });
    }

    // ---- Advances ----

    public async Task<object> AddAdvance(int id, AdvanceRequest input, string? key)
    {
        RequireAccess();
        var record = await Find(id);
        if (key != null && await db.BookingAdvances.AsNoTracking().SingleOrDefaultAsync(a => a.IdempotencyKey == key) is { } prior)
            return prior.RecordId == id && prior.Amount == input.Amount ? new { prior.Id, prior.Amount, prior.Status } : throw ApiException.Conflict("This Idempotency-Key was used for a different advance.");
        if (!BookingStages.Open.Contains(record.Status)) throw ApiException.Conflict("An advance can only be taken for an open booking.");
        if (!Money.Valid(input.Amount) || input.Amount <= 0) throw ApiException.Invalid("Enter an amount with up to two decimal places.");
        if (input.Method is not ("UPI" or "Cash" or "Bank transfer" or "Card") || input.PaidOn == default || input.PaidOn > Clock.Today) throw ApiException.Invalid("Check the payment method and date.");
        var advance = new BookingAdvance { RecordId = id, Amount = input.Amount, Method = input.Method, PaidOn = input.PaidOn, Reference = input.Reference?.Trim() ?? "", IdempotencyKey = key };
        db.BookingAdvances.Add(advance);
        await Detail(record);
        Log(record, "Advance", $"INR {input.Amount:0.00} by {input.Method}");
        await db.SaveChangesAsync();
        return new { advance.Id, advance.Amount, advance.Status };
    }

    public async Task RefundAdvance(int id, int advanceId)
    {
        RequireAccess();
        var record = await Find(id);
        var advance = await db.BookingAdvances.SingleOrDefaultAsync(a => a.Id == advanceId && a.RecordId == id) ?? throw ApiException.NotFound("Advance not found.");
        if (advance.Status != "Held") throw ApiException.Conflict($"This advance was already {advance.Status.ToLowerInvariant()}.");
        (advance.Status, advance.RefundedOn) = ("Refunded", Clock.Today);
        Log(record, "Advance", $"INR {advance.Amount:0.00} refunded");
        await db.SaveChangesAsync();
    }

    // ---- Check-in ----

    public async Task<AdmissionResult> CheckIn(int id, CheckInRequest input, CancellationToken cancellationToken)
    {
        var record = await Find(id);
        if (!BookingStages.Next(record.Status).Contains("Checked in")) throw ApiException.Conflict(record.Status == "Checked in" ? "This person has already checked in." : "Reopen this enquiry before check-in.");
        var hold = await HoldOf(id);
        int room = input.RoomId ?? hold?.RoomId ?? 0, bed = input.Bed ?? hold?.Bed ?? 0;
        if (room == 0 || bed == 0) throw ApiException.Invalid("Choose a room and bed.");
        var advances = await db.BookingAdvances.Where(a => a.RecordId == id && a.Status == "Held").ToListAsync(cancellationToken);
        var held = advances.Sum(a => a.Amount);
        if (input.Deposit < held) throw ApiException.Invalid($"The deposit must include the advance of INR {held:0.00} already paid.");
        // The bed is free for exactly this admission: both happen in one transaction under the workspace lock.
        await db.Release(hold);
        var data = RecordService.Read(record.DataJson);
        var result = await residents.Admit(new AdmissionRequest(data.GetValueOrDefault("name", ""), data.GetValueOrDefault("phone", ""), data.GetValueOrDefault("email"), room, bed, input.JoinedOn, input.Rent, input.Deposit, null, null, input.PortalEnabled, PortalMethod: input.PortalMethod, DepositMethod: input.DepositMethod), cancellationToken);
        foreach (var advance in advances) advance.Status = "Applied";
        var detail = await Detail(record);
        (detail.ResidentId, detail.ConvertedAt, detail.FollowUpOn) = (result.Id, DateTimeOffset.UtcNow, null);
        Log(record, "Stage", "Moved in", record.Status, "Checked in");
        record.Status = "Checked in";
        await db.SaveChangesAsync(cancellationToken);
        return result;
    }

    // ---- Reports ----

    public async Task<object> Report(int? propertyId, DateOnly? from, DateOnly? to, CancellationToken cancellationToken)
    {
        RequireAccess();
        DateOnly end = to ?? Clock.Today, start = from ?? end.AddDays(-89);
        if (start > end || end.DayNumber - start.DayNumber > 366) throw ApiException.Invalid("Choose a date range of up to one year.");
        DateTimeOffset lower = Clock.StartOf(start), upper = Clock.StartOf(end.AddDays(1));
        var records = Records.AsNoTracking().Where(r => r.CreatedAt >= lower && r.CreatedAt < upper && (propertyId == null || r.PropertyId == propertyId));
        var rows = await (from r in records join b in db.Bookings on r.Id equals b.RecordId into details from b in details.DefaultIfEmpty() select new { r.Status, Source = b.Source ?? "", Reason = b.CloseReason ?? "", r.CreatedAt, b.ConvertedAt }).ToListAsync(cancellationToken);
        var reached = await db.RecordEvents.Where(e => e.Kind == "Stage" && records.Any(r => r.Id == e.RecordId)).GroupBy(e => e.ToStatus).Select(g => new { g.Key, Count = g.Select(e => e.RecordId).Distinct().Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken);
        var converted = rows.Where(r => r.Status == "Checked in").ToList();
        static decimal Share(int part, int whole) => whole == 0 ? 0 : Math.Round(part * 100m / whole, 1);
        return new
        {
            from = start, to = end, leads = rows.Count, open = rows.Count(r => BookingStages.Open.Contains(r.Status)), checkedIn = converted.Count, lost = rows.Count(r => BookingStages.Ended.Contains(r.Status)), conversion = Share(converted.Count, rows.Count),
            averageDays = converted.Any(r => r.ConvertedAt != null) ? Math.Round(converted.Where(r => r.ConvertedAt != null).Average(r => (r.ConvertedAt!.Value - r.CreatedAt).TotalDays), 1) : (double?)null,
            funnel = BookingStages.Pipeline.Select(stage => new { stage, count = stage == "New" ? rows.Count : reached.GetValueOrDefault(stage) }),
            sources = rows.GroupBy(r => r.Source == "" ? "Not recorded" : r.Source).Select(g => new { name = g.Key, leads = g.Count(), checkedIn = g.Count(r => r.Status == "Checked in"), conversion = Share(g.Count(r => r.Status == "Checked in"), g.Count()) }).OrderByDescending(x => x.leads),
            reasons = rows.Where(r => r.Reason != "" && BookingStages.Ended.Contains(r.Status)).GroupBy(r => r.Reason).Select(g => new { name = g.Key, count = g.Count() }).OrderByDescending(x => x.count).Take(8)
        };
    }

    // ---- Waiting list ----

    public async Task<List<WaitingLead>> Waiting(int? propertyId, CancellationToken cancellationToken)
    {
        var waiting = await Query(new BookingQuery { Status = "Waitlisted", PropertyId = propertyId }).OrderBy(l => l.Id).Take(500).ToListAsync(cancellationToken);
        if (waiting.Count == 0) return [];
        var rooms = await db.Rooms.AsNoTracking().Where(r => !r.IsArchived && !r.Property!.IsArchived).Select(r => new
        {
            r.Id, r.PropertyId, Property = r.Property!.Name, r.Number, r.Capacity, r.Rent, r.IsAc, Free = r.Capacity - r.Residents.Count(x => x.Status == "Active") - db.BedHolds.Count(h => h.RoomId == r.Id)
        }).Where(r => r.Free > 0).ToListAsync(cancellationToken);
        return waiting.Select(l =>
        {
            var data = RecordService.Read(l.DataJson);
            var beds = Beds(data.GetValueOrDefault("sharing"));
            var matches = rooms.Where(r => (l.PropertyId == null || r.PropertyId == l.PropertyId) && (beds == null || r.Capacity == beds) && (l.Cooling == "" || r.IsAc == (l.Cooling == "AC")) && (l.Budget == null || r.Rent <= l.Budget))
                .OrderBy(r => r.Rent).Take(5).Select(r => new WaitingMatch(r.Id, r.Property, r.Number, r.Free, r.Rent)).ToList();
            return new WaitingLead(l.Id, data.GetValueOrDefault("name", ""), data.GetValueOrDefault("phone", ""), data.GetValueOrDefault("email"), l.Property, data.GetValueOrDefault("sharing", ""), l.Cooling, l.Budget, l.RecordDate, l.CreatedAt, matches);
        }).ToList();
    }

    public static int? Beds(string? sharing) => sharing switch { "Single" => 1, "Double" => 2, "Triple" => 3, "Four-sharing" => 4, _ => null };
}

public static class ModuleAccess
{
    // Staff can be limited to some modules at each property. Reading is limited by the query filter; this guards writing.
    public static async Task RequireModule(this NestStayDbContext db, ITenantContext tenant, int propertyId, string module)
    {
        if (StaffPermissions.IsOwner(tenant.Role)) return;
        var modules = await db.PropertyMemberships.Where(m => m.UserId == tenant.UserId && m.PropertyId == propertyId).Select(m => m.Modules).SingleOrDefaultAsync() ?? throw ApiException.Forbidden();
        if (modules != "" && !modules.Split(',').Contains(module)) throw ApiException.Forbidden("You do not have access to this at the chosen property.");
    }
}

public sealed class BookingQuery : ListQuery { public string? Source { get; set; } public int? AssigneeId { get; set; } }
public sealed class Lead
{
    public int Id { get; init; }
    public string Status { get; init; } = "";
    public DateOnly RecordDate { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public string DataJson { get; init; } = "{}";
    public int? PropertyId { get; init; }
    public string? Property { get; init; }
    public string Cooling { get; init; } = "";
    public decimal? Budget { get; init; }
    public string Source { get; init; } = "";
    public int? AssigneeUserId { get; init; }
    public string? Assignee { get; init; }
    public DateOnly? FollowUpOn { get; init; }
    public DateTimeOffset? VisitAt { get; init; }
    public string CloseReason { get; init; } = "";
    public int? ResidentId { get; init; }
    public string PhoneKey { get; init; } = "";
    public string EmailKey { get; init; } = "";
    public decimal Advance { get; init; }
}
public sealed record WaitingMatch(int RoomId, string Property, string Room, int Free, decimal Rent);
public sealed record WaitingLead(int Id, string Name, string Phone, string? Email, string? Property, string Sharing, string Cooling, decimal? Budget, DateOnly Date, DateTimeOffset Since, List<WaitingMatch> Matches);
public sealed record BookingInput([Required, MaxLength(150)] string Name, [Required, MaxLength(30)] string Phone, [EmailAddress, MaxLength(256)] string? Email, int? PropertyId, [MaxLength(150)] string? Property, [MaxLength(40)] string? Sharing,
    DateOnly? Date, string? Cooling, decimal? Budget, string? Source, int? AssigneeUserId, DateOnly? FollowUpOn, [MaxLength(500)] string? Notes, bool AllowDuplicate = false);
public sealed record BookingNote([Required] string Kind, [Required, MaxLength(500)] string Note, DateOnly? FollowUpOn);
public sealed record StageChange([Required] string Status, [MaxLength(300)] string? Note, [MaxLength(200)] string? Reason, DateTimeOffset? VisitAt);
public sealed record ReserveRequest(int RoomId, int Bed, int Hours = 48);
public sealed record AdvanceRequest(decimal Amount, [Required] string Method, DateOnly PaidOn, [MaxLength(200)] string? Reference);
public sealed record CheckInRequest(int? RoomId, int? Bed, DateOnly JoinedOn, decimal? Rent, decimal Deposit, bool PortalEnabled = false, string? PortalMethod = null, [MaxLength(20)] string? DepositMethod = null);
