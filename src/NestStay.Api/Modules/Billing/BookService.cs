using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Billing;

// Income and expenses that do not come from a resident's invoice, and the cashbook that puts all money in and out on one page.
public sealed class BookService(NestStayDbContext db, ITenantContext tenant, AuditScope audit)
{
    public const string Waiting = "Awaiting approval";
    public static readonly string[] Modules = ["expenses", "income"];
    bool IsOwner => StaffPermissions.IsOwner(tenant.Role);

    // ---- Income and expenses ----

    // Called for every new "expenses" or "income" record. The record keeps the words; this keeps the figures.
    public async Task Saved(OperationalRecord record, Dictionary<string, string> data)
    {
        var amount = decimal.Parse(data["amount"], NumberStyles.Number, CultureInfo.InvariantCulture);
        var method = data.GetValueOrDefault("method", "");
        if (method != "" && !ReceiptService.Methods.Contains(method)) throw ApiException.Invalid("Choose UPI, Cash, Bank transfer or Card.");
        if (record.RecordDate > Clock.Today) throw ApiException.Invalid("The date cannot be in the future.");
        var limit = record.Module == "expenses" && !IsOwner && record.PropertyId is { } property ? await db.Properties.Where(p => p.Id == property).Select(p => p.ExpenseApprovalOver).SingleAsync() : 0;
        if (limit > 0 && amount > limit) record.Status = Waiting;
        db.BookEntries.Add(new BookEntry { RecordId = record.Id, Direction = record.Module == "income" ? "Income" : "Expense", Category = RentRun.Short(data["category"].Trim(), 60), Amount = amount, Method = method, PaidTo = RentRun.Short(data.GetValueOrDefault("paidTo", ""), 150) });
        await db.SaveChangesAsync();
        audit.Details = $"{data["category"]}, INR {amount:0.00}{(record.Status == Waiting ? ", waiting for approval" : "")}";
    }

    // Approving is the owner's. Until then the expense is not in any total.
    public async Task Moving(OperationalRecord record, string to)
    {
        if (to != "Recorded") return;
        if (!IsOwner) throw ApiException.Forbidden("Only the owner can approve this expense.");
        if (await db.BookEntries.SingleOrDefaultAsync(b => b.RecordId == record.Id) is { } entry) (entry.ApprovedByUserId, entry.ApprovedAt) = (tenant.UserId, DateTimeOffset.UtcNow);
    }

    // ---- Recurring expenses ----

    public async Task<object> Recurring(int? propertyId) => await db.RecurringExpenses.AsNoTracking().Where(x => propertyId == null || x.PropertyId == propertyId).OrderBy(x => x.EndsOn != null).ThenBy(x => x.DayOfMonth).ThenBy(x => x.Id)
        .Select(x => new { x.Id, x.PropertyId, Property = db.Properties.Where(p => p.Id == x.PropertyId).Select(p => p.Name).FirstOrDefault(), x.Category, x.Subject, x.Amount, x.Method, x.PaidTo, x.DayOfMonth, x.StartsOn, x.EndsOn }).ToListAsync();

    public async Task<object> AddRecurring(RecurringRequest input)
    {
        if (!Money.Valid(input.Amount) || input.Amount <= 0) throw ApiException.Invalid("Enter an amount with up to two decimal places.");
        if (input.Method is { Length: > 0 } && !ReceiptService.Methods.Contains(input.Method)) throw ApiException.Invalid("Choose UPI, Cash, Bank transfer or Card.");
        if (input.StartsOn < Clock.Today.AddDays(-31) || input.EndsOn < input.StartsOn) throw ApiException.Invalid("Start within the last month or later, and end after the start.");
        if (input.PropertyId is { } property)
        {
            var limit = await db.Properties.Where(p => p.Id == property && !p.IsArchived).Select(p => (decimal?)p.ExpenseApprovalOver).SingleOrDefaultAsync() ?? throw ApiException.Invalid("Choose an assigned active property.");
            if (!IsOwner && limit > 0 && input.Amount > limit) throw ApiException.Forbidden($"Only the owner can set up a recurring expense above INR {limit:0.00}.");
        }
        else if (!IsOwner) throw ApiException.Invalid("Choose a property.");
        var item = new RecurringExpense { PropertyId = input.PropertyId, Category = input.Category.Trim(), Subject = input.Subject.Trim(), Amount = input.Amount, Method = input.Method ?? "", PaidTo = input.PaidTo?.Trim() ?? "", DayOfMonth = input.DayOfMonth, StartsOn = input.StartsOn, EndsOn = input.EndsOn };
        db.RecurringExpenses.Add(item);
        await db.SaveChangesAsync();
        audit.EntityId = item.Id;
        audit.Details = $"{item.Category}, INR {item.Amount:0.00} on day {item.DayOfMonth}";
        return new { item.Id };
    }

