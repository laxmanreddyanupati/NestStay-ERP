using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Files;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Billing;

public sealed record ReportInfo(string Key, string Title, string Help, bool Dated = true, bool Grouped = false);

// Every report is added up from stored entries when it is opened. Four things are kept apart throughout: money collected,
// revenue earned, dues still owed, and deposits, which belong to the residents.
public sealed class FinanceReports(NestStayDbContext db)
{
    public static readonly ReportInfo[] Catalog =
    [
        new("collections", "Collections", "Money received from residents, by day, week or month.", Grouped: true),
        new("methods", "Payment methods", "Money received through each payment method."),
        new("outstanding", "Outstanding rent", "Every unpaid invoice and what is left on it.", Dated: false),
        new("ageing", "Ageing of dues", "What each resident owes, by how late it is.", Dated: false),
        new("property-revenue", "Revenue by property", "Rent and other charges earned at each property."),
        new("income-expense", "Income and expenses", "Income and expenses by category."),
        new("profit-loss", "Profit and loss", "Revenue less expenses, month by month."),
        new("deposits", "Deposit liability", "Deposits held for residents, which must be returned.", Dated: false),
        new("refunds", "Refund history", "Refunds asked for, approved and paid."),
        new("electricity", "Electricity", "Units used and what was billed for them."),
        new("efficiency", "Collection efficiency", "How much of each month's billing has been paid."),
        new("discounts", "Discounts and credits", "Discounts and credit notes given to residents."),
        new("expected", "Expected collections", "Dues and the rent coming up over the next 60 days.", Dated: false)
    ];

    static TableColumn Text(string key, string title) => new(key, title);
    static TableColumn Money(string key, string title) => new(key, title, "money");
    static TableColumn Number(string key, string title) => new(key, title, "number");
    static TableColumn Date(string key, string title) => new(key, title, "date");
    static decimal Percent(decimal part, decimal whole) => whole == 0 ? 0 : Math.Round(part * 100 / whole, 1);

    public async Task<TableData> Build(string key, ListQuery query, string? group, CancellationToken cancellationToken)
    {
        var info = Catalog.SingleOrDefault(r => r.Key == key) ?? throw ApiException.NotFound("Report not found.");
        var today = Clock.Today;
        var (from, to) = (query.From ?? new DateOnly(today.Year, today.Month, 1), query.To ?? today);
        if (info.Dated && (from > to || to.DayNumber - from.DayNumber > 1100)) throw ApiException.Invalid("Choose a date range of up to three years.");
        var property = query.PropertyId;
        var name = property == null ? "All properties" : await db.Properties.Where(p => p.Id == property).Select(p => p.Name).SingleOrDefaultAsync(cancellationToken) ?? throw ApiException.NotFound("Property not found.");
        var (columns, rows, totals) = key switch
        {
            "collections" => await Collections(from, to, property, group, cancellationToken), "methods" => await Methods(from, to, property, cancellationToken), "outstanding" => await Outstanding(today, property, cancellationToken),
            "ageing" => await Ageing(today, property, cancellationToken), "property-revenue" => await ByProperty(from, to, property, cancellationToken), "income-expense" => await Categories(from, to, property, cancellationToken),
            "profit-loss" => await Profit(from, to, property, cancellationToken), "deposits" => await Deposits(property, cancellationToken), "refunds" => await Refunds(from, to, property, cancellationToken), "electricity" => await Electricity(from, to, property, cancellationToken),
            "efficiency" => await Efficiency(from, to, property, cancellationToken), "discounts" => await Discounts(from, to, property, cancellationToken), _ => await Expected(today, property, cancellationToken)
        };
        if (query.Term is { } term)
        {
            rows = rows.Where(r => r.Any(v => v is string s && s.Contains(term, StringComparison.OrdinalIgnoreCase))).ToList();
            if (totals != null) totals = Sum(columns, rows, totals);
        }
        return new(info.Title, $"{name}, {(info.Dated ? $"{from:dd MMM yyyy} to {to:dd MMM yyyy}" : $"as of {today:dd MMM yyyy}")}", columns, rows, totals);
    }

