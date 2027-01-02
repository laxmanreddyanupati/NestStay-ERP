using System.Globalization;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Files;
using NestStay.Api.Modules.Billing;
using NestStay.Api.Modules.Operations;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Insights;

// Every figure is counted from stored records when the report is opened. Costs come from the finance books, so they match the financial reports.
public sealed class OperationsReports(NestStayDbContext db, StockService stock)
{
    public static readonly ReportInfo[] Catalog =
    [
        new("complaint-times", "Complaint resolution time", "How long each kind of problem takes, and how often it is solved on time."),
        new("complaints-open", "Open and overdue complaints", "Every complaint that is not solved yet.", Dated: false),
        new("maintenance-property", "Maintenance cost by property", "Recorded repair and servicing expenses."),
        new("maintenance-room", "Maintenance cost by room", "Complaints and recorded costs for each room."),
        new("failing-assets", "Frequently failing assets", "Complaints, repairs and repair costs for each asset."),
        new("staff-tasks", "Staff performance", "Tasks given to each person, and how many were done on time."),
        new("staff-attendance", "Staff attendance", "Days present, absent and on leave."),
        new("housekeeping", "Housekeeping completion", "Planned, completed and missed cleaning by property."),
        new("laundry", "Laundry", "Requests, pieces, charges and problems."),
        new("food", "Food consumption", "Meals made and eaten each day, and the cost of each serving."),
        new("food-monthly", "Food cost per resident", "Ingredient cost, food purchases and cost per resident by month."),
        new("food-waste", "Food wastage", "Food thrown away, by day and meal."),
        new("stock-use", "Inventory consumption", "What was bought, used and lost of each item."),
        new("stock-low", "Low stock", "Items below the level you want to keep.", Dated: false),
        new("vendors", "Vendor expenses", "Work, bills, payments and balances for each vendor."),
        new("visitors", "Visitor activity", "Visits by day, including refused and late ones."),
        new("satisfaction", "Resident satisfaction", "Ratings given by residents for each service.")
    ];

    static TableColumn Text(string key, string title) => new(key, title);
    static TableColumn Money(string key, string title) => new(key, title, "money");
    static TableColumn Number(string key, string title) => new(key, title, "number");
    static TableColumn Rate(string key, string title) => new(key, title, "percent");
    static decimal Percent(decimal part, decimal whole) => whole == 0 ? 0 : Math.Round(part * 100 / whole, 1);
    static decimal? Average(IEnumerable<double> values) { var list = values.ToList(); return list.Count == 0 ? null : (decimal)Math.Round(list.Average(), 1); }

    sealed record Scope(DateOnly From, DateOnly To, int? Property, CancellationToken Stop) { public DateTimeOffset Start => Clock.StartOf(From); public DateTimeOffset End => Clock.StartOf(To.AddDays(1)); }

    public async Task<TableData> Build(string key, ListQuery query, CancellationToken cancellationToken)
    {
        var info = Catalog.SingleOrDefault(r => r.Key == key) ?? throw ApiException.NotFound("Report not found.");
        var today = Clock.Today;
        var (from, to) = (query.From ?? new DateOnly(today.Year, today.Month, 1), query.To ?? today);
        if (info.Dated && (from > to || to.DayNumber - from.DayNumber > 1100)) throw ApiException.Invalid("Choose a date range of up to three years.");
        var name = query.PropertyId == null ? "All properties" : await db.Properties.Where(p => p.Id == query.PropertyId).Select(p => p.Name).SingleOrDefaultAsync(cancellationToken) ?? throw ApiException.NotFound("Property not found.");
        var s = new Scope(from, to, query.PropertyId, cancellationToken);
        var (columns, found) = key switch
        {
            "complaint-times" => await Times(s), "complaints-open" => await Open(s), "maintenance-property" => await ByProperty(s), "maintenance-room" => await ByRoom(s), "failing-assets" => await Failing(s), "staff-tasks" => await Staff(s), "staff-attendance" => await Attendance(s),
            "housekeeping" => await Cleaning(s), "laundry" => await Laundry(s), "food" => await Food(s), "food-monthly" => await FoodMonths(s), "food-waste" => await Waste(s), "stock-use" => await StockUse(s), "stock-low" => await StockLow(s), "vendors" => await Vendors(s), "visitors" => await Visitors(s), _ => await Ratings(s)
        };
        var rows = found.ToList();
        if (query.Term is { } term) rows = rows.Where(r => r.Any(v => v is string t && t.Contains(term, StringComparison.OrdinalIgnoreCase))).ToList();
        // Only amounts and counts add up. An average or a rate of a total is something else.
        var totals = rows.Count == 0 || columns.All(c => c.Kind is not ("money" or "number")) ? null : columns.Select((c, i) => i == 0 ? "Total" : c.Kind is "money" or "number" && !c.Key.StartsWith("avg") ? rows.Sum(r => r[i] switch { decimal d => d, int n => n, _ => 0m }) : (object?)null).ToArray();
        return new(info.Title, $"{name}, {(info.Dated ? $"{from:dd MMM yyyy} to {to:dd MMM yyyy}" : $"as of {today:dd MMM yyyy}")}", columns, rows, totals);
    }