    public async Task EndRecurring(int id)
    {
        var item = await db.RecurringExpenses.SingleOrDefaultAsync(x => x.Id == id) ?? throw ApiException.NotFound("Recurring expense not found.");
        if (item.EndsOn <= Clock.Today) throw ApiException.Conflict("This recurring expense has already ended.");
        item.EndsOn = Clock.Today < item.StartsOn ? item.StartsOn.AddDays(-1) : Clock.Today;
        await db.SaveChangesAsync();
    }

    // Workspaces with an entry to make, for this month or the two before it. PostRecurring adds the same ones. The same month is never recorded twice.
    public static IQueryable<int> DueWorkspaces(NestStayDbContext db, DateOnly today)
    {
        IQueryable<int> In(int back)
        {
            var before = new DateOnly(today.Year, today.Month, 1).AddMonths(-back).AddDays(-1);
            var month = ":" + before.AddDays(1).ToString("yyyy-MM");
            return db.RecurringExpenses.IgnoreQueryFilters().Where(x => before.AddDays(x.DayOfMonth) <= today && x.StartsOn <= before.AddDays(x.DayOfMonth) && (x.EndsOn == null || x.EndsOn >= before.AddDays(x.DayOfMonth))
                && (x.PropertyId == null || db.Properties.IgnoreQueryFilters().Any(p => p.Id == x.PropertyId && !p.IsArchived))
                && !db.BookEntries.IgnoreQueryFilters().Any(b => b.TenantId == x.TenantId && b.RecurrenceKey == "rec:" + x.Id + month)).Select(x => x.TenantId);
        }
        return In(0).Union(In(1)).Union(In(2));
    }

    public async Task<int> PostRecurring(CancellationToken cancellationToken)
    {
        var (today, added) = (Clock.Today, 0);
        var active = await db.RecurringExpenses.Where(x => x.StartsOn <= today && (x.PropertyId == null || db.Properties.Any(p => p.Id == x.PropertyId && !p.IsArchived))).ToListAsync(cancellationToken);
        var done = (await db.BookEntries.Where(b => b.RecurrenceKey != null).Select(b => b.RecurrenceKey!).ToListAsync(cancellationToken)).ToHashSet();
        foreach (var item in active)
            // Also the months before, in case nothing ran for a while.
            for (var back = 2; back >= 0; back--)
            {
                var month = new DateOnly(today.Year, today.Month, 1).AddMonths(-back);
                var on = month.AddDays(item.DayOfMonth - 1);
                var key = $"rec:{item.Id}:{month:yyyy-MM}";
                if (on > today || on < item.StartsOn || on > item.EndsOn || !done.Add(key)) continue;
                var data = new Dictionary<string, string> { ["category"] = item.Category, ["subject"] = item.Subject, ["amount"] = item.Amount.ToString(CultureInfo.InvariantCulture), ["date"] = on.ToString("yyyy-MM-dd") };
                if (item.Method != "") data["method"] = item.Method;
                if (item.PaidTo != "") data["paidTo"] = item.PaidTo;
                var record = new OperationalRecord { Module = "expenses", Status = "Recorded", PropertyId = item.PropertyId, RecordDate = on, DataJson = System.Text.Json.JsonSerializer.Serialize(data) };
                db.Records.Add(record);
                await db.SaveChangesAsync(cancellationToken);
                db.BookEntries.Add(new BookEntry { RecordId = record.Id, Direction = "Expense", Category = item.Category, Amount = item.Amount, Method = item.Method, PaidTo = item.PaidTo, RecurrenceKey = key });
                await db.SaveChangesAsync(cancellationToken);
                added++;
            }
        return added;
    }

    // ---- Cashbook ----

    public sealed class CashRow
    {
        public DateOnly Date { get; init; }
        public string Kind { get; init; } = "";
        public string Details { get; init; } = "";
        public string Method { get; init; } = "";
        public string? Property { get; init; }
        // Money in is positive and money out negative.
        public decimal Amount { get; init; }
        public int Id { get; init; }
    }

