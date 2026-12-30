using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api;

public sealed record RoomRequest(int PropertyId, string Number, int Floor, int Capacity, decimal Rent,
    bool IsAc, string? Side = null, int? Position = null, string? Layout = null,
    string? Amenities = null, string[]? Photos = null)
{
    public bool IsValid =>
        !string.IsNullOrWhiteSpace(Number) && Number.Length <= 40 &&
        Floor is >= 0 and <= 100 && Capacity is >= 1 and <= 10 &&
        OperationsController.Money(Rent) && Position is null or >= 0 and <= 9999 &&
        Side is null or "Auto" or "North" or "South" && Layout is null or "Auto" or "Rows" or "Paired" &&
        Amenities is not { Length: > 500 } && (Photos == null || Photos.Length <= 8 && Photos.All(BedInventory.ValidPhoto));

    public void Apply(Room room)
    {
        room.Number = Number.Trim();
        room.Floor = Floor;
        room.Capacity = Capacity;
        room.Rent = Rent;
        room.IsAc = IsAc;
        room.Side = Side ?? room.Side;
        room.Position = Position ?? room.Position;
        room.Layout = Layout ?? room.Layout;
        room.Amenities = Amenities?.Trim() ?? room.Amenities;
        if (Photos != null) room.PhotosJson = JsonSerializer.Serialize(Photos);
    }
}

public static class BedInventory
{
    public static bool ValidPhoto(string? value) =>
        value is { Length: <= 2048 } && Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Scheme == "https" && uri.UserInfo.Length == 0 && uri.Host.Length > 0;

    // Allocation writes run inside Mutation's serializable transaction. Read both
    // tables before writing either one so a concurrent hold and move cannot both win.
    public static async Task<bool> Unavailable(this NestStayDbContext db, int roomId, int bed) =>
        await db.Residents.AnyAsync(r => r.RoomId == roomId && r.Bed == bed && r.Status == "Active") ||
        await db.BedHolds.AnyAsync(h => h.RoomId == roomId && h.Bed == bed);

    public static void RecordBed(this NestStayDbContext db, Resident resident, string action)
    {
        if (resident.RoomId is int room && resident.Bed is int bed)
            db.BedEvents.Add(new BedEvent
            {
                RoomId = room, Bed = bed, TenantId = resident.TenantId,
                Action = action, ResidentId = resident.Id, ResidentName = resident.Name
            });
    }

    public static void Move(this NestStayDbContext db, Resident resident, int roomId, int bed, decimal rent)
    {
        db.RecordBed(resident, "Transferred out");
        resident.RoomId = roomId;
        resident.Bed = bed;
        resident.Rent = rent;
        db.RecordBed(resident, "Transferred in");
    }
}
