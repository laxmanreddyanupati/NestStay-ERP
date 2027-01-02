using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Modules.Saas;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Properties;

// Changes many floors, rooms or beds at once. The preview and the change run the same plan. The preview returns a
// fingerprint of that plan, and the change is refused unless it still matches, so what was confirmed is what happens
// and sending it twice does nothing the second time.
public sealed class BulkService(NestStayDbContext db, ITenantContext tenant, AuditScope audit, EntitlementService entitlements)
{
    const int MaxRooms = 500;
    public static readonly string[] Actions = ["floors", "rooms", "beds", "price", "amenities", "condition", "block", "unblock"];

    sealed record Step(BulkItem Item, Func<Task> Apply);

    public async Task<BulkPlan> Preview(int propertyId, BulkRequest input) => Describe(propertyId, input, await Plan(propertyId, input));

    public async Task<BulkPlan> Apply(int propertyId, BulkRequest input)
    {
        var steps = await Plan(propertyId, input);
        var plan = Describe(propertyId, input, steps);
        if (plan.Problems > 0) throw ApiException.Invalid("Fix the problems shown in the preview first.");
        if (plan.Changes == 0) throw ApiException.Conflict("There is nothing to change.");
        if (input.Fingerprint != plan.Fingerprint) throw ApiException.Conflict("Something changed since the preview. Preview it again.");
        await entitlements.Within(Limit.Beds, async () =>
        {
            foreach (var step in steps.Where(s => s.Item.Change)) await step.Apply();
            await db.SaveChangesAsync();
        });
        (audit.EntityId, audit.Details) = (propertyId, $"{input.Action}: {plan.Changes} changed");
        return plan;
    }