    // Every movement of money, each from the one place it is recorded.
    async Task<List<CashRow>> Movements(DateOnly from, DateOnly to, int? propertyId, string? method, CancellationToken cancellationToken)
    {
        var rows = await db.Receipts.AsNoTracking().Where(r => r.ReceivedOn >= @from && r.ReceivedOn <= to && (propertyId == null || r.PropertyId == propertyId))
            .Select(r => new CashRow { Id = r.Id, Date = r.ReceivedOn, Kind = r.Amount < 0 ? "Payment reversed" : "Rent and charges", Details = r.Resident!.Name, Method = r.Method, Property = db.Properties.Where(p => p.Id == r.PropertyId).Select(p => p.Name).FirstOrDefault(), Amount = r.Amount }).ToListAsync(cancellationToken);
        // Deposits brought in from an older system were not received during this time. An advance from a booking is counted on the day it was paid.
        rows.AddRange(await (from e in db.Ledger.AsNoTracking() join r in db.Residents on e.ResidentId equals r.Id
                             where (e.Kind == "Collection" || e.Kind == "Refund") && e.OccurredOn >= @from && e.OccurredOn <= to && (e.IdempotencyKey == null || !e.IdempotencyKey.StartsWith("import:")) && (propertyId == null || e.PropertyId == propertyId)
                             select new CashRow { Id = e.Id, Date = e.OccurredOn!.Value, Kind = e.Kind == "Refund" ? "Deposit returned" : "Deposit received", Details = r.Name, Method = e.Method, Property = db.Properties.Where(p => p.Id == e.PropertyId).Select(p => p.Name).FirstOrDefault(), Amount = e.Kind == "Refund" ? -e.Amount : e.Amount }).ToListAsync(cancellationToken));
        rows.AddRange(await db.Refunds.AsNoTracking().Where(r => r.Status == "Paid" && r.Source == "Advance" && r.PaidOn >= @from && r.PaidOn <= to && (propertyId == null || r.PropertyId == propertyId))
            .Select(r => new CashRow { Id = r.Id, Date = r.PaidOn!.Value, Kind = "Advance returned", Details = r.Resident!.Name, Method = r.Method, Property = db.Properties.Where(p => p.Id == r.PropertyId).Select(p => p.Name).FirstOrDefault(), Amount = -r.Amount }).ToListAsync(cancellationToken));
        var (first, last) = (Clock.StartOf(from), Clock.StartOf(to.AddDays(1)));
        var advances = await (from a in db.BookingAdvances.AsNoTracking() join b in db.Bookings on a.RecordId equals b.RecordId join r in db.Records on a.RecordId equals r.Id
                              where (propertyId == null || r.PropertyId == propertyId) && (a.PaidOn >= @from && a.PaidOn <= to || a.RefundedOn >= @from && a.RefundedOn <= to || a.Status == "Applied" && b.ConvertedAt >= first && b.ConvertedAt < last)
                              select new { a.Id, a.Amount, a.Method, a.PaidOn, a.Status, a.RefundedOn, b.ConvertedAt, r.DataJson, DepositMethod = db.Ledger.Where(e => e.ResidentId == b.ResidentId && e.Kind == "Collection").OrderBy(e => e.Id).Select(e => e.Method).FirstOrDefault(), Property = db.Properties.Where(p => p.Id == r.PropertyId).Select(p => p.Name).FirstOrDefault() }).ToListAsync(cancellationToken);
        foreach (var a in advances)
        {
            var name = Operations.RecordService.Read(a.DataJson).GetValueOrDefault("name", "");
            CashRow Row(DateOnly on, string kind, decimal amount, string by) => new() { Id = a.Id, Date = on, Kind = kind, Details = name, Method = by, Property = a.Property, Amount = amount };
            if (a.PaidOn >= @from && a.PaidOn <= to) rows.Add(Row(a.PaidOn, "Booking advance", a.Amount, a.Method));
            if (a.RefundedOn is { } back && back >= @from && back <= to) rows.Add(Row(back, "Booking advance returned", -a.Amount, a.Method));
            if (a.Status == "Applied" && a.ConvertedAt is { } at && at >= first && at < last) rows.Add(Row(DateOnly.FromDateTime(at.ToOffset(TimeSpan.FromMinutes(330)).DateTime), "Booking advance, now in the deposit", -a.Amount, a.DepositMethod ?? ""));
        }
        var entries = await (from b in db.BookEntries.AsNoTracking() join r in db.Records on b.RecordId equals r.Id where r.Status == "Recorded" && r.RecordDate >= @from && r.RecordDate <= to && (propertyId == null || r.PropertyId == propertyId)
                             select new { r.Id, r.RecordDate, r.DataJson, b.Direction, b.Category, b.PaidTo, b.Method, b.Amount, Property = db.Properties.Where(p => p.Id == r.PropertyId).Select(p => p.Name).FirstOrDefault() }).ToListAsync(cancellationToken);
        rows.AddRange(entries.Select(e => new CashRow { Id = e.Id, Date = e.RecordDate, Kind = e.Direction, Details = string.Join(", ", new[] { Operations.RecordService.Read(e.DataJson).GetValueOrDefault("subject", ""), e.Category, e.PaidTo }.Where(t => t != "")), Method = e.Method, Property = e.Property, Amount = e.Direction == "Income" ? e.Amount : -e.Amount }));
        return rows.Where(r => string.IsNullOrEmpty(method) || r.Method == method).OrderBy(r => r.Date).ThenBy(r => r.Amount < 0).ThenBy(r => r.Kind).ThenBy(r => r.Id).ToList();
    }

