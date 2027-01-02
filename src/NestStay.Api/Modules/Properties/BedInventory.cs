using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Properties;

// Who is in which bed. Every method that decides something runs under the workspace lock, so the answer stays true
// until the caller saves. Unique indexes on residents, holds and occupancies back this up.
public static class BedInventory
{
    public static bool ValidPhoto(string? value) => value is { Length: <= 2048 } && Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Scheme == "https" && uri.UserInfo.Length == 0 && uri.Host.Length > 0;

    // "101-A" unless the owner named the bed.
    public static string Label(string room, int bed, string? custom) => string.IsNullOrEmpty(custom) ? $"{room}-{(char)('A' + bed - 1)}" : custom;

    // Expired holds are already invisible here, through the query filter.
    public static async Task<bool> Unavailable(this NestStayDbContext db, int roomId, int bed) =>
        await db.Residents.AnyAsync(r => r.RoomId == roomId && r.Bed == bed && r.Status == "Active") || await db.BedHolds.AnyAsync(h => h.RoomId == roomId && h.Bed == bed);

    public static async Task<decimal> RentFor(this NestStayDbContext db, Room room, int bed) =>
        await db.BedProfiles.Where(b => b.RoomId == room.Id && b.Bed == bed).Select(b => b.Rent).FirstOrDefaultAsync() ?? room.Rent;

    public static void RecordBed(this NestStayDbContext db, Resident resident, string action)
    {
        if (resident is { RoomId: { } room, Bed: { } bed })
            db.BedEvents.Add(new BedEvent { RoomId = room, Bed = bed, TenantId = resident.TenantId, Action = action, ResidentId = resident.Id, ResidentName = resident.Name });
    }

    public static void StartStay(this NestStayDbContext db, Resident resident, DateOnly from, string reason)
    {
        db.RecordBed(resident, reason);
        db.Occupancies.Add(new Occupancy { TenantId = resident.TenantId, ResidentId = resident.Id, RoomId = resident.RoomId!.Value, Bed = resident.Bed!.Value, FromDate = from, Rent = resident.Rent, Reason = reason });
    }

    public static async Task EndStay(this NestStayDbContext db, Resident resident, DateOnly to, string reason)
    {
        db.RecordBed(resident, reason);
        var current = await db.Occupancies.SingleOrDefaultAsync(o => o.ResidentId == resident.Id && o.ToDate == null);
        // Residents added outside the app have no history row yet.
        if (current == null && resident is { RoomId: { } room, Bed: { } bed })
            db.Occupancies.Add(current = new Occupancy { TenantId = resident.TenantId, ResidentId = resident.Id, RoomId = room, Bed = bed, FromDate = resident.JoinedOn, Rent = resident.Rent, Reason = "Admitted" });
        if (current != null) current.ToDate = to < current.FromDate ? current.FromDate : to;
        // The index on open rows must see this one closed before the next one starts.
        await db.SaveChangesAsync();
    }

    public static async Task Move(this NestStayDbContext db, Resident resident, int roomId, int bed, decimal rent)
    {
        await db.EndStay(resident, Clock.Today, "Transferred out");
        (resident.RoomId, resident.Bed, resident.Rent) = (roomId, bed, rent);
        db.StartStay(resident, Clock.Today, "Transferred in");
    }

    // Holds the bed, or refuses. Expired rows are cleared first because they still occupy the unique index.
    public static async Task Hold(this NestStayDbContext db, BedHold hold)
    {
        await db.ReleaseExpired(hold.TenantId);
        if (!await db.Rooms.AnyAsync(r => r.Id == hold.RoomId && !r.IsArchived && hold.Bed >= 1 && hold.Bed <= r.Capacity)) throw ApiException.Invalid("Choose a valid room and bed.");
        if (await db.Unavailable(hold.RoomId, hold.Bed)) throw ApiException.Conflict("That bed is occupied or already held.");
        db.BedHolds.Add(hold);
        db.BedEvents.Add(new BedEvent { TenantId = hold.TenantId, RoomId = hold.RoomId, Bed = hold.Bed, Action = hold.Status, Note = hold.Note });
        await db.SaveChangesAsync();
    }

    public static async Task Release(this NestStayDbContext db, BedHold? hold, string action = "Released · Reserved")
    {
        if (hold == null) return;
        db.BedHolds.Remove(hold);
        db.BedEvents.Add(new BedEvent { TenantId = hold.TenantId, RoomId = hold.RoomId, Bed = hold.Bed, Action = action, Note = hold.Note });
        await db.SaveChangesAsync();
    }

    // Clears holds whose time has passed and tells whatever they were for. Returns what they were held for.
    public static async Task<List<string>> ReleaseExpired(this NestStayDbContext db, int tenantId)
    {
        var now = DateTimeOffset.UtcNow;
        var expired = await db.BedHolds.IgnoreQueryFilters().Where(h => h.TenantId == tenantId && h.ExpiresAt != null && h.ExpiresAt <= now).ToListAsync();
        foreach (var hold in expired)
        {
            db.BedHolds.Remove(hold);
            db.BedEvents.Add(new BedEvent { TenantId = tenantId, RoomId = hold.RoomId, Bed = hold.Bed, Action = "Reservation expired", Note = hold.Note });
            if (hold.RecordId is { } id && await db.Records.IgnoreQueryFilters().SingleOrDefaultAsync(r => r.Id == id && r.TenantId == tenantId && r.Module == "bookings" && r.Status == "Reserved") is { } booking)
            {
                booking.Status = "Contacted";
                db.RecordEvents.Add(new RecordEvent { TenantId = tenantId, RecordId = id, Kind = "Reservation expired", FromStatus = "Reserved", ToStatus = "Contacted", Note = "The bed is free again" });
                if (await db.Bookings.IgnoreQueryFilters().SingleOrDefaultAsync(b => b.TenantId == tenantId && b.RecordId == id) is { } detail) detail.FollowUpOn = Clock.Today;
            }
        }
        if (expired.Count > 0) await db.SaveChangesAsync();
        return expired.Select(h => h.Note).ToList();
    }
}