    // Adds up the money and number columns. A percentage of a total is not the total of the percentages.
    static object?[] Sum(TableColumn[] columns, List<object?[]> rows, object?[]? like = null) => columns.Select((c, i) => i == 0 ? "Total" : like != null && like[i] == null ? null : c.Kind is "money" or "number" ? rows.Sum(r => r[i] switch { decimal d => d, int n => n, _ => 0m }) : (object?)null).ToArray();
    static (TableColumn[], List<object?[]>, object?[]?) Table(TableColumn[] columns, IEnumerable<object?[]> rows) { var list = rows.ToList(); return (columns, list, list.Count == 0 ? null : Sum(columns, list)); }

    // ---- Sources ----

    IQueryable<Receipt> Receipts(DateOnly from, DateOnly to, int? property) => db.Receipts.AsNoTracking().Where(r => r.ReceivedOn >= from && r.ReceivedOn <= to && (property == null || r.PropertyId == property));
    // What was earned. Balances brought in from an older system were earned before, and are left out.
    IQueryable<InvoiceLine> Earned(DateOnly from, DateOnly to, int? property) => db.InvoiceLines.AsNoTracking().Where(l => l.OccurredOn >= from && l.OccurredOn <= to && l.Kind != "Opening balance" && l.Invoice!.Kind != "Opening balance" && (property == null || l.Invoice.PropertyId == property));
    // Damage paid from a deposit is income on the day it is taken.
    IQueryable<DepositEntry> Damage(DateOnly from, DateOnly to, int? property) => db.Ledger.AsNoTracking().Where(e => e.Kind == "Damage" && e.OccurredOn >= from && e.OccurredOn <= to && (property == null || e.PropertyId == property));

    sealed class Book { public string Direction { get; init; } = ""; public string Category { get; init; } = ""; public decimal Amount { get; init; } public DateOnly On { get; init; } public int? PropertyId { get; init; } }
    IQueryable<Book> Books(DateOnly from, DateOnly to, int? property) => from b in db.BookEntries.AsNoTracking() join r in db.Records on b.RecordId equals r.Id where r.Status == "Recorded" && r.RecordDate >= @from && r.RecordDate <= to && (property == null || r.PropertyId == property)
        select new Book { Direction = b.Direction, Category = b.Category, Amount = b.Amount, On = r.RecordDate, PropertyId = r.PropertyId };

    sealed class Open { public int Id { get; init; } public int ResidentId { get; init; } public string Resident { get; init; } = ""; public string Phone { get; init; } = ""; public string Property { get; init; } = ""; public string Room { get; init; } = ""; public string Kind { get; init; } = ""; public string Month { get; init; } = ""; public DateOnly DueDate { get; init; } public decimal Amount { get; init; } public decimal Balance { get; init; } }
    IQueryable<Open> Dues(int? property) => db.Invoices.AsNoTracking().Where(i => property == null || i.Resident!.Room!.PropertyId == property).Select(i => new Open
    {
        Id = i.Id, ResidentId = i.ResidentId, Resident = i.Resident!.Name, Phone = i.Resident.Phone, Property = i.Resident.Room!.Property!.Name, Room = i.Resident.Room.Number, Kind = i.Kind, Month = i.Month, DueDate = i.DueDate, Amount = i.Amount, Balance = i.Amount - (i.Payments.Sum(p => (decimal?)p.Amount) ?? 0m)
    }).Where(i => i.Balance > 0);

    // ---- Reports ----

    async Task<(TableColumn[], List<object?[]>, object?[]?)> Collections(DateOnly from, DateOnly to, int? property, string? group, CancellationToken cancellationToken)
    {
        if (group is not (null or "" or "day" or "week" or "month")) throw ApiException.Invalid("Group by day, week or month.");
        var rows = await Receipts(from, to, property).GroupBy(r => new { r.ReceivedOn, r.Method }).Select(g => new { g.Key.ReceivedOn, g.Key.Method, Count = g.Count(r => r.Amount > 0), In = g.Sum(r => r.Amount > 0 ? r.Amount : 0), Back = g.Sum(r => r.Amount < 0 ? -r.Amount : 0) }).ToListAsync(cancellationToken);
        // Weeks start on Monday.
        DateOnly Start(DateOnly d) => group switch { "month" => new(d.Year, d.Month, 1), "week" => d.AddDays(-(((int)d.DayOfWeek + 6) % 7)), _ => d };
        string[] methods = ["Cash", "UPI", "Bank transfer", "Card", "Online"];
        return Table([group switch { "month" => Date("period", "Month from"), "week" => Date("period", "Week from"), _ => Date("period", "Day") }, Number("count", "Payments"), .. methods.Select(m => Money(m.ToLowerInvariant(), m)), Money("reversed", "Reversed"), Money("net", "Net")],
            rows.GroupBy(r => Start(r.ReceivedOn)).OrderBy(g => g.Key).Select(g => new object?[] { g.Key, g.Sum(r => r.Count) }.Concat(methods.Select(m => (object?)g.Where(r => r.Method == m).Sum(r => r.In))).Concat([g.Sum(r => r.Back), g.Sum(r => r.In - r.Back)]).ToArray()));
    }