    // ---- Maintenance ----

    IQueryable<OperationalRecord> Records(string module, int? property) => db.Records.AsNoTracking().Where(r => r.Module == module && r.Status != "Archived" && (property == null || r.PropertyId == property));
    async Task<Dictionary<int, string>> Names(CancellationToken stop) => await db.Properties.AsNoTracking().ToDictionaryAsync(p => p.Id, p => p.Name, stop);

    async Task<(TableColumn[], IEnumerable<object?[]>)> Times(Scope s)
    {
        var rows = await (from t in db.MaintenanceTickets.AsNoTracking() join r in Records("complaints", s.Property) on t.RecordId equals r.Id where t.CreatedAt >= s.Start && t.CreatedAt < s.End select new { t.Category, t.CreatedAt, t.ResolvedAt, t.DueAt, t.ReopenedCount }).ToListAsync(s.Stop);
        return ([Text("category", "Category"), Number("received", "Received"), Number("resolved", "Resolved"), new("avgHours", "Average hours", "number"), Rate("onTime", "On time"), Number("reopened", "Reopened")],
            rows.GroupBy(r => r.Category == "" ? "Not given" : r.Category).OrderByDescending(g => g.Count()).Select(g => { var done = g.Where(r => r.ResolvedAt != null).ToList(); return new object?[] { g.Key, g.Count(), done.Count, Average(done.Select(r => (r.ResolvedAt!.Value - r.CreatedAt).TotalHours)), done.Count == 0 ? null : Percent(done.Count(r => r.ResolvedAt <= r.DueAt), done.Count), g.Count(r => r.ReopenedCount > 0) }; }));
    }

    async Task<(TableColumn[], IEnumerable<object?[]>)> Open(Scope s)
    {
        var rows = await (from t in db.MaintenanceTickets.AsNoTracking() join r in Records("complaints", s.Property) on t.RecordId equals r.Id where !MaintenanceService.Done.Contains(r.Status) orderby t.DueAt select new { r.Id, r.DataJson, r.PropertyId, r.Status, t.AssigneeName, t.CreatedAt, t.DueAt, Room = db.Rooms.Where(x => x.Id == t.RoomId).Select(x => x.Number).FirstOrDefault() }).Take(Paging.ExportLimit).ToListAsync(s.Stop);
        var (names, now) = (await Names(s.Stop), DateTimeOffset.UtcNow);
        return ([Text("request", "Request"), Text("subject", "Problem"), Text("property", "Property"), Text("room", "Room"), Text("priority", "Priority"), Text("status", "Status"), Text("assignee", "Assigned to"), new("age", "Days open", "days"), Text("late", "Overdue")],
            rows.Select(r => { var d = RecordService.Read(r.DataJson); return new object?[] { $"#{r.Id}", d.GetValueOrDefault("subject", ""), names.GetValueOrDefault(r.PropertyId ?? 0, ""), r.Room ?? "", d.GetValueOrDefault("priority", ""), r.Status, r.AssigneeName == "" ? "Nobody" : r.AssigneeName, (int)(now - r.CreatedAt).TotalDays, r.DueAt < now ? "Yes" : "No" }; }));
    }

