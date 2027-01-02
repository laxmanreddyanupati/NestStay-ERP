using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Files;
using NestStay.Api.Modules.Billing;
using NestStay.Api.Modules.Residents;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Insights;

public sealed record Figure(string Key, string Name, string Kind, decimal? Value, decimal? Before, string Meaning, bool Estimate = false);

// The owner's view across properties and time. Money comes from the finance reports and daily work from the operations reports,
// so a figure here is always the figure there. What this adds is occupancy by the day, and comparisons.
public sealed class BusinessAnalytics(NestStayDbContext db, FinanceReports finance, OperationsReports operations, MoveService moves)
{
    public static readonly string[] Sections = ["summary", "properties", "months", "ageing", "upcoming", "vacancies", "staff", "stock", "food", "maintenance", "satisfaction"];

    static decimal? Share(decimal part, decimal whole) => whole == 0 ? null : Math.Round(part * 100 / whole, 1);
    static decimal Cell(TableData table, object?[] row, string column) => row[Array.FindIndex(table.Columns, c => c.Key == column)] switch { decimal d => d, int n => n, _ => 0m };
    static decimal Total(TableData table, string column) => table.Rows.Sum(r => Cell(table, r, column));

    sealed record Stay(int PropertyId, DateOnly From, DateOnly? To);
    sealed record Beds(int PropertyId, int Count, DateOnly Since);

    // One bed for one day. A stay counts from the day someone moves in until the day before they leave, and never beyond today.
    static int Days(DateOnly from, DateOnly? until, DateOnly first, DateOnly last)
    {
        var (a, b) = (from > first ? from : first, until is { } end && end.AddDays(-1) < last ? end.AddDays(-1) : last);
        return Math.Max(0, b.DayNumber - a.DayNumber + 1);
    }

    async Task<(List<Beds> Beds, List<Stay> Stays)> Occupancy(int? property, CancellationToken ct)
    {
        var rooms = await db.Rooms.AsNoTracking().Where(r => !r.IsArchived && !r.Property!.IsArchived && (property == null || r.PropertyId == property)).Select(r => new { r.Id, r.PropertyId, r.Capacity, r.CreatedAt, First = db.Occupancies.Where(o => o.RoomId == r.Id).Min(o => (DateOnly?)o.FromDate) }).ToListAsync(ct);
        var ids = rooms.Select(r => r.Id).ToHashSet();
        var stays = (await (from o in db.Occupancies.AsNoTracking() join r in db.Rooms on o.RoomId equals r.Id where property == null || r.PropertyId == property select new { o.RoomId, r.PropertyId, o.FromDate, o.ToDate }).ToListAsync(ct)).Where(s => ids.Contains(s.RoomId)).Select(s => new Stay(s.PropertyId, s.FromDate, s.ToDate)).ToList();
        // A room counts from the day it was added, or from its first resident when older stays were brought in.
        return (rooms.Select(r => { var added = DateOnly.FromDateTime(r.CreatedAt.ToOffset(TimeSpan.FromMinutes(330)).DateTime); return new Beds(r.PropertyId, r.Capacity, r.First < added ? r.First.Value : added); }).ToList(), stays);
    }

    static (int Available, int Occupied) BedDays(List<Beds> beds, List<Stay> stays, DateOnly from, DateOnly to, int? property = null)
    {
        var last = to > Clock.Today ? Clock.Today : to;
        if (from > last) return (0, 0);
        return (beds.Where(b => property == null || b.PropertyId == property).Sum(b => b.Count * Days(b.Since, null, from, last)), stays.Where(s => property == null || s.PropertyId == property).Sum(s => Days(s.From, s.To, from, last)));
    }

    sealed record Period(DateOnly From, DateOnly To, int Available, int Occupied, decimal Revenue, decimal Collected, decimal Expenses, decimal Maintenance, decimal FoodCost, decimal Billed, decimal Paid, decimal? Rating, int Ratings, int Leads, int CheckedIn, double? StayDays, int StayCount, int AtStart, int Stayed);