    async Task<(TableColumn[], List<object?[]>, object?[]?)> Methods(DateOnly from, DateOnly to, int? property, CancellationToken cancellationToken)
    {
        var rows = await Receipts(from, to, property).GroupBy(r => r.Method).Select(g => new { g.Key, Count = g.Count(r => r.Amount > 0), Amount = g.Sum(r => r.Amount) }).ToListAsync(cancellationToken);
        var all = rows.Sum(r => r.Amount);
        return Table([Text("method", "Method"), Number("count", "Payments"), Money("amount", "Amount"), new("share", "Share", "percent")], rows.OrderByDescending(r => r.Amount).Select(r => new object?[] { r.Key, r.Count, r.Amount, Percent(r.Amount, all) }));
    }

    async Task<(TableColumn[], List<object?[]>, object?[]?)> Outstanding(DateOnly today, int? property, CancellationToken cancellationToken) =>
        Table([Text("resident", "Resident"), Text("phone", "Phone"), Text("property", "Property"), Text("room", "Room"), Text("invoice", "Invoice"), Date("due", "Due"), new("late", "Days late", "days"), Money("amount", "Billed"), Money("balance", "Outstanding")],
            (await Dues(property).OrderBy(i => i.DueDate).ThenBy(i => i.Id).Take(Paging.ExportLimit).ToListAsync(cancellationToken)).Select(i => new object?[] { i.Resident, i.Phone, i.Property, i.Room, $"#{i.Id} {i.Kind} {i.Month}", i.DueDate, Math.Max(0, today.DayNumber - i.DueDate.DayNumber), i.Amount, i.Balance }));

    async Task<(TableColumn[], List<object?[]>, object?[]?)> Ageing(DateOnly today, int? property, CancellationToken cancellationToken)
    {
        var open = await Dues(property).ToListAsync(cancellationToken);
        decimal Between(IEnumerable<Open> rows, int low, int high) => rows.Where(i => today.DayNumber - i.DueDate.DayNumber is var late && late >= low && late <= high).Sum(i => i.Balance);
        return Table([Text("resident", "Resident"), Text("property", "Property"), Money("notDue", "Not due yet"), Money("d30", "1 to 30 days"), Money("d60", "31 to 60 days"), Money("d90", "61 to 90 days"), Money("older", "Over 90 days"), Money("total", "Total")],
            open.GroupBy(i => i.ResidentId).Select(g => (First: g.First(), Rows: g.ToList())).OrderByDescending(g => g.Rows.Sum(i => i.Balance)).Select(g => new object?[] { g.First.Resident, g.First.Property, Between(g.Rows, int.MinValue, 0), Between(g.Rows, 1, 30), Between(g.Rows, 31, 60), Between(g.Rows, 61, 90), Between(g.Rows, 91, int.MaxValue), g.Rows.Sum(i => i.Balance) }));
    }