    sealed class Spent { public int? PropertyId { get; init; } public string Source { get; init; } = ""; public int? SourceId { get; init; } public string Category { get; init; } = ""; public decimal Amount { get; init; } public DateOnly On { get; init; } }
    static readonly string[] RepairSources = ["complaints", "servicing", "asset"], RepairCategories = ["Maintenance", "Preventive maintenance", "Repairs"];
    IQueryable<Spent> Costs(Scope s) => from b in db.BookEntries.AsNoTracking() join r in db.Records on b.RecordId equals r.Id where b.Direction == "Expense" && r.Status == "Recorded" && r.RecordDate >= s.From && r.RecordDate <= s.To && (s.Property == null || r.PropertyId == s.Property)
        select new Spent { PropertyId = r.PropertyId, Source = b.Source, SourceId = b.SourceId, Category = b.Category, Amount = b.Amount, On = r.RecordDate };

    async Task<(TableColumn[], IEnumerable<object?[]>)> ByProperty(Scope s)
    {
        var spent = await Costs(s).Where(c => RepairSources.Contains(c.Source) || RepairCategories.Contains(c.Category)).ToListAsync(s.Stop);
        var complaints = await (from t in db.MaintenanceTickets join r in Records("complaints", s.Property) on t.RecordId equals r.Id where t.CreatedAt >= s.Start && t.CreatedAt < s.End group r by r.PropertyId into g select new { g.Key, Count = g.Count() }).ToListAsync(s.Stop);
        decimal Of(IEnumerable<Spent> rows, string source) => rows.Where(c => c.Source == source).Sum(c => c.Amount);
        return ([Text("property", "Property"), Number("complaints", "Complaints"), Money("repairs", "Complaint repairs"), Money("servicing", "Servicing"), Money("assets", "Asset repairs"), Money("other", "Vendors and other"), Money("total", "Total")],
            (await Names(s.Stop)).Where(p => s.Property == null || p.Key == s.Property).OrderBy(p => p.Value).Select(p => { var own = spent.Where(c => c.PropertyId == p.Key).ToList(); return new object?[] { p.Value, complaints.Where(c => c.Key == p.Key).Sum(c => c.Count), Of(own, "complaints"), Of(own, "servicing"), Of(own, "asset"), own.Where(c => !RepairSources.Contains(c.Source)).Sum(c => c.Amount), own.Sum(c => c.Amount) }; }));
    }

    async Task<(TableColumn[], IEnumerable<object?[]>)> ByRoom(Scope s)
    {
        var tickets = await (from t in db.MaintenanceTickets.AsNoTracking() join r in Records("complaints", s.Property) on t.RecordId equals r.Id where t.RoomId != null select new { t.RecordId, t.RoomId, t.CreatedAt }).ToListAsync(s.Stop);
        var works = await (from w in db.WorkItems.AsNoTracking() join r in Records("servicing", s.Property) on w.RecordId equals r.Id select new { w.RecordId, RoomId = w.RoomId ?? db.Assets.Where(a => a.Id == w.AssetId).Select(a => a.RoomId).FirstOrDefault() }).ToListAsync(s.Stop);
        var assets = await db.Assets.AsNoTracking().Where(a => a.RoomId != null).ToDictionaryAsync(a => a.Id, a => a.RoomId, s.Stop);
        var spent = await Costs(s).Where(c => RepairSources.Contains(c.Source)).ToListAsync(s.Stop);
        var (ofTicket, ofWork) = (tickets.ToDictionary(t => t.RecordId, t => t.RoomId), works.ToDictionary(w => w.RecordId, w => w.RoomId));
        int? RoomOf(Spent c) => c.SourceId is not { } id ? null : c.Source switch { "complaints" => ofTicket.GetValueOrDefault(id), "servicing" => ofWork.GetValueOrDefault(id), _ => assets.GetValueOrDefault(id) };
        var costs = spent.Select(c => (Room: RoomOf(c), c.Amount)).Where(c => c.Room != null).ToLookup(c => c.Room!.Value, c => c.Amount);
        var counts = tickets.Where(t => t.CreatedAt >= s.Start && t.CreatedAt < s.End).ToLookup(t => t.RoomId!.Value);
        var rooms = await db.Rooms.AsNoTracking().Where(r => s.Property == null || r.PropertyId == s.Property).Select(r => new { r.Id, r.Number, Property = r.Property!.Name }).ToListAsync(s.Stop);
        return ([Text("room", "Room"), Text("property", "Property"), Number("complaints", "Complaints"), Money("cost", "Cost")],
            rows(rooms.Select(r => new object?[] { r.Number, r.Property, counts[r.Id].Count(), costs[r.Id].Sum() })));
        static IEnumerable<object?[]> rows(IEnumerable<object?[]> all) => all.Where(r => (int)r[2]! > 0 || (decimal)r[3]! > 0).OrderByDescending(r => (decimal)r[3]!).ThenByDescending(r => (int)r[2]!);
    }