    // The same movements before a day, added up by the database.
    async Task<decimal> Before(DateOnly day, int? propertyId, string? method, CancellationToken cancellationToken)
    {
        var start = Clock.StartOf(day);
        var advances = from a in db.BookingAdvances.AsNoTracking() join r in db.Records on a.RecordId equals r.Id where propertyId == null || r.PropertyId == propertyId select a;
        return (await db.Receipts.Where(r => r.ReceivedOn < day && (propertyId == null || r.PropertyId == propertyId) && (method == null || r.Method == method)).SumAsync(r => (decimal?)r.Amount, cancellationToken) ?? 0m)
            + (await (from e in db.Ledger join r in db.Residents on e.ResidentId equals r.Id where (e.Kind == "Collection" || e.Kind == "Refund") && e.OccurredOn < day && (e.IdempotencyKey == null || !e.IdempotencyKey.StartsWith("import:")) && (propertyId == null || e.PropertyId == propertyId) && (method == null || e.Method == method) select e).SumAsync(e => (decimal?)(e.Kind == "Refund" ? -e.Amount : e.Amount), cancellationToken) ?? 0m)
            - (await db.Refunds.Where(r => r.Status == "Paid" && r.Source == "Advance" && r.PaidOn < day && (propertyId == null || r.PropertyId == propertyId) && (method == null || r.Method == method)).SumAsync(r => (decimal?)r.Amount, cancellationToken) ?? 0m)
            + (await advances.Where(a => a.PaidOn < day && (a.RefundedOn == null || a.RefundedOn >= day) && (method == null || a.Method == method)).SumAsync(a => (decimal?)a.Amount, cancellationToken) ?? 0m)
            - (await (from a in advances join b in db.Bookings on a.RecordId equals b.RecordId where a.Status == "Applied" && b.ConvertedAt < start && (method == null || method == (db.Ledger.Where(e => e.ResidentId == b.ResidentId && e.Kind == "Collection").OrderBy(e => e.Id).Select(e => e.Method).FirstOrDefault() ?? "")) select a).SumAsync(a => (decimal?)a.Amount, cancellationToken) ?? 0m)
            + (await (from b in db.BookEntries join r in db.Records on b.RecordId equals r.Id where r.Status == "Recorded" && r.RecordDate < day && (propertyId == null || r.PropertyId == propertyId) && (method == null || b.Method == method) select b).SumAsync(b => (decimal?)(b.Direction == "Income" ? b.Amount : -b.Amount), cancellationToken) ?? 0m);
    }

    public async Task<(DateOnly From, DateOnly To, decimal Opening, List<CashRow> Rows)> Cashbook(ListQuery query, string? method, CancellationToken cancellationToken)
    {
        var today = Clock.Today;
        var (from, to) = (query.From ?? new DateOnly(today.Year, today.Month, 1), query.To ?? today);
        if (from > to || to.DayNumber - from.DayNumber > 366) throw ApiException.Invalid("Choose a date range of up to one year.");
        return (from, to, await Before(from, query.PropertyId, string.IsNullOrEmpty(method) ? null : method, cancellationToken), await Movements(from, to, query.PropertyId, method, cancellationToken));
    }
}

public sealed record RecurringRequest(int? PropertyId, [Required, MaxLength(60)] string Category, [Required, MaxLength(200)] string Subject, decimal Amount, [MaxLength(20)] string? Method, [MaxLength(150)] string? PaidTo, [Range(1, 28)] int DayOfMonth, DateOnly StartsOn, DateOnly? EndsOn = null);