    async Task<(TableColumn[], List<object?[]>, object?[]?)> ByProperty(DateOnly from, DateOnly to, int? property, CancellationToken cancellationToken)
    {
        var lines = await Earned(from, to, property).GroupBy(l => new { l.Invoice!.PropertyId, l.Kind }).Select(g => new { g.Key.PropertyId, g.Key.Kind, Amount = g.Sum(l => l.Amount) }).ToListAsync(cancellationToken);
        var damage = await Damage(from, to, property).GroupBy(e => e.PropertyId).Select(g => new { g.Key, Amount = g.Sum(e => e.Amount) }).ToListAsync(cancellationToken);
        var books = await Books(from, to, property).Where(b => b.PropertyId != null).GroupBy(b => new { b.PropertyId, b.Direction }).Select(g => new { g.Key.PropertyId, g.Key.Direction, Amount = g.Sum(b => b.Amount) }).ToListAsync(cancellationToken);
        var received = await Receipts(from, to, property).GroupBy(r => r.PropertyId).Select(g => new { g.Key, Amount = g.Sum(r => r.Amount) }).ToListAsync(cancellationToken);
        var properties = await db.Properties.AsNoTracking().Where(p => property == null || p.Id == property).OrderBy(p => p.Name).Select(p => new { p.Id, p.Name }).ToListAsync(cancellationToken);
        return Table([Text("property", "Property"), Money("rent", "Rent"), Money("electricity", "Electricity"), Money("other", "Services and other"), Money("reductions", "Discounts and credits"), Money("revenue", "Revenue"), Money("collected", "Collected"), Money("expenses", "Expenses"), Money("result", "Revenue less expenses")], properties.Select(p =>
        {
            var own = lines.Where(l => l.PropertyId == p.Id).ToList();
            decimal Of(params string[] kinds) => own.Where(l => kinds.Contains(l.Kind)).Sum(l => l.Amount);
            decimal rent = Of("Rent"), power = Of("Electricity"), less = Of("Discount", "Credit note"), other = own.Sum(l => l.Amount) - rent - power - less + damage.Where(d => d.Key == p.Id).Sum(d => d.Amount) + books.Where(b => b.PropertyId == p.Id && b.Direction == "Income").Sum(b => b.Amount);
            decimal revenue = rent + power + other + less, spent = books.Where(b => b.PropertyId == p.Id && b.Direction == "Expense").Sum(b => b.Amount);
            return new object?[] { p.Name, rent, power, other, less, revenue, received.Where(r => r.Key == p.Id).Sum(r => r.Amount), spent, revenue - spent };
        }));
    }

    async Task<(TableColumn[], List<object?[]>, object?[]?)> Categories(DateOnly from, DateOnly to, int? property, CancellationToken cancellationToken)
    {
        var lines = await Earned(from, to, property).GroupBy(l => l.Kind).Select(g => new { g.Key, Amount = g.Sum(l => l.Amount) }).ToListAsync(cancellationToken);
        var damage = await Damage(from, to, property).SumAsync(e => (decimal?)e.Amount, cancellationToken) ?? 0m;
        var books = await Books(from, to, property).GroupBy(b => new { b.Direction, b.Category }).Select(g => new { g.Key.Direction, g.Key.Category, Amount = g.Sum(b => b.Amount) }).ToListAsync(cancellationToken);
        var income = lines.Select(l => (Name: l.Key, l.Amount)).Append((Name: "Damage paid from deposits", Amount: damage)).Concat(books.Where(b => b.Direction == "Income").Select(b => (Name: b.Category, b.Amount))).Where(x => x.Amount != 0).OrderByDescending(x => x.Amount).Select(x => new object?[] { x.Name, "Income", x.Amount, 0m, x.Amount });
        var spent = books.Where(b => b.Direction == "Expense").OrderByDescending(b => b.Amount).Select(b => new object?[] { b.Category, "Expense", 0m, b.Amount, -b.Amount });
        return Table([Text("category", "Category"), Text("type", "Type"), Money("income", "Income"), Money("expense", "Expenses"), Money("net", "Net")], income.Concat(spent));
    }