    async Task<Period> Measure(DateOnly from, DateOnly to, int? property, List<Beds> beds, List<Stay> stays, CancellationToken ct)
    {
        var query = new ListQuery { From = from, To = to, PropertyId = property };
        var profit = await finance.Build("profit-loss", query, null, ct);
        var efficiency = await finance.Build("efficiency", query, null, ct);
        var repairs = await operations.Build("maintenance-property", query, ct);
        var food = await operations.Build("food-monthly", query, ct);
        var ratings = await operations.Build("satisfaction", query, ct);
        var collected = await db.Receipts.Where(r => r.ReceivedOn >= from && r.ReceivedOn <= to && (property == null || r.PropertyId == property)).SumAsync(r => (decimal?)r.Amount, ct) ?? 0m;
        var (start, end) = (Clock.StartOf(from), Clock.StartOf(to.AddDays(1)));
        var leads = await db.Records.Where(r => r.Module == "bookings" && r.CreatedAt >= start && r.CreatedAt < end && (property == null || r.PropertyId == property)).GroupBy(r => r.Status == "Checked in").Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        var people = db.Residents.AsNoTracking().Where(r => property == null || r.Room!.PropertyId == property);
        var left = await people.Where(r => r.CheckoutDate >= from && r.CheckoutDate <= to).Select(r => new { r.JoinedOn, r.CheckoutDate }).ToListAsync(ct);
        var (open, available) = (await people.Where(r => r.JoinedOn < from && (r.CheckoutDate == null || r.CheckoutDate >= from)).Select(r => r.CheckoutDate).ToListAsync(ct), BedDays(beds, stays, from, to));
        var count = (int)Total(ratings, "ratings");
        return new(from, to, available.Available, available.Occupied, Total(profit, "revenue"), collected, Total(profit, "expenses"), Total(repairs, "total"), Total(food, "cost"), Total(efficiency, "billed"), Total(efficiency, "paid"),
            count == 0 ? null : Math.Round(ratings.Rows.Sum(r => Cell(ratings, r, "avgStars") * Cell(ratings, r, "ratings")) / count, 1), count, leads.Sum(l => l.Count), leads.Where(l => l.Key).Sum(l => l.Count), left.Count == 0 ? null : left.Average(r => r.CheckoutDate!.Value.DayNumber - r.JoinedOn.DayNumber), left.Count, open.Count, open.Count(c => c == null || c > to));
    }

    // A full month of 30 days, so that periods of different lengths can be compared.
    static decimal? PerBed(decimal amount, int bedDays) => bedDays == 0 ? null : Math.Round(amount * 30 / bedDays, 2);

    static List<Figure> Figures(Period a, Period? b)
    {
        Figure F(string key, string name, string kind, Func<Period, decimal?> of, string meaning) => new(key, name, kind, of(a), b == null ? null : of(b), meaning);
        return
        [
            F("occupancy", "Bed utilization", "percent", p => Share(p.Occupied, p.Available), "Occupied bed-days divided by available bed-days, up to today. Beds in archived rooms are left out."),
            F("revenue", "Revenue earned", "money", p => p.Revenue, "Invoiced charges, damage paid from deposits and other income, less discounts and credit notes, on the day each was earned. Deposits are not revenue."),
            F("collected", "Cash collected", "money", p => p.Collected, "Money received from residents, less reversals, whichever month it was for. Deposits are not included."),
            F("expenses", "Expenses", "money", p => p.Expenses, "Recorded and approved expenses."),
            F("profit", "Profit", "money", p => p.Revenue - p.Expenses, "Revenue earned less expenses."),
            F("perAvailable", "Revenue per available bed", "money", p => PerBed(p.Revenue, p.Available), "Revenue earned for each available bed, for 30 days."),
            F("perOccupied", "Revenue per occupied bed", "money", p => PerBed(p.Revenue, p.Occupied), "Revenue earned for each occupied bed, for 30 days."),
            F("efficiency", "Rent collection", "percent", p => Share(p.Paid, p.Billed), "How much of the billing for these months has been paid by now."),
            F("maintenance", "Maintenance cost", "money", p => p.Maintenance, "Recorded repair and servicing expenses."),
            F("food", "Food cost per resident", "money", p => PerBed(p.FoodCost, p.Occupied), "Ingredient cost of the meals recorded, for each resident for 30 days."),
            F("satisfaction", "Resident rating", "rating", p => p.Rating, "The average of all ratings from 1 to 5 that residents gave."),
            F("conversion", "Booking conversion", "percent", p => Share(p.CheckedIn, p.Leads), "Of the enquiries received in the period, the share that has checked in by now."),
            F("stay", "Average stay", "days", p => p.StayDays is { } days ? (decimal)Math.Round(days, 0) : null, "For residents who left in the period, the days between joining and leaving."),
            F("retention", "Resident retention", "percent", p => Share(p.Stayed, p.AtStart), "Of the residents who were staying when the period began, the share still staying when it ended.")
        ];
    }

