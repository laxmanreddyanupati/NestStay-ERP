using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NestStay.Infrastructure;

namespace NestStay.Api;

[ApiController, Route("api/dashboard"), Authorize(Roles = "Owner,Manager,SuperAdmin")]
public sealed class DashboardController(NestStayDbContext db) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get()
    {
        var properties = await db.Properties.AsNoTracking().Where(p => !p.IsArchived).OrderBy(p => p.Name)
            .Select(p => new { p.Id, p.Name, p.Location }).ToListAsync();
        var rooms = await db.Rooms.AsNoTracking().Where(r => !r.IsArchived && !r.Property!.IsArchived)
            .OrderBy(r => r.PropertyId).ThenBy(r => r.Floor).ThenBy(r => r.Position).ThenBy(r => r.Number)
            .Select(r => new
            {
                r.Id, r.PropertyId, property = r.Property!.Name, r.Number, r.Floor, r.Capacity, r.Rent,
                r.IsAc, r.Side, r.Position, r.Layout, r.Amenities, r.PhotosJson,
                people = r.Residents.Where(x => x.Status == "Active").Select(x => new { x.Id, x.Name, x.Bed }).ToList(),
                holds = db.BedHolds.Where(h => h.RoomId == r.Id).Select(h => new { h.Bed, h.Status, h.Note }).ToList()
            }).AsSplitQuery().ToListAsync();
        var planRooms = rooms.Select(r => new
        {
            r.Id, r.PropertyId, r.property, r.Number, r.Floor, r.Capacity, r.Rent, r.IsAc,
            r.Side, r.Position, r.Layout, r.Amenities, photos = DeserializePhotos(r.PhotosJson),
            beds = Enumerable.Range(1, r.Capacity).Select(number =>
            {
                var person = r.people.FirstOrDefault(x => x.Bed == number);
                var hold = r.holds.FirstOrDefault(x => x.Bed == number);
                return new
                {
                    number, status = person != null ? "Occupied" : hold?.Status ?? "Available",
                    residentId = person?.Id, residentName = person?.Name, note = hold?.Note ?? ""
                };
            }).ToArray()
        }).ToArray();
        var beds = planRooms.SelectMany(r => r.beds).ToArray();
        var occupied = beds.Count(b => b.status == "Occupied");
        var activeResidents = await db.Residents.AsNoTracking().CountAsync(x => x.Status == "Active");
        var expectedRent = await db.Residents.AsNoTracking().Where(x => x.Status == "Active").SumAsync(x => (decimal?)x.Rent) ?? 0m;
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddMinutes(330));
        var month = today.ToString("yyyy-MM");
        var checkoutLimit = today.AddDays(7);
        var todaysAdmissions = await db.Residents.CountAsync(r => r.JoinedOn == today);
        var upcomingCheckouts = await db.Residents.CountAsync(r => r.Status == "Active"
            && r.ExpectedVacating >= today && r.ExpectedVacating <= checkoutLimit);
        var invoices = await db.Invoices.AsNoTracking().Select(i => new
        {
            balance = i.Amount - i.Payments.Sum(p => p.Amount)
        }).ToListAsync();
        var pendingDues = invoices.Sum(i => Math.Max(0, i.balance));
        var monthStart = DateOnly.ParseExact(month + "-01", "yyyy-MM-dd");
        var nextMonth = monthStart.AddMonths(1);
        var monthlyCollections = await db.Payments.Where(p => p.PaidOn >= monthStart && p.PaidOn < nextMonth)
            .SumAsync(p => p.Amount);
        return Ok(new
        {
            properties = properties.Count, rooms = rooms.Count, beds = beds.Length, occupied,
            available = beds.Count(b => b.status == "Available"),
            occupancy = beds.Length == 0 ? 0 : Math.Round(occupied * 100m / beds.Length, 1),
            activeResidents, monthlyCollections, pendingDues,
            todaysAdmissions, upcomingCheckouts,
            propertiesList = properties.Select(p =>
            {
                var list = rooms.Where(r => r.PropertyId == p.Id).ToList();
                return new { p.Id, p.Name, p.Location, rooms = list.Count, beds = list.Sum(r => r.Capacity),
                    occupied = list.Sum(r => r.people.Count()) };
            }),
            floorPlan = new { properties, rooms = planRooms, activeResidents,
                expectedRent, outstanding = pendingDues }
        });
    }

    private static string[] DeserializePhotos(string? photosJson)
    {
        if (string.IsNullOrWhiteSpace(photosJson))
            return [];
        try
        {
            return JsonSerializer.Deserialize<string[]>(photosJson) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