    async Task<(TableColumn[], List<object?[]>, object?[]?)> Profit(DateOnly from, DateOnly to, int? property, CancellationToken cancellationToken)
    {
        var lines = await Earned(from, to, property).GroupBy(l => new { l.OccurredOn.Year, l.OccurredOn.Month, l.Kind }).Select(g => new { g.Key.Year, g.Key.Month, g.Key.Kind, Amount = g.Sum(l => l.Amount) }).ToListAsync(cancellationToken);
        var damage = await Damage(from, to, property).GroupBy(e => new { e.OccurredOn!.Value.Year, e.OccurredOn.Value.Month }).Select(g => new { g.Key.Year, g.Key.Month, Amount = g.Sum(e => e.Amount) }).ToListAsync(cancellationToken);
        var books = await Books(from, to, property).GroupBy(b => new { b.On.Year, b.On.Month, b.Direction }).Select(g => new { g.Key.Year, g.Key.Month, g.Key.Direction, Amount = g.Sum(b => b.Amount) }).ToListAsync(cancellationToken);
        var rows = new List<object?[]>();
        for (var m = new DateOnly(from.Year, from.Month, 1); m <= to; m = m.AddMonths(1))
        {
            var own = lines.Where(l => l.Year == m.Year && l.Month == m.Month).ToList();
            decimal rent = own.Where(l => l.Kind == "Rent").Sum(l => l.Amount), less = own.Where(l => l.Kind is "Discount" or "Credit note").Sum(l => l.Amount), other = own.Sum(l => l.Amount) - rent - less + damage.Where(d => d.Year == m.Year && d.Month == m.Month).Sum(d => d.Amount) + books.Where(b => b.Year == m.Year && b.Month == m.Month && b.Direction == "Income").Sum(b => b.Amount);
            decimal revenue = rent + other + less, spent = books.Where(b => b.Year == m.Year && b.Month == m.Month && b.Direction == "Expense").Sum(b => b.Amount);
            rows.Add([m.ToString("MMM yyyy"), rent, other, less, revenue, spent, revenue - spent, Percent(revenue - spent, revenue)]);
        }
        return Table([Text("month", "Month"), Money("rent", "Rent"), Money("other", "Other income"), Money("reductions", "Discounts and credits"), Money("revenue", "Revenue"), Money("expenses", "Expenses"), Money("profit", "Profit"), new("margin", "Margin", "percent")], rows);
    }

    async Task<(TableColumn[], List<object?[]>, object?[]?)> Deposits(int? property, CancellationToken cancellationToken) =>
        Table([Text("resident", "Resident"), Text("property", "Property"), Text("room", "Room"), Text("status", "Status"), Money("held", "Held")],
            (await db.Residents.AsNoTracking().Where(r => property == null || r.Room!.PropertyId == property).Select(r => new { r.Name, Property = r.Room!.Property!.Name, Room = r.Room.Number, r.Status, Held = r.Status == "Active" ? r.Deposit : db.Refunds.Where(f => f.ResidentId == r.Id && f.Source == "Deposit" && DepositService.Waiting.Contains(f.Status)).Sum(f => (decimal?)f.Amount) ?? 0m })
                .Where(r => r.Held > 0).OrderByDescending(r => r.Held).ThenBy(r => r.Name).ToListAsync(cancellationToken)).Select(r => new object?[] { r.Name, r.Property, r.Room, r.Status == "Active" ? "Staying" : "Left, refund due", r.Held }));

    async Task<(TableColumn[], List<object?[]>, object?[]?)> Refunds(DateOnly from, DateOnly to, int? property, CancellationToken cancellationToken)
    {
        var (start, end) = (Clock.StartOf(from), Clock.StartOf(to.AddDays(1)));
        var rows = await db.Refunds.AsNoTracking().Where(r => r.CreatedAt >= start && r.CreatedAt < end && (property == null || r.PropertyId == property)).OrderByDescending(r => r.Id).Select(r => new { r.Id, r.CreatedAt, r.Resident!.Name, Property = db.Properties.Where(p => p.Id == r.PropertyId).Select(p => p.Name).FirstOrDefault(), r.Source, r.Reason, r.Status, r.PaidOn, r.Method, r.Amount }).ToListAsync(cancellationToken);
        return Table([Text("refund", "Refund"), Date("asked", "Asked"), Text("resident", "Resident"), Text("property", "Property"), Text("source", "From"), Text("reason", "Reason"), Text("status", "Status"), Date("paid", "Paid on"), Text("method", "Method"), Money("amount", "Amount"), Money("returned", "Returned")],
            rows.Select(r => new object?[] { $"#{r.Id}", DateOnly.FromDateTime(r.CreatedAt.ToOffset(TimeSpan.FromMinutes(330)).DateTime), r.Name, r.Property, r.Source, r.Reason, r.Status, r.PaidOn, r.Method, r.Amount, r.Status == "Paid" ? r.Amount : 0m }));
    }

