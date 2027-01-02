using System.Globalization;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Modules.Operations;

namespace NestStay.Api.Modules.Insights;

public sealed record SummaryFigure(string Label, string Value, string Page);
public sealed record BusinessReport(DateOnly From, DateOnly To, SummaryFigure[] Rows);

public sealed partial class ActionCenterService
{
    // Period figures describe transactions. Occupancy, work and preparation are live snapshots.
    // A report that is sent covers the time that ended before the day it is made for. The screen includes today.
    public async Task<BusinessReport> BusinessSummary(int? propertyId, string period, DateOnly? sentOn = null)
    {
        var today = sentOn?.AddDays(period == "Monthly" ? 0 : -1) ?? Clock.Today;
        var first = new DateOnly(today.Year, today.Month, 1);
        var (from, to) = period switch
        {
            "Daily" => (today, today),
            "Weekly" => (today.AddDays(-6), today),
            "Monthly" => (first.AddMonths(-1), first.AddDays(-1)),
            _ => throw ApiException.Invalid("Select Daily, Weekly or Monthly.")
        };
        var start = Clock.StartOf(from);
        var end = Clock.StartOf(to.AddDays(1));
        var properties = await db.Properties.Where(p => !p.IsArchived && (propertyId == null || p.Id == propertyId)).Select(p => p.Id).ToListAsync();
        if (propertyId != null && properties.Count == 0) throw ApiException.NotFound("Property not found.");
        var rooms = db.Rooms.Where(r => properties.Contains(r.PropertyId) && !r.IsArchived);
        var beds = await rooms.SumAsync(r => r.Capacity);
        var residents = Residents(propertyId);
        var occupied = await residents.CountAsync(r => r.Status == "Active" && rooms.Any(room => room.Id == r.RoomId));
        var held = await db.BedHolds.CountAsync(h => rooms.Any(r => r.Id == h.RoomId));
        var records = Records(propertyId);
        var enquiries = await records.CountAsync(r => r.Module == "bookings" && r.CreatedAt >= start && r.CreatedAt < end);
        var rent = await db.Payments.Where(p => p.PaidOn >= from && p.PaidOn <= to && p.Invoice!.Kind == "Rent" &&
            (propertyId == null || p.Invoice!.PropertyId == propertyId)).SumAsync(p => p.Amount);
        var expenses = (await records.Where(r => r.Module == "expenses" && r.Status == "Recorded" && r.RecordDate >= from && r.RecordDate <= to)
            .Select(r => r.DataJson).ToListAsync()).Sum(json => decimal.TryParse(RecordService.Read(json).GetValueOrDefault("amount"), NumberStyles.Number, CultureInfo.InvariantCulture, out var amount) ? amount : 0m);
        var refunds = db.Refunds.Where(r => (r.Status == "Approved" || r.Status == "Requested") && (propertyId == null || r.Resident!.Room!.PropertyId == propertyId));
        var now = DateTimeOffset.UtcNow;
        var overdue = await (from w in db.WorkItems join r in records on w.RecordId equals r.Id
            where r.Status != "Archived" && r.Status != "Cancelled" && r.Status != WorkService.Waiting && w.CompletedAt == null && w.DueAt < now select w.Id).CountAsync();
        var failed = await db.AutomationRuns.CountAsync(x => (propertyId == null || x.ScopeId == propertyId) && (x.Status == "Failed" || x.Status == "DeadLetter"));
        var meals = new List<FoodService.MealCount>();
        foreach (var id in properties) meals.AddRange(await food.Counts(id, today));
        static string Money(decimal amount) => "INR " + amount.ToString("N2", CultureInfo.GetCultureInfo("en-IN"));
        SummaryFigure[] rows = [
            new("Occupied beds", $"{occupied} of {beds}", "Rooms"),
            new("Available beds", Math.Max(0, beds - held - occupied).ToString(), "Rooms"),
            new("Check-outs in 14 days", (await Departures(propertyId, today)).Count.ToString(), "Vacancies"),
            new("New booking enquiries", enquiries.ToString(), "Bookings"),
            new("Check-ins today", (await residents.CountAsync(r => r.JoinedOn == today)).ToString(), "Residents"),
            new("Check-outs today", (await residents.CountAsync(r => r.CheckoutDate == today)).ToString(), "Residents"),
            new("Rent collected", Money(rent), "Payments"),
            new("Overdue rent", Money(await Dues(propertyId).Where(d => d.DueDate < today).SumAsync(d => d.Balance)), "Payments"),
            new("Pending refunds", $"{await refunds.CountAsync()} ({Money(await refunds.SumAsync(r => r.Amount))})", "Settlements"),
            new("Expenses", Money(expenses), "Expenses"),
            new("Open maintenance requests", (await OpenComplaints(propertyId).CountAsync()).ToString(), "Maintenance"),
            new("Overdue staff tasks", overdue.ToString(), "Work"),
            new("Meals today (estimate)", string.Join(", ", Meals.Names.Select(name => $"{name} {meals.Where(m => m.Meal == name).Sum(m => m.Estimate)}")), "Food"),
            new("Low stock", (await stock.Counts(propertyId)).Low.ToString(), "Inventory"),
            new("Failed automations", failed.ToString(), "Automations")
        ];
        // Automations belong to the owner, so a manager's summary does not speak of them.
        return new(from, to, tenant.Role is "Manager" ? rows[..^1] : rows);
    }
}