    static (DateOnly From, DateOnly To) Range(ListQuery query)
    {
        var to = query.To ?? Clock.Today;
        var from = query.From ?? new DateOnly(to.Year, to.Month, 1);
        if (from > to || to.DayNumber - from.DayNumber > 731) throw ApiException.Invalid("Choose a date range of up to two years.");
        return (from, to);
    }

    public async Task<object> Get(ListQuery query, string? compare, CancellationToken ct)
    {
        var (from, to) = Range(query);
        var property = query.PropertyId;
        if (property != null && !await db.Properties.AnyAsync(p => p.Id == property, ct)) throw ApiException.NotFound("Property not found.");
        var days = to.DayNumber - from.DayNumber + 1;
        (DateOnly From, DateOnly To)? earlier = compare switch
        {
            // A whole month is compared with the whole month before it.
            null or "" or "previous" => from.Day == 1 && to == from.AddMonths(1).AddDays(-1) ? (from.AddMonths(-1), from.AddDays(-1)) : (from.AddDays(-days), from.AddDays(-1)),
            "year" => (from.AddYears(-1), to.AddYears(-1)), "none" => null, _ => throw ApiException.Invalid("Compare with the previous period, last year or nothing.")
        };
        var (beds, stays) = await Occupancy(property, ct);
        var now = await Measure(from, to, property, beds, stays, ct);
        var before = earlier is { } e ? await Measure(e.From, e.To, property, beds, stays, ct) : null;
        var (ageing, upcoming, vacancies) = (await Ageing(property, ct), await finance.Build("expected", new ListQuery { PropertyId = property }, null, ct), await Vacancies(property, beds, ct));
        return new
        {
            from, to, compared = earlier is { } c ? new { from = c.From, to = c.To } : null, asOf = Clock.Today, figures = Figures(now, before), now = new { now.Available, now.Occupied, now.Ratings, now.Leads, now.StayCount, now.AtStart },
            deposits = Total(await finance.Build("deposits", new ListQuery { PropertyId = property }, null, ct), "held"), outstanding = ageing.Sum(a => a.Amount),
            months = await Months(from, to, property, beds, stays, ct), properties = await Properties(from, to, property, beds, stays, ct), ageing = ageing.Select(a => new { name = a.Name, amount = a.Amount }),
            upcoming = upcoming.Rows.Select(r => new { period = (string)r[0]!, billed = Cell(upcoming, r, "billed"), coming = Cell(upcoming, r, "coming"), total = Cell(upcoming, r, "total") }), vacancies
        };
    }

    async Task<List<(string Name, decimal Amount)>> Ageing(int? property, CancellationToken ct)
    {
        var table = await finance.Build("ageing", new ListQuery { PropertyId = property }, null, ct);
        return [.. table.Columns.Where(c => c.Kind == "money" && c.Key != "total").Select(c => (c.Title, Total(table, c.Key)))];
    }