    async Task<(TableColumn[], List<object?[]>, object?[]?)> Electricity(DateOnly from, DateOnly to, int? property, CancellationToken cancellationToken)
    {
        var rows = await (from r in db.MeterReadings.AsNoTracking() join m in db.Meters on r.MeterId equals m.Id where r.Status != "Cancelled" && r.ReadOn >= @from && r.ReadOn <= to && (property == null || m.PropertyId == property) orderby r.ReadOn, r.Id
                          select new { r.Id, r.ReadOn, m.Name, m.Scope, Property = db.Properties.Where(p => p.Id == m.PropertyId).Select(p => p.Name).FirstOrDefault(), Units = r.Current - r.Previous, r.Rate, r.Amount, Billed = db.ElectricityShares.Where(s => s.ReadingId == r.Id && s.InvoiceId != null).Sum(s => (decimal?)s.Amount) ?? 0m }).ToListAsync(cancellationToken);
        var ids = rows.Select(r => r.Id).ToList();
        // Paid in proportion to how much of each invoice has been settled.
        var shares = await (from s in db.ElectricityShares.AsNoTracking() join i in db.Invoices on s.InvoiceId equals i.Id where ids.Contains(s.ReadingId) select new { s.ReadingId, s.Amount, Total = i.Amount, Paid = i.Payments.Sum(p => (decimal?)p.Amount) ?? 0m }).ToListAsync(cancellationToken);
        var paid = shares.GroupBy(s => s.ReadingId).ToDictionary(g => g.Key, g => decimal.Round(g.Sum(s => s.Total <= 0 ? 0 : s.Amount * Math.Min(1, s.Paid / s.Total)), 2));
        return Table([Date("read", "Read on"), Text("meter", "Meter"), Text("property", "Property"), Text("scope", "For"), Number("units", "Units"), new("rate", "Rate", "rate"), Money("cost", "Cost"), Money("billed", "Billed"), Money("collected", "Collected"), Money("own", "Paid by property")],
            rows.Select(r => new object?[] { r.ReadOn, r.Name, r.Property, r.Scope, r.Units, r.Rate, r.Amount, r.Billed, paid.GetValueOrDefault(r.Id), r.Amount - r.Billed }));
    }

    async Task<(TableColumn[], List<object?[]>, object?[]?)> Efficiency(DateOnly from, DateOnly to, int? property, CancellationToken cancellationToken)
    {
        var (first, last) = (from.ToString("yyyy-MM"), to.ToString("yyyy-MM"));
        var rows = await db.Invoices.AsNoTracking().Where(i => string.Compare(i.Month, first) >= 0 && string.Compare(i.Month, last) <= 0 && (property == null || i.PropertyId == property))
            .Select(i => new { i.Month, i.Amount, i.DueDate, Paid = i.Payments.Sum(p => (decimal?)p.Amount) ?? 0m, OnTime = i.Payments.Where(p => p.PaidOn <= i.DueDate).Sum(p => (decimal?)p.Amount) ?? 0m }).ToListAsync(cancellationToken);
        var (columns, table, totals) = Table([Text("month", "Month"), Number("count", "Invoices"), Money("billed", "Billed"), Money("paid", "Paid so far"), Money("onTime", "Paid on time"), Money("balance", "Outstanding"), new("rate", "Collected", "percent")],
            rows.GroupBy(i => i.Month).OrderBy(g => g.Key).Select(g => new object?[] { g.Key, g.Count(), g.Sum(i => i.Amount), g.Sum(i => i.Paid), g.Sum(i => Math.Min(i.OnTime, i.Amount)), g.Sum(i => i.Amount - i.Paid), Percent(g.Sum(i => i.Paid), g.Sum(i => i.Amount)) }));
        if (totals != null) totals[6] = Percent(rows.Sum(i => i.Paid), rows.Sum(i => i.Amount));
        return (columns, table, totals);
    }

    async Task<(TableColumn[], List<object?[]>, object?[]?)> Discounts(DateOnly from, DateOnly to, int? property, CancellationToken cancellationToken) =>
        Table([Date("date", "Date"), Text("resident", "Resident"), Text("property", "Property"), Text("type", "Type"), Text("reason", "Reason"), Text("by", "Given by"), Money("amount", "Amount")],
            (await Earned(from, to, property).Where(l => l.Kind == "Discount" || l.Kind == "Credit note").OrderBy(l => l.OccurredOn).ThenBy(l => l.Id).Select(l => new { l.OccurredOn, l.Invoice!.Resident!.Name, Property = db.Properties.Where(p => p.Id == l.Invoice.PropertyId).Select(p => p.Name).FirstOrDefault(), l.Kind, l.Description, User = db.Users.Where(u => u.Id == l.UserId && u.TenantId == l.TenantId).Select(u => u.Name).FirstOrDefault(), l.Amount }).ToListAsync(cancellationToken))
                .Select(l => new object?[] { l.OccurredOn, l.Name, l.Property, l.Kind, l.Description, l.User ?? "Scheduled", -l.Amount }));

