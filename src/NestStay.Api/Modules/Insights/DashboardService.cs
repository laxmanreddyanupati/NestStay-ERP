using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Insights;

// The floor plan and its headline counts.
public sealed class DashboardService(NestStayDbContext db)
{
    public async Task<object> Get(int? propertyId)
    {
        var today = Clock.Today;
        var monthStart = new DateOnly(today.Year, today.Month, 1);
        var nextMonth = monthStart.AddMonths(1);
        var checkoutLimit = today.AddDays(7);
        var properties = await db.Properties.AsNoTracking().Where(p => !p.IsArchived && (propertyId == null || p.Id == propertyId)).OrderBy(p => p.Name).Select(p => new { p.Id, p.Name, p.Location }).ToListAsync();
        var rooms = await db.Rooms.AsNoTracking().Where(r => !r.IsArchived && !r.Property!.IsArchived && (propertyId == null || r.PropertyId == propertyId))
            .OrderBy(r => r.PropertyId).ThenBy(r => r.Floor).ThenBy(r => r.Position).ThenBy(r => r.Number)
            .Select(r => new { r.Id, r.PropertyId, property = r.Property!.Name, r.Number, r.Floor, r.Capacity, r.Rent, r.IsAc, r.Side, r.Position, r.Layout, r.Amenities, r.PhotosJson }).ToListAsync();
        // Three flat queries joined in memory: no per-room round trips and no row multiplication.
        var people = (await db.Residents.AsNoTracking().Where(r => r.Status == "Active" && r.RoomId != null).Select(r => new { r.Id, r.Name, r.RoomId, r.Bed }).ToListAsync()).ToLookup(r => r.RoomId!.Value);
        var holds = (await db.BedHolds.AsNoTracking().Select(h => new { h.RoomId, h.Bed, h.Status, h.Note }).ToListAsync()).ToLookup(h => h.RoomId);
        var plan = rooms.Select(r => new
        {
            r.Id, r.PropertyId, r.property, r.Number, r.Floor, r.Capacity, r.Rent, r.IsAc, r.Side, r.Position, r.Layout, r.Amenities, photos = Photos(r.PhotosJson),
            beds = Enumerable.Range(1, r.Capacity).Select(number =>
            {
                var person = people[r.Id].FirstOrDefault(x => x.Bed == number);
                var hold = holds[r.Id].FirstOrDefault(x => x.Bed == number);
                return new { number, status = person != null ? "Occupied" : hold?.Status ?? "Available", residentId = person?.Id, residentName = person?.Name, note = hold?.Note ?? "" };
            }).ToArray()
        }).ToArray();
        var beds = plan.SelectMany(r => r.beds).ToArray();
        var occupied = beds.Count(b => b.status == "Occupied");
        var residents = db.Residents.AsNoTracking().Where(r => propertyId == null || r.Room!.PropertyId == propertyId);
        var active = residents.Where(r => r.Status == "Active");
        var activeResidents = await active.CountAsync();
        var expectedRent = await active.SumAsync(r => (decimal?)r.Rent) ?? 0m;
        var pendingDues = await db.Invoices.Where(i => propertyId == null || i.Resident!.Room!.PropertyId == propertyId)
            .Select(i => i.Amount - (i.Payments.Sum(p => (decimal?)p.Amount) ?? 0m)).Where(b => b > 0).SumAsync(b => (decimal?)b) ?? 0m;
        var monthlyCollections = await Collected.From(db).Where(r => r.On >= monthStart && r.On < nextMonth && (propertyId == null || r.PropertyId == propertyId)).SumAsync(r => (decimal?)r.Amount) ?? 0m;
        return new
        {
            properties = properties.Count, rooms = rooms.Count, beds = beds.Length, occupied, available = beds.Count(b => b.status == "Available"),
            occupancy = beds.Length == 0 ? 0 : Math.Round(occupied * 100m / beds.Length, 1), activeResidents, monthlyCollections, pendingDues,
            todaysAdmissions = await residents.CountAsync(r => r.JoinedOn == today),
            upcomingCheckouts = await active.CountAsync(r => r.ExpectedVacating >= today && r.ExpectedVacating <= checkoutLimit),
            propertiesList = properties.Select(p =>
            {
                var own = plan.Where(r => r.PropertyId == p.Id).ToList();
                return new { p.Id, p.Name, p.Location, rooms = own.Count, beds = own.Sum(r => r.Capacity), occupied = own.Sum(r => r.beds.Count(b => b.status == "Occupied")) };
            }),
            floorPlan = new { properties, rooms = plan, activeResidents, expectedRent, outstanding = pendingDues }
        };
    }

    static string[] Photos(string? json)
    {
        try { return string.IsNullOrWhiteSpace(json) ? [] : JsonSerializer.Deserialize<string[]>(json) ?? []; }
        catch (JsonException) { return []; }
    }
}