    // At least six months, so that a short period still shows where it comes from.
    async Task<List<MonthRow>> Months(DateOnly from, DateOnly to, int? property, List<Beds> beds, List<Stay> stays, CancellationToken ct)
    {
        var (last, first) = (new DateOnly(to.Year, to.Month, 1), new DateOnly(from.Year, from.Month, 1));
        if (first > last.AddMonths(-5)) first = last.AddMonths(-5);
        var profit = await finance.Build("profit-loss", new ListQuery { From = first, To = to, PropertyId = property }, null, ct);
        var received = await db.Receipts.Where(r => r.ReceivedOn >= first && r.ReceivedOn <= to && (property == null || r.PropertyId == property)).GroupBy(r => new { r.ReceivedOn.Year, r.ReceivedOn.Month }).Select(g => new { g.Key.Year, g.Key.Month, Amount = g.Sum(r => r.Amount) }).ToListAsync(ct);
        var rows = new List<MonthRow>();
        for (var (m, i) = (first, 0); m <= last; (m, i) = (m.AddMonths(1), i + 1))
        {
            var end = m.AddMonths(1).AddDays(-1) is var full && full > to ? to : full;
            var (available, occupied) = BedDays(beds, stays, m, end);
            var repairs = Total(await operations.Build("maintenance-property", new ListQuery { From = m, To = end, PropertyId = property }, ct), "total");
            rows.Add(new(m.ToString("yyyy-MM"), Share(occupied, available), Cell(profit, profit.Rows[i], "revenue"), received.Where(r => r.Year == m.Year && r.Month == m.Month).Sum(r => r.Amount), Cell(profit, profit.Rows[i], "expenses"), Cell(profit, profit.Rows[i], "profit"), repairs, PerBed(Cell(profit, profit.Rows[i], "revenue"), available)));
        }
        return rows;
    }
    public sealed record MonthRow(string Month, decimal? Occupancy, decimal Revenue, decimal Collected, decimal Expenses, decimal Profit, decimal Maintenance, decimal? PerAvailable);
    public sealed record PropertyLine(int Id, string Name, int Beds, decimal? Occupancy, decimal Revenue, decimal Collected, decimal Expenses, decimal Profit, decimal? Margin, decimal? PerAvailable, decimal? PerOccupied);

    async Task<List<PropertyLine>> Properties(DateOnly from, DateOnly to, int? property, List<Beds> beds, List<Stay> stays, CancellationToken ct)
    {
        var table = await finance.Build("property-revenue", new ListQuery { From = from, To = to, PropertyId = property }, null, ct);
        // The same order as the report, which has one row for each.
        var names = await db.Properties.AsNoTracking().Where(p => property == null || p.Id == property).OrderBy(p => p.Name).Select(p => new { p.Id, p.Name, p.IsArchived }).ToListAsync(ct);
        return names.Zip(table.Rows, (p, row) =>
        {
            var (available, occupied) = BedDays(beds, stays, from, to, p.Id);
            var (revenue, spent) = (Cell(table, row, "revenue"), Cell(table, row, "expenses"));
            return (p.IsArchived, Line: new PropertyLine(p.Id, p.Name, beds.Where(b => b.PropertyId == p.Id).Sum(b => b.Count), Share(occupied, available), revenue, Cell(table, row, "collected"), spent, revenue - spent, Share(revenue - spent, revenue), PerBed(revenue, available), PerBed(revenue, occupied)));
        }).Where(x => !x.IsArchived || x.Line.Revenue != 0 || x.Line.Expenses != 0).Select(x => x.Line).OrderByDescending(l => l.Profit).ToList();
    }

    public sealed record VacancyWindow(int Days, int Confirmed, int Expected, int Free, decimal? Occupancy);
    // Estimates from notices given and dates residents mentioned. New bookings are not guessed.
    async Task<List<VacancyWindow>> Vacancies(int? property, List<Beds> beds, CancellationToken ct)
    {
        var (today, total) = (Clock.Today, beds.Sum(b => b.Count));
        var all = (await moves.Vacancies(property, 90, ct)).Where(v => v.Date >= today).ToList();
        var occupied = await db.Residents.CountAsync(r => r.Status == "Active" && r.RoomId != null && (property == null || r.Room!.PropertyId == property), ct);
        return [.. new[] { 30, 60, 90 }.Select(n => { var (sure, maybe) = (all.Count(v => v.Confirmed && v.Date <= today.AddDays(n)), all.Count(v => !v.Confirmed && v.Date <= today.AddDays(n))); return new VacancyWindow(n, sure, maybe, Math.Max(0, total - occupied + sure + maybe), Share(Math.Max(0, occupied - sure - maybe), total)); })];
    }