    // Dues on record by the month they fall due, and the rent of everyone staying who is not billed for a month yet.
    async Task<(TableColumn[], List<object?[]>, object?[]?)> Expected(DateOnly today, int? property, CancellationToken cancellationToken)
    {
        var until = today.AddDays(60);
        var open = await Dues(property).Select(i => new { i.DueDate, i.Balance }).ToListAsync(cancellationToken);
        var people = await db.Residents.AsNoTracking().Where(r => r.Status == "Active" && (property == null || r.Room!.PropertyId == property)).Select(r => new { r.Id, r.Rent, r.RentPlan, r.ExpectedVacating }).ToListAsync(cancellationToken);
        var month = new DateOnly(today.Year, today.Month, 1);
        var billed = (await db.Invoices.AsNoTracking().Where(i => i.PeriodKey!.StartsWith("rent:") && i.CancelledAt == null).Select(i => new { i.ResidentId, i.Month }).ToListAsync(cancellationToken)).Select(i => (i.ResidentId, i.Month)).ToHashSet();
        var rows = new List<object?[]> { new object?[] { "Overdue", open.Where(i => i.DueDate < today).Sum(i => i.Balance), 0m, open.Where(i => i.DueDate < today).Sum(i => i.Balance) } };
        for (var m = month; m <= until; m = m.AddMonths(1))
        {
            var (due, days) = (open.Where(i => i.DueDate >= today && i.DueDate.Year == m.Year && i.DueDate.Month == m.Month).Sum(i => i.Balance), DateTime.DaysInMonth(m.Year, m.Month));
            var coming = people.Where(p => !billed.Contains((p.Id, m.ToString("yyyy-MM"))) && (p.ExpectedVacating == null || p.ExpectedVacating >= m)).Sum(p => p.RentPlan switch { "Daily" => p.Rent * days, "Weekly" => decimal.Round(p.Rent * days / 7, 2), _ => p.Rent });
            rows.Add([m.ToString("MMM yyyy"), due, coming, due + coming]);
        }
        return Table([Text("period", "Period"), Money("billed", "Already billed"), Money("coming", "Rent not billed yet"), Money("total", "Expected")], rows);
    }

    // ---- The finance dashboard ----

