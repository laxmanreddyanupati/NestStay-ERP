using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Modules.Saas;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Properties;

public sealed class RoomService(NestStayDbContext db, ITenantContext tenant, AuditScope audit, EntitlementService entitlements)
{
    public IQueryable<RoomRow> List(RoomQuery query)
    {
        var source = db.Rooms.AsNoTracking();
        if (query.Status == "Archived") source = source.Where(r => r.IsArchived);
        else if (query.Page != null || query.Status == "Active") source = source.Where(r => !r.IsArchived);
        if (query.PropertyId is { } property) source = source.Where(r => r.PropertyId == property);
        if (query.Floor is { } level) source = source.Where(r => r.Floor == level);
        if (query.Term is { } term) source = source.Where(r => r.Number.ToLower().Contains(term) || r.Name.ToLower().Contains(term) || r.Property!.Name.ToLower().Contains(term));
        var rows = source.Select(r => new RoomRow
        {
            Id = r.Id, PropertyId = r.PropertyId, Property = r.Property!.Name, Number = r.Number, Floor = r.Floor, Capacity = r.Capacity, Rent = r.Rent, IsAc = r.IsAc,
            Name = r.Name, Deposit = r.Deposit, Condition = r.Condition, Amenities = r.Amenities, IsArchived = r.IsArchived, Status = r.IsArchived ? "Archived" : "Active", Occupied = r.Residents.Count(x => x.Status == "Active"),
            Available = r.Capacity - r.Residents.Count(x => x.Status == "Active") - db.BedHolds.Count(h => h.RoomId == r.Id)
        });
        if (query.Available == true) rows = rows.Where(r => r.Available > 0 && !r.IsArchived);
        return query.Sort switch
        {
            "number" => rows.By(r => r.Number, query.Descending),
            "floor" => rows.By(r => r.Floor, query.Descending).ThenBy(r => r.Number),
            "capacity" => rows.By(r => r.Capacity, query.Descending).ThenBy(r => r.Number),
            "occupied" => rows.By(r => r.Occupied, query.Descending).ThenBy(r => r.Number),
            "available" => rows.By(r => r.Available, query.Descending).ThenBy(r => r.Number),
            "rent" => rows.By(r => r.Rent, query.Descending).ThenBy(r => r.Number),
            _ => rows.By(r => r.Property, query.Descending).ThenBy(r => r.Number)
        };
    }

    // Free beds for a room picker. Occupied and held beds are never offered.
    public async Task<int[]> FreeBeds(int roomId)
    {
        var room = await db.Rooms.AsNoTracking().Where(r => r.Id == roomId && !r.IsArchived).Select(r => new { r.Capacity }).SingleOrDefaultAsync() ?? throw ApiException.NotFound("Room not found.");
        var taken = await db.Residents.Where(r => r.RoomId == roomId && r.Status == "Active").Select(r => r.Bed ?? 0)
            .Concat(db.BedHolds.Where(h => h.RoomId == roomId).Select(h => h.Bed)).ToListAsync();
        return Enumerable.Range(1, room.Capacity).Except(taken).ToArray();
    }

    public async Task<Room> Create(RoomRequest input)
    {
        if (!input.IsValid) throw ApiException.Invalid("Check the room number, floor, layout, capacity, photos and rent.");
        if (!await db.Properties.AnyAsync(x => !x.IsArchived && x.Id == input.PropertyId)) throw ApiException.NotFound("Property not found");
        if (await db.Floors.AnyAsync(f => f.PropertyId == input.PropertyId && f.Level == input.Floor && f.IsArchived)) throw ApiException.Conflict("That floor is archived. Restore it first.");
        var number = input.Number.Trim();
        if (await db.Rooms.AnyAsync(x => x.PropertyId == input.PropertyId && x.Number.ToLower() == number.ToLower())) throw ApiException.Conflict("Room already exists");
        var room = new Room { PropertyId = input.PropertyId };
        input.Apply(room);
        await entitlements.Within(Limit.Beds, () => { db.Rooms.Add(room); return db.SaveChangesAsync(); });
        audit.EntityId = room.Id;
        return room;
    }