    static BulkPlan Describe(int propertyId, BulkRequest input, List<Step> steps)
    {
        var items = steps.Select(s => s.Item).ToList();
        var text = JsonSerializer.Serialize(new { propertyId, request = input with { Fingerprint = null }, items });
        return new BulkPlan(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))), items.Count(i => i.Change), items.Count(i => i.Problem != null), items);
    }

    async Task<List<Step>> Plan(int propertyId, BulkRequest input)
    {
        if (!await db.Properties.AnyAsync(p => p.Id == propertyId && !p.IsArchived)) throw ApiException.NotFound("Property not found.");
        return input.Action switch
        {
            "floors" => await Floors(propertyId, input),
            "rooms" => await Rooms(propertyId, input),
            "beds" or "price" or "amenities" or "condition" => await Edit(propertyId, input),
            "block" or "unblock" => await Block(propertyId, input),
            _ => throw ApiException.Invalid("Choose a bulk action.")
        };
    }

    static (int From, int To) Levels(BulkRequest input)
    {
        if (input.FromFloor is not { } from || input.ToFloor is not { } to || from < 0 || to > 100 || from > to) throw ApiException.Invalid("Choose floors from 0 to 100, lowest first.");
        return (from, to);
    }

    async Task<List<Step>> Floors(int propertyId, BulkRequest input)
    {
        var (from, to) = Levels(input);
        if (input.NamePattern is { Length: > 50 }) throw ApiException.Invalid("Use up to 50 characters for the floor name.");
        var existing = await db.Floors.Where(f => f.PropertyId == propertyId).ToListAsync();
        string Name(int level) => string.IsNullOrWhiteSpace(input.NamePattern) ? "" : input.NamePattern.Contains("{n}") ? input.NamePattern.Trim().Replace("{n}", level.ToString()) : $"{input.NamePattern.Trim()} {level}";
        return Enumerable.Range(from, to - from + 1).Select(level =>
        {
            var row = existing.FirstOrDefault(f => f.Level == level);
            var next = Name(level) is { Length: > 0 } n ? n : PropertySetupService.DefaultFloorName(level);
            var now = row == null ? "" : row.IsArchived ? "Archived" : row.Name == "" ? PropertySetupService.DefaultFloorName(level) : row.Name;
            var taken = existing.Any(f => f.Level != level && (f.Level < from || f.Level > to) && string.Equals(f.Name, next, StringComparison.OrdinalIgnoreCase));
            return new Step(new BulkItem($"Level {level}", now, next, now != next, taken ? "Another floor has this name" : null), () =>
            {
                if (row == null) db.Floors.Add(row = new Floor { PropertyId = propertyId, Level = level });
                (row.Name, row.IsArchived) = (Name(level), false);
                return Task.CompletedTask;
            });
        }).ToList();
    }

    async Task<List<Step>> Rooms(int propertyId, BulkRequest input)
    {
        var (from, to) = Levels(input);
        int count = input.RoomsPerFloor ?? 0, start = input.StartNumber ?? 1;
        if (count is < 1 or > 60 || start is < 1 or > 900 || (to - from + 1) * count > MaxRooms) throw ApiException.Invalid($"Create 1 to 60 rooms on each floor, and up to {MaxRooms} at once.");
        var prefix = input.Prefix?.Trim() ?? "";
        if (prefix.Length > 10) throw ApiException.Invalid("Use up to 10 characters for the prefix.");
        var taken = (await db.Rooms.Where(r => r.PropertyId == propertyId).Select(r => new { r.Number, r.IsArchived }).ToListAsync()).ToDictionary(r => r.Number, r => r.IsArchived, StringComparer.OrdinalIgnoreCase);
        var floors = await db.Floors.Where(f => f.PropertyId == propertyId).ToListAsync();
        var steps = new List<Step>();
        for (var level = from; level <= to; level++)
            for (var n = 0; n < count; n++)
            {
                var (floor, number, position) = (level, $"{prefix}{(level == 0 ? "G" : level)}{start + n:D2}", n + 1);
                var request = new RoomRequest(propertyId, number, floor, input.Capacity ?? 0, input.Rent ?? -1, input.IsAc ?? false, Position: position, Amenities: CleanList(input.Amenities ?? ""), Deposit: input.Deposit);
                if (!request.IsValid) throw ApiException.Invalid("Check the sharing, rent, deposit and amenities.");
                var problem = taken.TryGetValue(number, out var archived) ? archived ? "An archived room has this number" : "This room already exists" : floors.Any(f => f.Level == floor && f.IsArchived) ? "This floor is archived" : null;
                steps.Add(new Step(new BulkItem($"Room {number}", "", $"{PropertySetupService.DefaultFloorName(floor)} · {input.Capacity} bed{(input.Capacity == 1 ? "" : "s")} · {(request.IsAc ? "AC" : "Non-AC")} · ₹{request.Rent:0.##}", problem == null, problem), () =>
                {
                    var room = new Room { PropertyId = propertyId };
                    request.Apply(room);
                    db.Rooms.Add(room);
                    if (floors.All(f => f.Level != floor)) { var added = new Floor { PropertyId = propertyId, Level = floor }; floors.Add(added); db.Floors.Add(added); }
                    return Task.CompletedTask;
                }));
            }
        return steps;
    }

    async Task<List<Room>> Selected(int propertyId, BulkRequest input)
    {
        var rooms = db.Rooms.Where(r => r.PropertyId == propertyId && !r.IsArchived);
        if (input.RoomIds is { Length: > 0 } ids) rooms = rooms.Where(r => ids.Contains(r.Id));
        if (input.Floor is { } floor) rooms = rooms.Where(r => r.Floor == floor);
        if (input.Sharing is { } sharing) rooms = rooms.Where(r => r.Capacity == sharing);
        if (input.Ac is { } ac) rooms = rooms.Where(r => r.IsAc == ac);
        var found = await rooms.OrderBy(r => r.Floor).ThenBy(r => r.Number).Take(MaxRooms + 1).ToListAsync();
        if (found.Count == 0) throw ApiException.Invalid("No rooms match that selection.");
        if (found.Count > MaxRooms) throw ApiException.Invalid($"Change up to {MaxRooms} rooms at once. Choose a floor.");
        return found;
    }

    async Task<List<Step>> Edit(int propertyId, BulkRequest input)
    {
        var rooms = await Selected(propertyId, input);
        var ids = rooms.Select(r => r.Id).ToList();
        // The highest bed in use in each room, which its capacity cannot go below.
        var used = input.Action != "beds" ? [] : (await db.Residents.Where(r => r.Status == "Active" && r.RoomId != null && ids.Contains(r.RoomId.Value)).Select(r => new { RoomId = r.RoomId!.Value, Bed = r.Bed ?? 0 }).ToListAsync())
            .Concat(await db.BedHolds.Where(h => ids.Contains(h.RoomId)).Select(h => new { h.RoomId, h.Bed }).ToListAsync()).GroupBy(x => x.RoomId).ToDictionary(g => g.Key, g => g.Max(x => x.Bed));
        return rooms.Select(room =>
        {
            (string Now, string Next, string? Problem, Action Apply) change = input.Action switch
            {
                "beds" => Beds(room, input.Capacity ?? 0, used.GetValueOrDefault(room.Id)),
                "price" => Price(room, input),
                "amenities" => Amenities(room, input),
                _ => Condition(room, input.Condition)
            };
            return new Step(new BulkItem($"Room {room.Number}", change.Now, change.Next, change.Problem == null && change.Now != change.Next, change.Problem), () => { change.Apply(); return Task.CompletedTask; });
        }).ToList();
    }

    static (string, string, string?, Action) Beds(Room room, int beds, int used)
    {
        if (beds is < 1 or > 10) throw ApiException.Invalid("A room can have 1 to 10 beds.");
        return ($"{room.Capacity} beds", $"{beds} beds", used > beds ? $"Bed {used} is in use" : null, () => room.Capacity = beds);
    }

    static (string, string, string?, Action) Price(Room room, BulkRequest input)
    {
        if (input.Value is not { } value) throw ApiException.Invalid("Enter an amount.");
        var next = input.Mode switch
        {
            "set" => value, "add" => room.Rent + value, "percent" => decimal.Round(room.Rent * (1 + value / 100), 0, MidpointRounding.AwayFromZero),
            _ => throw ApiException.Invalid("Choose to set the rent, or change it by an amount or a percentage.")
        };
        return ($"₹{room.Rent:0.##}", $"₹{next:0.##}", Money.Valid(next) ? null : "The rent would not be valid", () => room.Rent = next);
    }

    public static string CleanList(string text) => string.Join(", ", text.Split([',', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase));

    static (string, string, string?, Action) Amenities(Room room, BulkRequest input)
    {
        static string[] Parts(string text) => text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        string[] given = Parts(CleanList(input.Amenities ?? "")), now = Parts(room.Amenities);
        if (given.Length == 0 && input.Mode != "replace") throw ApiException.Invalid("Enter at least one amenity.");
        var next = string.Join(", ", input.Mode switch
        {
            "add" => now.Concat(given).Distinct(StringComparer.OrdinalIgnoreCase), "remove" => now.Except(given, StringComparer.OrdinalIgnoreCase), "replace" => given,
            _ => throw ApiException.Invalid("Choose to add, remove or replace amenities.")
        });
        return (string.Join(", ", now), next, next.Length > 500 ? "Too many amenities" : null, () => room.Amenities = next);
    }

    static (string, string, string?, Action) Condition(Room room, string? condition)
    {
        if (condition == null || !RoomRequest.Conditions.Contains(condition)) throw ApiException.Invalid("Choose a room condition.");
        return (room.Condition, condition, null, () => room.Condition = condition);
    }

    // Blocks the free beds of the chosen rooms. Occupied and reserved beds are listed as untouched, never changed.
    async Task<List<Step>> Block(int propertyId, BulkRequest input)
    {
        var note = input.Note?.Trim() ?? "";
        if (note.Length > 200) throw ApiException.Invalid("Use up to 200 characters for the reason.");
        var rooms = await Selected(propertyId, input);
        var ids = rooms.Select(r => r.Id).ToList();
        await ClearExpired(input);
        var people = (await db.Residents.Where(r => r.Status == "Active" && r.RoomId != null && ids.Contains(r.RoomId.Value)).Select(r => new { r.RoomId, r.Bed }).ToListAsync()).Select(r => (r.RoomId!.Value, r.Bed ?? 0)).ToHashSet();
        var holds = (await db.BedHolds.Where(h => ids.Contains(h.RoomId)).ToListAsync()).ToDictionary(h => (h.RoomId, h.Bed));
        var block = input.Action == "block";
        return rooms.SelectMany(room => Enumerable.Range(1, room.Capacity).Select(bed =>
        {
            var hold = holds.GetValueOrDefault((room.Id, bed));
            var now = people.Contains((room.Id, bed)) ? "Occupied" : hold?.Status ?? "Available";
            var change = block ? now == "Available" : now == "Maintenance";
            return new Step(new BulkItem($"Room {room.Number}, bed {bed}", now, change ? block ? "Maintenance" : "Available" : now, change, null), () =>
            {
                if (block) db.BedHolds.Add(new BedHold { RoomId = room.Id, Bed = bed, Status = "Maintenance", Note = note });
                else db.BedHolds.Remove(hold!);
                db.BedEvents.Add(new BedEvent { RoomId = room.Id, Bed = bed, Action = block ? "Maintenance" : "Released · Maintenance", Note = note });
                return Task.CompletedTask;
            });
        })).ToList();
    }

    // Only when applying, which is inside a transaction. A preview changes nothing.
    async Task ClearExpired(BulkRequest input) { if (input.Fingerprint != null && db.Database.CurrentTransaction != null) await db.ReleaseExpired(tenant.TenantId); }
}

public sealed record BulkItem(string Target, string Now, string Next, bool Change, string? Problem);
public sealed record BulkPlan(string Fingerprint, int Changes, int Problems, List<BulkItem> Items);
public sealed record BulkRequest(string? Action, int[]? RoomIds = null, int? Floor = null, int? Sharing = null, bool? Ac = null, int? FromFloor = null, int? ToFloor = null, string? NamePattern = null, int? RoomsPerFloor = null,
    int? StartNumber = null, string? Prefix = null, int? Capacity = null, decimal? Rent = null, decimal? Deposit = null, bool? IsAc = null, string? Amenities = null, string? Mode = null, decimal? Value = null, string? Condition = null,
    string? Note = null, string? Fingerprint = null);