    async Task<(TableColumn[], IEnumerable<object?[]>)> Failing(Scope s)
    {
        var assets = await db.Assets.AsNoTracking().Where(a => s.Property == null || a.PropertyId == s.Property).Select(a => new
        {
            a.Id, a.Code, a.Name, a.Category, a.PropertyId, a.Status, Complaints = db.MaintenanceTickets.Count(t => t.AssetId == a.Id && t.CreatedAt >= s.Start && t.CreatedAt < s.End), Repairs = db.AssetEvents.Count(e => e.AssetId == a.Id && (e.Kind == "Repair" || e.Kind == "Damage") && e.CreatedAt >= s.Start && e.CreatedAt < s.End)
        }).Where(a => a.Complaints > 0 || a.Repairs > 0).ToListAsync(s.Stop);
        var ids = assets.Select(a => a.Id).ToList();
        var ofTicket = await db.MaintenanceTickets.Where(t => t.AssetId != null && ids.Contains(t.AssetId.Value)).ToDictionaryAsync(t => t.RecordId, t => t.AssetId!.Value, s.Stop);
        var costs = (await Costs(s).Where(c => c.Source == "asset" || c.Source == "complaints").ToListAsync(s.Stop)).Select(c => (Asset: c.Source == "asset" ? c.SourceId ?? 0 : ofTicket.GetValueOrDefault(c.SourceId ?? 0), c.Amount)).ToLookup(c => c.Asset, c => c.Amount);
        var names = await Names(s.Stop);
        return ([Text("code", "Asset"), Text("name", "Name"), Text("category", "Category"), Text("property", "Property"), Number("complaints", "Complaints"), Number("repairs", "Repairs and damage"), Money("cost", "Repair cost"), Text("status", "Status")],
            assets.OrderByDescending(a => a.Complaints + a.Repairs).ThenBy(a => a.Code).Select(a => new object?[] { a.Code, a.Name, a.Category, names.GetValueOrDefault(a.PropertyId, ""), a.Complaints, a.Repairs, costs[a.Id].Sum(), a.Status }));
    }

    // ---- Staff ----

