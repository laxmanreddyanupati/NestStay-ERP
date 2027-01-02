using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Properties;

// Rooms and their beds as cards: searched, filtered and paged by the database, one page of rooms at a time.
public sealed class BedBoardService(NestStayDbContext db)
{
    static readonly Dictionary<string, string> Names = new() { ["Inactive"] = "Blocked" };
    public static string Display(string status) => Names.GetValueOrDefault(status, status);

    IQueryable<OperationalRecord> Notices => db.Records.Where(v => v.Module == "vacating" && v.Status == "Approved");

    IQueryable<Room> Matching(BoardQuery query, bool status)
    {
        var rooms = db.Rooms.AsNoTracking().Where(r => !r.IsArchived && !r.Property!.IsArchived);
        if (query.PropertyId is { } property) rooms = rooms.Where(r => r.PropertyId == property);
        if (query.Floor is { } floor) rooms = rooms.Where(r => r.Floor == floor);
        if (query.Sharing is { } sharing) rooms = rooms.Where(r => r.Capacity == sharing);
        if (query.Ac is { } ac) rooms = rooms.Where(r => r.IsAc == ac);
        if (query.Condition is { Length: > 0 } condition) rooms = rooms.Where(r => r.Condition == condition);
        if (query.RentFrom is { } least) rooms = rooms.Where(r => r.Rent >= least);
        if (query.RentTo is { } most) rooms = rooms.Where(r => r.Rent <= most);
        if (query.Term is { } term)
            rooms = rooms.Where(r => r.Number.ToLower().Contains(term) || r.Name.ToLower().Contains(term) || r.Residents.Any(x => x.Status == "Active" && x.Name.ToLower().Contains(term))
                || db.BedHolds.Any(h => h.RoomId == r.Id && h.Note.ToLower().Contains(term)) || db.BedProfiles.Any(b => b.RoomId == r.Id && b.Label.ToLower().Contains(term)));
        if (!status) return rooms;
        return query.Status switch
        {
            "Available" => rooms.Where(r => r.Capacity > r.Residents.Count(x => x.Status == "Active") + db.BedHolds.Count(h => h.RoomId == r.Id)),
            "Occupied" => rooms.Where(r => r.Residents.Any(x => x.Status == "Active")),
            "Under notice" => rooms.Where(r => r.Residents.Any(x => x.Status == "Active" && Notices.Any(v => v.ResidentId == x.Id))),
            "Reserved" or "Maintenance" => rooms.Where(r => db.BedHolds.Any(h => h.RoomId == r.Id && h.Status == query.Status)),
            "Blocked" => rooms.Where(r => db.BedHolds.Any(h => h.RoomId == r.Id && h.Status == "Inactive")),
            _ => rooms
        };
    }

    public async Task<object> Get(BoardQuery query, CancellationToken cancellationToken)
    {
        query.Page ??= 1;
        query.PageSize ??= 24;
        var page = await Matching(query, true).OrderBy(r => r.Property!.Name).ThenBy(r => r.PropertyId).ThenBy(r => r.Floor).ThenBy(r => r.Position).ThenBy(r => r.Number)
            .Select(r => new { r.Id, r.PropertyId, Property = r.Property!.Name, r.Number, r.Name, r.Floor, r.Capacity, r.Rent, r.Deposit, r.IsAc, r.Amenities, r.Condition }).ToPage(query, cancellationToken);
        var ids = page.Items.Select(r => r.Id).ToList();
        var properties = page.Items.Select(r => r.PropertyId).Distinct().ToList();
        var people = (await db.Residents.AsNoTracking().Where(r => r.Status == "Active" && r.RoomId != null && ids.Contains(r.RoomId.Value))
            .Select(r => new { r.Id, r.Name, RoomId = r.RoomId!.Value, r.Bed, r.Rent, r.ExpectedVacating, LeavingOn = Notices.Where(v => v.ResidentId == r.Id).Max(v => (DateOnly?)v.RecordDate) }).ToListAsync(cancellationToken)).ToLookup(r => r.RoomId);
        var holds = (await db.BedHolds.AsNoTracking().Where(h => ids.Contains(h.RoomId)).ToListAsync(cancellationToken)).ToLookup(h => h.RoomId);
        var profiles = (await db.BedProfiles.AsNoTracking().Where(b => ids.Contains(b.RoomId)).ToListAsync(cancellationToken)).ToLookup(b => b.RoomId);
        var floors = (await db.Floors.AsNoTracking().Where(f => properties.Contains(f.PropertyId) && f.Name != "").ToListAsync(cancellationToken)).ToDictionary(f => (f.PropertyId, f.Level), f => f.Name);
        var items = page.Items.Select(r => new
        {
            r.Id, r.PropertyId, r.Property, r.Number, r.Name, r.Floor, floorName = floors.GetValueOrDefault((r.PropertyId, r.Floor), PropertySetupService.DefaultFloorName(r.Floor)), r.Capacity, r.Rent, r.Deposit, r.IsAc, r.Amenities, r.Condition,
            beds = Enumerable.Range(1, r.Capacity).Select(number =>
            {
                var person = people[r.Id].FirstOrDefault(x => x.Bed == number);
                var hold = person == null ? holds[r.Id].FirstOrDefault(h => h.Bed == number) : null;
                var profile = profiles[r.Id].FirstOrDefault(b => b.Bed == number);
                return new
                {
                    number, label = BedInventory.Label(r.Number, number, profile?.Label), customLabel = profile?.Label ?? "", ownRent = profile?.Rent, rent = profile?.Rent ?? r.Rent,
                    status = person != null ? person.LeavingOn != null ? "Under notice" : "Occupied" : Display(hold?.Status ?? "Available"), residentId = person?.Id, residentName = person?.Name, paying = person?.Rent,
                    leavingOn = person == null ? null : person.LeavingOn ?? person.ExpectedVacating, holdStatus = hold?.Status, note = hold?.Note ?? "", until = hold?.ExpiresAt,
                    heldFor = hold?.OnboardingId != null ? "registration" : hold?.RecordId != null ? "booking" : null
                };
            }).ToArray()
        }).ToList();
        return new { page.Page, page.PageSize, page.Total, totals = await Totals(Matching(query, false), cancellationToken), items };
    }

    // Across every matching room, not just this page. The status filter is left out so each count stays useful as a filter.
    async Task<object> Totals(IQueryable<Room> rooms, CancellationToken cancellationToken)
    {
        var beds = await rooms.SumAsync(r => (int?)r.Capacity, cancellationToken) ?? 0;
        var active = db.Residents.Where(x => x.Status == "Active" && rooms.Any(r => r.Id == x.RoomId));
        var occupied = await active.CountAsync(cancellationToken);
        var leaving = await active.CountAsync(x => Notices.Any(v => v.ResidentId == x.Id), cancellationToken);
        var holds = await db.BedHolds.Where(h => rooms.Any(r => r.Id == h.RoomId)).GroupBy(h => h.Status).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken);
        return new
        {
            beds, occupied = occupied - leaving, underNotice = leaving, reserved = holds.GetValueOrDefault("Reserved"), maintenance = holds.GetValueOrDefault("Maintenance"), blocked = holds.GetValueOrDefault("Inactive"),
            available = Math.Max(0, beds - occupied - holds.Values.Sum())
        };
    }
}

public sealed class BoardQuery : ListQuery
{
    public int? Floor { get; set; }
    public int? Sharing { get; set; }
    public bool? Ac { get; set; }
    public string? Condition { get; set; }
    public decimal? RentFrom { get; set; }
    public decimal? RentTo { get; set; }
}