    // One section as a table, for a file.
    public async Task<TableData> Table(string section, ListQuery query, string? compare, CancellationToken ct)
    {
        var (from, to) = Range(query);
        switch (section)
        {
            case "staff": return await operations.Build("staff-tasks", query, ct);
            case "stock": return await operations.Build("stock-use", query, ct);
            case "food": return await operations.Build("food-monthly", query, ct);
            case "maintenance": return await operations.Build("maintenance-property", query, ct);
            case "satisfaction": return await operations.Build("satisfaction", query, ct);
            case "ageing": return await finance.Build("ageing", query, null, ct);
            case "upcoming": var due = await finance.Build("expected", query, null, ct); return due with { Title = "Expected rent (estimate)" };
        }
        var (beds, stays) = await Occupancy(query.PropertyId, ct);
        var name = query.PropertyId == null ? "All properties" : await db.Properties.Where(p => p.Id == query.PropertyId).Select(p => p.Name).SingleOrDefaultAsync(ct) ?? throw ApiException.NotFound("Property not found.");
        var dates = $"{name}, {from:dd MMM yyyy} to {to:dd MMM yyyy}";
        TableColumn M(string key, string title) => new(key, title, "money");
        switch (section)
        {
            case "summary":
                dynamic all = await Get(query, compare, ct);
                static string Show(Figure f, decimal? v) => v is not { } x ? "-" : f.Kind switch { "money" => Pdf.Amount(x), "percent" => $"{x:0.#}%", "days" => $"{x:0} days", _ => $"{x:0.#}" };
                return new("Business analytics", dates, [new("figure", "Figure"), new("now", "This period"), new("before", "Compared period"), new("meaning", "How it is worked out")], [.. ((List<Figure>)all.figures).Select(f => new object?[] { f.Name, Show(f, f.Value), Show(f, f.Before), f.Meaning })]);
            case "months":
                return new("Monthly trends", dates, [new("month", "Month"), new("occupancy", "Bed utilization", "percent"), M("revenue", "Revenue earned"), M("collected", "Cash collected"), M("expenses", "Expenses"), M("profit", "Profit"), M("maintenance", "Maintenance")], [.. (await Months(from, to, query.PropertyId, beds, stays, ct)).Select(m => new object?[] { m.Month, m.Occupancy, m.Revenue, m.Collected, m.Expenses, m.Profit, m.Maintenance })]);
            case "properties":
                return new("Property comparison", dates, [new("property", "Property"), new("beds", "Beds", "number"), new("occupancy", "Bed utilization", "percent"), M("revenue", "Revenue earned"), M("collected", "Cash collected"), M("expenses", "Expenses"), M("profit", "Profit"), new("margin", "Margin", "percent"), M("perAvailable", "Per available bed"), M("perOccupied", "Per occupied bed")],
                    [.. (await Properties(from, to, query.PropertyId, beds, stays, ct)).Select(p => new object?[] { p.Name, p.Beds, p.Occupancy, p.Revenue, p.Collected, p.Expenses, p.Profit, p.Margin, p.PerAvailable, p.PerOccupied })]);
            case "vacancies":
                return new("Expected vacancies (estimate)", $"{name}, as of {Clock.Today:dd MMM yyyy}", [new("days", "Within days", "number"), new("confirmed", "Confirmed", "number"), new("expected", "Expected", "number"), new("free", "Free beds", "number"), new("occupancy", "Bed utilization", "percent")], [.. (await Vacancies(query.PropertyId, beds, ct)).Select(v => new object?[] { v.Days, v.Confirmed, v.Expected, v.Free, v.Occupancy })]);
            default: throw ApiException.NotFound("Choose a section.");
        }
    }

    // For the monthly message to the owners.
    public async Task<string> Brief(DateOnly from, DateOnly to, CancellationToken ct)
    {
        var (beds, stays) = await Occupancy(null, ct);
        var (now, before) = (await Measure(from, to, null, beds, stays, ct), await Measure(from.AddMonths(-1), from.AddDays(-1), null, beds, stays, ct));
        static string Change(decimal? a, decimal? b, string unit) => a == null ? "no data" : $"{(unit == "%" ? $"{a:0.#}%" : $"INR {a:N2}")}{(b == null ? "" : $" ({(a >= b ? "+" : "")}{(unit == "%" ? $"{a - b:0.#} points" : $"{a - b:N2}")})")}";
        return $"{from:MMMM yyyy}, with the change from the month before. Bed utilization {Change(Share(now.Occupied, now.Available), Share(before.Occupied, before.Available), "%")}. Revenue earned {Change(now.Revenue, before.Revenue, "")}. Cash collected {Change(now.Collected, before.Collected, "")}. Expenses {Change(now.Expenses, before.Expenses, "")}. Profit {Change(now.Revenue - now.Expenses, before.Revenue - before.Expenses, "")}.";
    }
}