    async Task<(TableColumn[], IEnumerable<object?[]>)> Staff(Scope s)
    {
        var work = await (from w in db.WorkItems.AsNoTracking() join r in db.Records on w.RecordId equals r.Id where w.AssigneeName != "" && r.Status != "Archived" && r.Status != "Cancelled" && w.DueAt >= s.Start && w.DueAt < s.End && (s.Property == null || r.PropertyId == s.Property)
                          select new { w.AssigneeName, w.DueAt, Done = w.CompletedAt, Hours = w.AssignedAt, w.Rating }).ToListAsync(s.Stop);
        var tickets = await (from t in db.MaintenanceTickets.AsNoTracking() join r in Records("complaints", s.Property) on t.RecordId equals r.Id where t.AssigneeName != "" && t.DueAt >= s.Start && t.DueAt < s.End select new { t.AssigneeName, t.DueAt, Done = t.ResolvedAt, Hours = t.AssignedAt, t.Rating }).ToListAsync(s.Stop);
        var now = DateTimeOffset.UtcNow;
        return ([Text("name", "Name"), Number("given", "Tasks"), Number("done", "Completed"), Number("late", "Overdue now"), Rate("rate", "Completed"), Rate("onTime", "On time"), new("avgHours", "Average hours", "number"), new("avgRating", "Average rating", "number")],
            work.Concat(tickets).GroupBy(x => x.AssigneeName).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).Select(g =>
            {
                var done = g.Where(x => x.Done != null).ToList();
                return new object?[] { g.Key, g.Count(), done.Count, g.Count(x => x.Done == null && x.DueAt < now), Percent(done.Count, g.Count()), done.Count == 0 ? null : Percent(done.Count(x => x.Done <= x.DueAt), done.Count), Average(done.Where(x => x.Hours != null && x.Done > x.Hours).Select(x => (x.Done!.Value - x.Hours!.Value).TotalHours)), Average(g.Where(x => x.Rating != null).Select(x => (double)x.Rating!)) };
            }));
    }

    async Task<(TableColumn[], IEnumerable<object?[]>)> Attendance(Scope s)
    {
        var people = await Records("staff", s.Property).Select(r => new { r.Id, r.DataJson, r.PropertyId }).ToListAsync(s.Stop);
        var ids = people.Select(p => p.Id).ToList();
        var marks = (await db.StaffAttendance.AsNoTracking().Where(a => ids.Contains(a.StaffId) && a.Date >= s.From && a.Date <= s.To).Select(a => new { a.StaffId, a.Status, a.InAt, a.OutAt }).ToListAsync(s.Stop)).ToLookup(a => a.StaffId);
        var names = await Names(s.Stop);
        return ([Text("name", "Name"), Text("role", "Designation"), Text("property", "Property"), Number("present", "Present"), Number("half", "Half days"), Number("absent", "Absent"), Number("leave", "On leave"), new("avgHours", "Average hours", "number")],
            people.Where(p => marks[p.Id].Any()).Select(p => { var (d, own) = (RecordService.Read(p.DataJson), marks[p.Id].ToList()); int Of(string status) => own.Count(a => a.Status == status); return new object?[] { d.GetValueOrDefault("name", ""), d.GetValueOrDefault("role", ""), names.GetValueOrDefault(p.PropertyId ?? 0, ""), Of("Present"), Of("Half day"), Of("Absent"), Of("Leave"), Average(own.Where(a => a.OutAt > a.InAt).Select(a => (a.OutAt!.Value - a.InAt!.Value).TotalHours)) }; }).OrderBy(r => (string)r[0]!));
    }

    // ---- Services ----

    async Task<(TableColumn[], IEnumerable<object?[]>)> Cleaning(Scope s)
    {
        var rows = await (from r in Records("housekeeping", s.Property) join w in db.WorkItems on r.Id equals w.RecordId into works from w in works.DefaultIfEmpty() where r.RecordDate >= s.From && r.RecordDate <= s.To && r.Status != "Cancelled" select new { r.PropertyId, r.Status, Done = w == null ? null : w.CompletedAt, Due = w == null ? (DateTimeOffset?)null : w.DueAt, Rating = w == null ? null : w.Rating }).ToListAsync(s.Stop);
        var (names, now) = (await Names(s.Stop), DateTimeOffset.UtcNow);
        return ([Text("property", "Property"), Number("planned", "Planned"), Number("done", "Completed"), Number("missed", "Missed"), Rate("rate", "Completed"), Rate("onTime", "On time"), new("avgRating", "Average rating", "number")],
            rows.GroupBy(r => r.PropertyId).Select(g => { var done = g.Where(r => r.Status is "Completed" or WorkService.Waiting).ToList(); return new object?[] { names.GetValueOrDefault(g.Key ?? 0, "Workspace"), g.Count(), done.Count, g.Count(r => r.Status is not ("Completed" or WorkService.Waiting) && r.Due < now), Percent(done.Count, g.Count()), done.Count == 0 ? null : Percent(done.Count(r => r.Done <= r.Due), done.Count), Average(g.Where(r => r.Rating != null).Select(r => (double)r.Rating!)) }; }).OrderBy(r => (string)r[0]!));
    }

    async Task<(TableColumn[], IEnumerable<object?[]>)> Laundry(Scope s)
    {
        var rows = await (from r in Records("laundry", s.Property) join l in db.LaundryOrders on r.Id equals l.RecordId into orders from l in orders.DefaultIfEmpty() where r.RecordDate >= s.From && r.RecordDate <= s.To && r.Status != "Cancelled"
                          select new { r.PropertyId, r.Status, Pieces = l == null ? 0 : l.Pieces, Charge = l == null ? 0 : l.Charge, Problem = l == null ? "" : l.Problem }).ToListAsync(s.Stop);
        var names = await Names(s.Stop);
        return ([Text("property", "Property"), Number("requests", "Requests"), Number("delivered", "Delivered"), Number("pieces", "Pieces"), Money("charge", "Charges"), Number("damaged", "Damaged"), Number("missing", "Missing")],
            rows.GroupBy(r => r.PropertyId).Select(g => new object?[] { names.GetValueOrDefault(g.Key ?? 0, "Workspace"), g.Count(), g.Count(r => r.Status == "Delivered"), g.Sum(r => r.Pieces), g.Sum(r => r.Charge), g.Count(r => r.Problem == "Damaged"), g.Count(r => r.Problem == "Missing") }).OrderBy(r => (string)r[0]!));
    }

    sealed class Cooked { public int PropertyId { get; init; } public DateOnly Date { get; init; } public string Meal { get; init; } = ""; public int Expected { get; init; } public int Prepared { get; init; } public decimal Cost { get; init; } public decimal Wasted { get; init; } public string Note { get; init; } = ""; public int Served { get; init; } }
    async Task<List<Cooked>> Served(Scope s)
    {
        var made = await db.MealServices.AsNoTracking().Where(m => m.Date >= s.From && m.Date <= s.To && (s.Property == null || m.PropertyId == s.Property)).ToListAsync(s.Stop);
        // A resident's guests eat when the resident does.
        var served = (await db.MealChoices.AsNoTracking().Where(c => c.ServedAt != null && c.Date >= s.From && c.Date <= s.To && (s.Property == null || c.PropertyId == s.Property)).GroupBy(c => new { c.PropertyId, c.Date, c.Meal }).Select(g => new { g.Key.PropertyId, g.Key.Date, g.Key.Meal, Count = g.Sum(c => 1 + c.Guests) }).ToListAsync(s.Stop)).ToDictionary(x => (x.PropertyId, x.Date, x.Meal), x => x.Count);
        var rows = made.Select(m => new Cooked { PropertyId = m.PropertyId, Date = m.Date, Meal = m.Meal, Expected = m.Expected, Prepared = m.Prepared, Cost = m.IngredientCost, Wasted = m.WastedKg, Note = m.WasteNote, Served = served.GetValueOrDefault((m.PropertyId, m.Date, m.Meal)) }).ToList();
        var known = rows.Select(r => (r.PropertyId, r.Date, r.Meal)).ToHashSet();
        return [.. rows, .. served.Where(x => !known.Contains(x.Key)).Select(x => new Cooked { PropertyId = x.Key.PropertyId, Date = x.Key.Date, Meal = x.Key.Meal, Served = x.Value })];
    }

    async Task<(TableColumn[], IEnumerable<object?[]>)> Food(Scope s) => ([new("date", "Day", "date"), Text("meal", "Meal"), Number("expected", "Estimated"), Number("prepared", "Prepared"), Number("served", "Attended"), Money("cost", "Ingredient cost"), new("perServing", "Cost per serving", "rate")],
        (await Served(s)).GroupBy(m => (m.Date, m.Meal)).OrderBy(g => g.Key.Date).ThenBy(g => Array.IndexOf(Meals.Names, g.Key.Meal)).Select(g => { var (prepared, cost) = (g.Sum(m => m.Prepared), g.Sum(m => m.Cost)); return new object?[] { g.Key.Date, g.Key.Meal, g.Sum(m => m.Expected), prepared, g.Sum(m => m.Served), cost, prepared == 0 ? null : Math.Round(cost / prepared, 2) }; }));

    async Task<(TableColumn[], IEnumerable<object?[]>)> FoodMonths(Scope s)
    {
        var meals = await Served(s);
        var bought = await db.StockMovements.AsNoTracking().Where(m => m.Kind == "Purchase" && m.OccurredOn >= s.From && m.OccurredOn <= s.To && (s.Property == null || m.PropertyId == s.Property) && db.StockItems.Any(i => i.Id == m.ItemId && i.Category == "Food")).GroupBy(m => new { m.OccurredOn.Year, m.OccurredOn.Month }).Select(g => new { g.Key.Year, g.Key.Month, Value = g.Sum(m => m.Value) }).ToListAsync(s.Stop);
        var stays = await db.Residents.AsNoTracking().Where(r => r.JoinedOn <= s.To && (r.CheckoutDate == null || r.CheckoutDate >= s.From) && (s.Property == null || r.Room!.PropertyId == s.Property)).Select(r => new { r.JoinedOn, r.CheckoutDate }).ToListAsync(s.Stop);
        var rows = new List<object?[]>();
        for (var month = new DateOnly(s.From.Year, s.From.Month, 1); month <= s.To; month = month.AddMonths(1))
        {
            var own = meals.Where(m => m.Date.Year == month.Year && m.Date.Month == month.Month).ToList();
            var next = month.AddMonths(1);
            var residents = stays.Count(r => r.JoinedOn < next && (r.CheckoutDate == null || r.CheckoutDate >= month));
            var cost = own.Sum(m => m.Cost);
            rows.Add([month.ToString("MMMM yyyy", CultureInfo.InvariantCulture), residents, own.Sum(m => m.Prepared), own.Sum(m => m.Served), cost, bought.Where(b => b.Year == month.Year && b.Month == month.Month).Sum(b => b.Value), residents == 0 ? null : Math.Round(cost / residents, 2)]);
        }
        return ([Text("month", "Month"), new("avgResidents", "Residents", "number"), Number("prepared", "Meals prepared"), Number("served", "Meals attended"), Money("cost", "Ingredient cost"), Money("bought", "Food purchases"), new("perResident", "Cost per resident", "rate")], rows);
    }

    async Task<(TableColumn[], IEnumerable<object?[]>)> Waste(Scope s)
    {
        var names = await Names(s.Stop);
        return ([new("date", "Day", "date"), Text("meal", "Meal"), Text("property", "Property"), Number("prepared", "Prepared"), Number("kg", "Wasted, kg"), Text("note", "Note")],
            (await Served(s)).Where(m => m.Wasted > 0).OrderBy(m => m.Date).Select(m => new object?[] { m.Date, m.Meal, names.GetValueOrDefault(m.PropertyId, ""), m.Prepared, m.Wasted, m.Note }));
    }

    // ---- Stock, vendors, visitors, ratings ----

    async Task<(TableColumn[], IEnumerable<object?[]>)> StockUse(Scope s)
    {
        var rows = await db.StockMovements.AsNoTracking().Where(m => m.OccurredOn >= s.From && m.OccurredOn <= s.To && (s.Property == null || m.PropertyId == s.Property)).GroupBy(m => new { m.ItemId, m.Kind }).Select(g => new { g.Key.ItemId, g.Key.Kind, Quantity = g.Sum(m => m.Quantity), Value = g.Sum(m => m.Value) }).ToListAsync(s.Stop);
        var items = await db.StockItems.AsNoTracking().ToDictionaryAsync(i => i.Id, s.Stop);
        return ([Text("item", "Item"), Text("category", "Category"), Text("unit", "Unit"), new("avgBought", "Bought", "number"), new("avgUsed", "Used", "number"), new("avgLost", "Damaged or expired", "number"), Money("spent", "Purchases"), Money("value", "Value used"), Money("lost", "Value lost")],
            rows.GroupBy(r => r.ItemId).Where(g => items.ContainsKey(g.Key)).OrderBy(g => items[g.Key].Name).Select(g =>
            {
                decimal Q(params string[] kinds) => Math.Abs(g.Where(r => kinds.Contains(r.Kind)).Sum(r => r.Quantity));
                decimal V(params string[] kinds) => Math.Abs(g.Where(r => kinds.Contains(r.Kind)).Sum(r => r.Value));
                return new object?[] { items[g.Key].Name, items[g.Key].Category, items[g.Key].Unit, Q("Purchase"), Q("Used"), Q("Damaged", "Expired"), V("Purchase"), V("Used"), V("Damaged", "Expired") };
            }));
    }

    async Task<(TableColumn[], IEnumerable<object?[]>)> StockLow(Scope s) => ([Text("item", "Item"), Text("category", "Category"), Text("property", "Property"), Text("unit", "Unit"), new("avgLeft", "In stock", "number"), new("avgMinimum", "Minimum", "number"), new("avgShort", "To buy", "number")],
        (await stock.Low(s.Property, s.Stop)).Select(r => new object?[] { r.Name, r.Category, r.Property, r.Unit, r.Quantity, r.Minimum, r.Minimum - r.Quantity }));

    async Task<(TableColumn[], IEnumerable<object?[]>)> Vendors(Scope s)
    {
        var orders = await db.WorkOrders.AsNoTracking().Where(w => w.IssuedOn >= s.From && w.IssuedOn <= s.To && w.Status != "Cancelled" && (s.Property == null || w.PropertyId == s.Property)).Select(w => new { w.VendorId, w.VendorName, w.Status, w.Rating }).ToListAsync(s.Stop);
        var bills = await db.VendorBills.AsNoTracking().Where(b => b.Status == "Approved" && b.BilledOn <= s.To && (s.Property == null || b.PropertyId == s.Property)).Select(b => new { b.VendorId, b.VendorName, b.BilledOn, b.Amount, Payments = (from p in db.VendorPayments join r in db.Records on p.ExpenseId equals r.Id where p.BillId == b.Id && r.Status == "Recorded" && p.PaidOn <= s.To select new { p.Amount, p.PaidOn }).ToList() }).ToListAsync(s.Stop);
        var names = orders.Select(o => (o.VendorId, o.VendorName)).Concat(bills.Select(b => (b.VendorId, b.VendorName))).GroupBy(x => x.VendorId).ToDictionary(g => g.Key, g => g.Last().VendorName);
        return ([Text("vendor", "Vendor"), Number("orders", "Work orders"), Number("done", "Completed"), new("avgRating", "Average rating", "number"), Money("billed", "Billed"), Money("paid", "Paid"), Money("balance", "Outstanding")],
            names.OrderBy(n => n.Value).Select(n => { var (o, b) = (orders.Where(x => x.VendorId == n.Key).ToList(), bills.Where(x => x.VendorId == n.Key).ToList()); return new object?[] { n.Value, o.Count, o.Count(x => x.Status == "Completed"), Average(o.Where(x => x.Rating != null).Select(x => (double)x.Rating!)), b.Where(x => x.BilledOn >= s.From).Sum(x => x.Amount), b.SelectMany(x => x.Payments).Where(p => p.PaidOn >= s.From).Sum(p => p.Amount), b.Sum(x => x.Amount - x.Payments.Sum(p => p.Amount)) }; }));
    }

    async Task<(TableColumn[], IEnumerable<object?[]>)> Visitors(Scope s)
    {
        var rows = await (from r in Records("visitors", s.Property) join p in db.VisitorPasses on r.Id equals p.RecordId into passes from p in passes.DefaultIfEmpty() where r.RecordDate >= s.From && r.RecordDate <= s.To select new { r.RecordDate, r.Status, Late = p != null && p.CheckedInAt != null && (p.CheckedOutAt ?? DateTimeOffset.UtcNow) > p.ValidUntil }).ToListAsync(s.Stop);
        return ([new("date", "Day", "date"), Number("visits", "Visitors"), Number("came", "Came in"), Number("refused", "Refused"), Number("cancelled", "Cancelled or expired"), Number("late", "Stayed too long")],
            rows.GroupBy(r => r.RecordDate).OrderBy(g => g.Key).Select(g => new object?[] { g.Key, g.Count(), g.Count(r => r.Status is "Checked in" or "Checked out"), g.Count(r => r.Status == "Rejected"), g.Count(r => r.Status is "Cancelled" or "Expired"), g.Count(r => r.Late) }));
    }

    async Task<(TableColumn[], IEnumerable<object?[]>)> Ratings(Scope s)
    {
        var tickets = await (from t in db.MaintenanceTickets join r in Records("complaints", s.Property) on t.RecordId equals r.Id where t.Rating != null && t.ClosedAt >= s.Start && t.ClosedAt < s.End select t.Rating!.Value).ToListAsync(s.Stop);
        var work = await (from w in db.WorkItems join r in db.Records on w.RecordId equals r.Id where w.Rating != null && w.CompletedAt >= s.Start && w.CompletedAt < s.End && (s.Property == null || r.PropertyId == s.Property) select new { r.Module, Stars = w.Rating!.Value }).ToListAsync(s.Stop);
        var food = (await Records("foodRatings", s.Property).Where(r => r.RecordDate >= s.From && r.RecordDate <= s.To).Select(r => r.DataJson).ToListAsync(s.Stop)).Select(j => int.TryParse(RecordService.Read(j).GetValueOrDefault("rating"), out var n) ? n : 0).Where(n => n > 0).ToList();
        object?[] Row(string name, List<int> stars) => [name, stars.Count, Average(stars.Select(x => (double)x)), stars.Count(x => x >= 4), stars.Count(x => x <= 2)];
        return ([Text("service", "Service"), Number("ratings", "Ratings"), new("avgStars", "Average of 5", "number"), Number("happy", "4 or 5 stars"), Number("unhappy", "1 or 2 stars")],
            new[] { Row("Maintenance", tickets), Row("Housekeeping", work.Where(w => w.Module == "housekeeping").Select(w => w.Stars).ToList()), Row("Laundry", work.Where(w => w.Module == "laundry").Select(w => w.Stars).ToList()), Row("Food", food) }.Where(r => (int)r[1]! > 0));
    }
}