    public async Task<object> Overview(ListQuery query, CancellationToken cancellationToken)
    {
        var today = Clock.Today;
        var (from, to, property) = (query.From ?? new DateOnly(today.Year, today.Month, 1), query.To ?? today, query.PropertyId);
        if (from > to || to.DayNumber - from.DayNumber > 366) throw ApiException.Invalid("Choose a date range of up to one year.");
        var trendFrom = new DateOnly(to.Year, to.Month, 1).AddMonths(-5);
        var lower = from < trendFrom ? from : trendFrom;
        var received = await Receipts(lower, to, property).GroupBy(r => new { r.ReceivedOn, r.Method }).Select(g => new { g.Key.ReceivedOn, g.Key.Method, Amount = g.Sum(r => r.Amount) }).ToListAsync(cancellationToken);
        var earned = await Earned(lower, to, property).GroupBy(l => l.OccurredOn).Select(g => new { On = g.Key, Amount = g.Sum(l => l.Amount) }).ToListAsync(cancellationToken);
        var damage = await Damage(lower, to, property).GroupBy(e => e.OccurredOn!.Value).Select(g => new { On = g.Key, Amount = g.Sum(e => e.Amount) }).ToListAsync(cancellationToken);
        var books = await Books(lower, to, property).ToListAsync(cancellationToken);
        decimal Revenue(DateOnly a, DateOnly b) => earned.Where(x => x.On >= a && x.On <= b).Sum(x => x.Amount) + damage.Where(x => x.On >= a && x.On <= b).Sum(x => x.Amount) + books.Where(x => x.Direction == "Income" && x.On >= a && x.On <= b).Sum(x => x.Amount);
        decimal Spent(DateOnly a, DateOnly b) => books.Where(x => x.Direction == "Expense" && x.On >= a && x.On <= b).Sum(x => x.Amount);
        decimal Collected(DateOnly a, DateOnly b) => received.Where(x => x.ReceivedOn >= a && x.ReceivedOn <= b).Sum(x => x.Amount);
        var dues = await Dues(property).GroupBy(_ => 1).Select(g => new { Total = g.Sum(i => i.Balance), Overdue = g.Sum(i => i.DueDate < today ? i.Balance : 0), Count = g.Count(i => i.DueDate < today) }).FirstOrDefaultAsync(cancellationToken);
        var people = db.Residents.AsNoTracking().Where(r => property == null || r.Room!.PropertyId == property);
        var held = await people.Where(r => r.Status == "Active").SumAsync(r => (decimal?)r.Deposit, cancellationToken) ?? 0m;
        var refunds = await db.Refunds.AsNoTracking().Where(r => DepositService.Waiting.Contains(r.Status) && (property == null || r.Resident!.Room!.PropertyId == property)).Select(r => new { r.Status, r.Source, r.Amount, Left = r.Resident!.Status != "Active" }).ToListAsync(cancellationToken);
        var allocated = await db.Payments.Where(p => p.ReceiptId != null && (property == null || p.Invoice!.Resident!.Room!.PropertyId == property)).SumAsync(p => (decimal?)p.Amount, cancellationToken) ?? 0m;
        var taken = await db.Receipts.Where(r => property == null || r.Resident!.Room!.PropertyId == property).SumAsync(r => (decimal?)r.Amount, cancellationToken) ?? 0m;
        var returned = await db.Refunds.Where(r => r.Source == "Advance" && !ReceiptService.DeadRefunds.Contains(r.Status) && (property == null || r.Resident!.Room!.PropertyId == property)).SumAsync(r => (decimal?)r.Amount, cancellationToken) ?? 0m;
        var next = today.AddDays(30);
        decimal revenue = Revenue(from, to), spent = Spent(from, to);
        return new
        {
            from, to, collected = Collected(from, to), collectedToday = received.Where(r => r.ReceivedOn == today).Sum(r => r.Amount), revenue, expenses = spent, profit = revenue - spent, outstanding = dues?.Total ?? 0m, overdue = dues?.Overdue ?? 0m, overdueInvoices = dues?.Count ?? 0,
            depositsHeld = held + refunds.Where(r => r.Source == "Deposit" && r.Left).Sum(r => r.Amount), advances = taken - allocated - returned, dueSoon = await Dues(property).Where(i => i.DueDate >= today && i.DueDate <= next).SumAsync(i => (decimal?)i.Balance, cancellationToken) ?? 0m,
            refundsToApprove = refunds.Count(r => r.Status == "Requested"), refundsToPay = refunds.Count(r => r.Status != "Requested"), refundsAmount = refunds.Sum(r => r.Amount),
            expensesToApprove = await db.Records.CountAsync(r => r.Module == "expenses" && r.Status == BookService.Waiting && (property == null || r.PropertyId == property), cancellationToken),
            settlementsToApprove = await db.Settlements.CountAsync(s => s.Status == "Draft" && (property == null || s.Resident!.Room!.PropertyId == property), cancellationToken),
            readingsToBill = await db.MeterReadings.CountAsync(r => r.Status == "Recorded" && (property == null || r.Meter!.PropertyId == property), cancellationToken), unmatched = await db.StatementLines.CountAsync(l => l.Status == "Unmatched", cancellationToken),
            byMethod = received.Where(r => r.ReceivedOn >= from).GroupBy(r => r.Method).Select(g => new { name = g.Key, amount = g.Sum(r => r.Amount) }).OrderByDescending(g => g.amount),
            byCategory = books.Where(b => b.Direction == "Expense" && b.On >= from).GroupBy(b => b.Category).Select(g => new { name = g.Key, amount = g.Sum(b => b.Amount) }).OrderByDescending(g => g.amount).Take(8),
            trend = Enumerable.Range(0, 6).Select(n => trendFrom.AddMonths(n)).Select(m => { var end = m.AddMonths(1).AddDays(-1); return new { month = m.ToString("yyyy-MM"), collected = Collected(m, end), revenue = Revenue(m, end), expenses = Spent(m, end) }; })
        };
    }
}