    public async Task<Room> Update(int id, RoomRequest input)
    {
        var room = await db.Rooms.SingleOrDefaultAsync(x => x.Id == id && !x.IsArchived) ?? throw ApiException.NotFound("Room not found.");
        if (input.PropertyId != room.PropertyId || !input.IsValid) throw ApiException.Invalid("Check property, capacity, layout, photos and rent.");
        if (await db.Residents.AnyAsync(a => a.RoomId == id && a.Status == "Active" && a.Bed > input.Capacity) || await db.BedHolds.AnyAsync(h => h.RoomId == id && h.Bed > input.Capacity))
            throw ApiException.Conflict("Transfer residents or release held beds before reducing capacity.");
        await entitlements.Within(Limit.Beds, () => { input.Apply(room); return db.SaveChangesAsync(); });
        return room;
    }

    public async Task Archive(int id)
    {
        var room = await db.Rooms.SingleOrDefaultAsync(x => x.Id == id) ?? throw ApiException.NotFound("Room not found.");
        if (await db.Residents.AnyAsync(r => r.RoomId == id && r.Status == "Active")) throw ApiException.Conflict("Room occupied");
        if (await db.BedHolds.AnyAsync(h => h.RoomId == id)) throw ApiException.Conflict("Release held beds first.");
        room.IsArchived = true;
        await db.SaveChangesAsync();
    }

    public async Task SetBed(int id, int bed, BedChange change)
    {
        if (change is not { Status: "Available" or "Reserved" or "Maintenance" or "Inactive", Note.Length: <= 200 } || change.Status == "Reserved" && string.IsNullOrWhiteSpace(change.Note))
            throw ApiException.Invalid("Choose a bed status and provide a name for a reservation.");
        if (!await db.Rooms.AnyAsync(r => r.Id == id && !r.IsArchived && bed >= 1 && bed <= r.Capacity)) throw ApiException.NotFound("Room or bed not found.");
        if (await db.Residents.AnyAsync(r => r.RoomId == id && r.Bed == bed && r.Status == "Active")) throw ApiException.Conflict("An occupied bed must be vacated first.");
        if (change.Until is { } until && (change.Status != "Reserved" || until <= DateTimeOffset.UtcNow || until > DateTimeOffset.UtcNow.AddDays(90))) throw ApiException.Invalid("A reservation can end at any time in the next 90 days.");
        await db.ReleaseExpired(tenant.TenantId);
        var hold = await db.BedHolds.SingleOrDefaultAsync(h => h.RoomId == id && h.Bed == bed);
        if ((hold?.Status ?? "Available") != change.PreviousStatus || (hold?.Note ?? "") != change.PreviousNote)
            throw ApiException.Conflict("This bed changed. Refresh the floor plan and try again.");
        if ((change.Status is "Maintenance" or "Inactive" || hold?.Status is "Maintenance" or "Inactive") && !StaffPermissions.IsOwner(tenant.Role))
            throw ApiException.Forbidden("Only the owner can block a bed or return it to use.");
        if (change.Status == "Available")
        {
            if (hold == null) throw ApiException.Conflict("Bed already available.");
            if (hold.RecordId != null || hold.OnboardingId != null) throw ApiException.Conflict("This bed is held for a booking, move or registration. Change that instead.");
            db.BedHolds.Remove(hold);
        }
        else
        {
            if (hold != null) throw ApiException.Conflict("Release the existing hold first.");
            db.BedHolds.Add(new BedHold { RoomId = id, Bed = bed, Status = change.Status, Note = change.Note.Trim(), ExpiresAt = change.Until?.ToUniversalTime() });
        }
        db.BedEvents.Add(new BedEvent { RoomId = id, Bed = bed, Action = hold == null ? change.Status : $"Released · {hold.Status}", Note = hold?.Note ?? change.Note.Trim() });
        audit.Details = $"Bed {bed}: {change.PreviousStatus} to {change.Status}";
        await db.SaveChangesAsync();
    }

    // Gives one bed its own name or price. Blank values return it to the room's.
    public async Task SetProfile(int id, int bed, BedProfileInput input)
    {
        var room = await db.Rooms.SingleOrDefaultAsync(r => r.Id == id && !r.IsArchived && bed >= 1 && bed <= r.Capacity) ?? throw ApiException.NotFound("Room or bed not found.");
        var label = input.Label?.Trim() ?? "";
        if (label.Length > 40 || input.Rent is { } rent && !Money.Valid(rent)) throw ApiException.Invalid("Use up to 40 characters for the label and a valid rent.");
        var profiles = await db.BedProfiles.Where(b => b.RoomId == id).ToListAsync();
        var wanted = BedInventory.Label(room.Number, bed, label);
        if (Enumerable.Range(1, room.Capacity).Any(n => n != bed && string.Equals(BedInventory.Label(room.Number, n, profiles.FirstOrDefault(p => p.Bed == n)?.Label), wanted, StringComparison.OrdinalIgnoreCase)))
            throw ApiException.Conflict("Another bed in this room already has that label.");
        var profile = profiles.FirstOrDefault(p => p.Bed == bed);
        if (profile == null) db.BedProfiles.Add(profile = new BedProfile { RoomId = id, Bed = bed });
        (profile.Label, profile.Rent) = (label, input.Rent);
        audit.Details = $"Bed {bed}: {wanted}";
        await db.SaveChangesAsync();
    }

    public async Task<object> History(int id)
    {
        if (!await db.Rooms.AnyAsync(r => r.Id == id)) throw ApiException.NotFound("Room not found.");
        return await db.BedEvents.AsNoTracking().Where(e => e.RoomId == id).OrderByDescending(e => e.Id).Take(200)
            .Select(e => new { e.Bed, e.Action, e.ResidentName, e.Note, e.CreatedAt }).ToListAsync();
    }
}

public sealed class RoomQuery : ListQuery { public bool? Available { get; set; } public int? Floor { get; set; } }

public sealed class RoomRow
{
    public int Id { get; init; }
    public int PropertyId { get; init; }
    public string Property { get; init; } = "";
    public string Number { get; init; } = "";
    public string Name { get; init; } = "";
    public decimal Deposit { get; init; }
    public string Condition { get; init; } = "";
    public string Amenities { get; init; } = "";
    public int Floor { get; init; }
    public int Capacity { get; init; }
    public int Occupied { get; init; }
    public int Available { get; init; }
    public decimal Rent { get; init; }
    public bool IsAc { get; init; }
    public bool IsArchived { get; init; }
    public string Status { get; init; } = "";
}

public sealed record RoomRequest(int PropertyId, string Number, int Floor, int Capacity, decimal Rent, bool IsAc, string? Side = null, int? Position = null,
    string? Layout = null, string? Amenities = null, string[]? Photos = null, string? Name = null, decimal? Deposit = null, string? Condition = null)
{
    public static readonly string[] Conditions = ["Good", "Needs attention", "Under repair"];
    internal bool IsValid => Name is not { Length: > 80 } && Money.Valid(Deposit ?? 0) && (Condition == null || Conditions.Contains(Condition)) && !string.IsNullOrWhiteSpace(Number) && Number.Length <= 40 && Floor is >= 0 and <= 100 && Capacity is >= 1 and <= 10
        && Money.Valid(Rent) && Position is null or >= 0 and <= 9999 && Side is null or "Auto" or "North" or "South" && Layout is null or "Auto" or "Rows" or "Paired"
        && Amenities is not { Length: > 500 } && (Photos == null || Photos.Length <= 8 && Photos.All(BedInventory.ValidPhoto));

    internal void Apply(Room room)
    {
        (room.Number, room.Floor, room.Capacity, room.Rent, room.IsAc) = (Number.Trim(), Floor, Capacity, Rent, IsAc);
        room.Name = Name?.Trim() ?? room.Name;
        room.Deposit = Deposit ?? room.Deposit;
        room.Condition = Condition ?? room.Condition;
        room.Side = Side ?? room.Side;
        room.Position = Position ?? room.Position;
        room.Layout = Layout ?? room.Layout;
        room.Amenities = Amenities?.Trim() ?? room.Amenities;
        if (Photos != null) room.PhotosJson = JsonSerializer.Serialize(Photos);
    }
}
public sealed record BedChange(string Status, string Note, string PreviousStatus, string PreviousNote, DateTimeOffset? Until = null);
public sealed record BedProfileInput(string? Label, decimal? Rent);
