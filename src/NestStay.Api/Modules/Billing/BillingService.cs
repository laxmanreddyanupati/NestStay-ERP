using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Billing;

public sealed class BillingService(NestStayDbContext db, RentRun run, AuditScope audit, ILogger<BillingService> logger)
{
    public IQueryable<InvoiceRow> Invoices(InvoiceQuery query)
    {
        var today = Clock.Today;
        var source = db.Invoices.AsNoTracking();
        if (query.PropertyId is { } property) source = source.Where(i => i.Resident!.Room!.PropertyId == property);
        if (query.ResidentId is { } resident) source = source.Where(i => i.ResidentId == resident);
        if (query.Month is { Length: > 0 } month) source = source.Where(i => i.Month == month);
        if (query.From is { } from) source = source.Where(i => i.DueDate >= from);
        if (query.To is { } to) source = source.Where(i => i.DueDate <= to);
        if (query.Term is { } term) source = source.Where(i => i.Resident!.Name.ToLower().Contains(term) || i.Month.Contains(term));
        var rows = source.Select(i => new
        {
            i.Id, i.ResidentId, Resident = i.Resident!.Name, i.Month, i.Kind, i.PeriodStart, i.PeriodEnd, i.DueDate, i.Amount, i.CancelledAt, Paid = i.Payments.Sum(p => (decimal?)p.Amount) ?? 0m
        }).Select(i => new InvoiceRow
        {
            Id = i.Id, ResidentId = i.ResidentId, Resident = i.Resident, Month = i.Month, Kind = i.Kind, PeriodStart = i.PeriodStart, PeriodEnd = i.PeriodEnd, DueDate = i.DueDate, Amount = i.Amount, Paid = i.Paid, Balance = i.Amount - i.Paid,
            Overdue = i.Amount - i.Paid > 0 && i.DueDate < today, Status = i.CancelledAt != null ? "Cancelled" : i.Amount - i.Paid <= 0 ? "Paid" : i.Paid > 0 ? "Partial" : "Unpaid"
        });
        rows = query.Status switch
        {
            "Paid" => rows.Where(i => i.Balance <= 0 && i.Status != "Cancelled"),
            "Cancelled" => rows.Where(i => i.Status == "Cancelled"),
            "Partial" => rows.Where(i => i.Balance > 0 && i.Paid > 0),
            "Unpaid" => rows.Where(i => i.Balance > 0 && i.Paid == 0),
            "Due" => rows.Where(i => i.Balance > 0),
            "Overdue" => rows.Where(i => i.Balance > 0 && i.DueDate < today),
            "Due soon" => rows.Where(i => i.Balance > 0 && i.DueDate >= today && i.DueDate <= today.AddDays(3)),
            _ => rows
        };
        return query.Sort switch
        {
            "resident" => rows.By(i => i.Resident, query.Descending).ThenByDescending(i => i.Month),
            "dueDate" => rows.By(i => i.DueDate, query.Descending).ThenBy(i => i.Id),
            "amount" => rows.By(i => i.Amount, query.Descending).ThenBy(i => i.Id),
            "paid" => rows.By(i => i.Paid, query.Descending).ThenBy(i => i.Id),
            "balance" => rows.By(i => i.Balance, query.Descending).ThenBy(i => i.Id),
            "month" => rows.By(i => i.Month, query.Descending).ThenBy(i => i.Id),
            _ => rows.OrderByDescending(i => i.Month).ThenByDescending(i => i.Id)
        };
    }

    public IQueryable<PaymentRow> Payments(ListQuery query)
    {
        var source = db.Payments.AsNoTracking();
        if (query.PropertyId is { } property) source = source.Where(p => p.Invoice!.Resident!.Room!.PropertyId == property);
        if (query.ResidentId is { } resident) source = source.Where(p => p.Invoice!.ResidentId == resident);
        if (query.Status is { Length: > 0 } method) source = source.Where(p => p.Method == method);
        if (query.From is { } from) source = source.Where(p => p.PaidOn >= from);
        if (query.To is { } to) source = source.Where(p => p.PaidOn <= to);
        if (query.Term is { } term) source = source.Where(p => p.Invoice!.Resident!.Name.ToLower().Contains(term) || p.Reference.ToLower().Contains(term));
        var rows = source.Select(p => new PaymentRow
        {
            Id = p.Id, InvoiceId = p.InvoiceId, Resident = p.Invoice!.Resident!.Name, Month = p.Invoice.Month, Amount = p.Amount, Method = p.Method, PaidOn = p.PaidOn,
            Reference = p.Reference.StartsWith(ReceiptService.LegacyKeyPrefix) ? "" : p.Reference, ReceiptId = p.ReceiptId
        });
        return query.Sort switch
        {
            "resident" => rows.By(p => p.Resident, query.Descending).ThenByDescending(p => p.Id),
            "amount" => rows.By(p => p.Amount, query.Descending).ThenByDescending(p => p.Id),
            "method" => rows.By(p => p.Method, query.Descending).ThenByDescending(p => p.Id),
            "paidOn" => rows.By(p => p.PaidOn, query.Descending).ThenByDescending(p => p.Id),
            _ => rows.OrderByDescending(p => p.Id)
        };
    }

    public IQueryable<LedgerRow> Ledger(ListQuery query)
    {
        var rows = from entry in db.Ledger.AsNoTracking()
                   join resident in db.Residents on entry.ResidentId equals resident.Id
                   select new { entry, resident };
        if (query.PropertyId is { } property) rows = rows.Where(x => x.resident.Room!.PropertyId == property);
        if (query.ResidentId is { } id) rows = rows.Where(x => x.entry.ResidentId == id);
        if (query.Status is { Length: > 0 } kind) rows = rows.Where(x => x.entry.Kind == kind);
        if (query.Term is { } term) rows = rows.Where(x => x.resident.Name.ToLower().Contains(term) || x.entry.Kind.ToLower().Contains(term));
        rows = query.Sort switch
        {
            "resident" => rows.By(x => x.resident.Name, query.Descending).ThenByDescending(x => x.entry.Id),
            "kind" => rows.By(x => x.entry.Kind, query.Descending).ThenByDescending(x => x.entry.Id),
            "amount" => rows.By(x => x.entry.Amount, query.Descending).ThenByDescending(x => x.entry.Id),
            "createdAt" => rows.By(x => x.entry.Id, query.Descending),
            _ => rows.OrderByDescending(x => x.entry.Id)
        };
        return rows.Select(x => new LedgerRow { Id = x.entry.Id, CreatedAt = x.entry.CreatedAt, ResidentId = x.entry.ResidentId, Resident = x.resident.Name, Kind = x.entry.Kind, Amount = x.entry.Amount });
    }

    static DateOnly Month(string text)
    {
        if (!DateOnly.TryParseExact(text + "-01", "yyyy-MM-dd", out var month) || text == "9999-12") throw ApiException.Invalid("Choose a billing month and a due date within it.");
        if (month > new DateOnly(Clock.Today.Year, Clock.Today.Month, 1).AddMonths(1)) throw ApiException.Invalid("Rent can only be billed through next month.");
        return month;
    }

    static RunOptions Options(string text, DateOnly? due, int? propertyId, IReadOnlyCollection<int>? residents)
    {
        var month = Month(text);
        if (due is { } day && day.ToString("yyyy-MM") != text) throw ApiException.Invalid("Choose a billing month and a due date within it.");
        return new(month, month.AddMonths(1).AddDays(-1), due, PropertyId: propertyId, ResidentIds: residents, NeverLate: due == null);
    }

    public async Task<int> Generate(InvoiceRequest input)
    {
        if (input.DueDate == default) throw ApiException.Invalid("Choose a billing month and a due date within it.");
        var added = (await run.Create(await run.Plan(Options(input.Month, input.DueDate, null, null)))).Count;
        audit.Details = $"{input.Month}: {added}";
        logger.LogInformation("{Count} rent invoices generated for {Month}", added, input.Month);
        return added;
    }

    public async Task<object> Preview(BillingRunRequest input, CancellationToken cancellationToken)
    {
        var drafts = await run.Plan(Options(input.Month, input.DueDate, input.PropertyId, input.ResidentIds), cancellationToken);
        var lines = drafts.SelectMany(d => d.Lines).ToList();
        return new { count = drafts.Count, total = drafts.Sum(d => d.Total), rent = lines.Where(l => l.Kind == "Rent").Sum(l => l.Amount), extras = lines.Where(l => l.Kind is not ("Rent" or "Discount")).Sum(l => l.Amount), discounts = -lines.Where(l => l.Kind == "Discount").Sum(l => l.Amount), advance = drafts.Sum(d => d.Advance), invoices = drafts };
    }

    // Creates exactly what was previewed. If anything changed in between, the owner looks again first.
    public async Task<object> Confirm(BillingRunRequest input, CancellationToken cancellationToken)
    {
        var drafts = await run.Plan(Options(input.Month, input.DueDate, input.PropertyId, input.ResidentIds), cancellationToken);
        if (input.ExpectedCount is not { } count || input.ExpectedTotal is not { } total) throw ApiException.Invalid("Preview the invoices first.");
        if (drafts.Count == 0) throw ApiException.Conflict("Everyone chosen has already been billed for this period.");
        if (drafts.Count != count || drafts.Sum(d => d.Total) != total) throw ApiException.Conflict("The figures changed since the preview. Preview the invoices again.");
        var created = await run.Create(drafts, cancellationToken);
        audit.Details = $"{input.Month}: {created.Count}, INR {total:0.00}";
        logger.LogInformation("{Count} rent invoices created for {Month}", created.Count, input.Month);
        return new { added = created.Count, total };
    }

    public async Task<object> Summary(ListQuery query)
    {
        var residents = db.Residents.Where(r => query.PropertyId == null || r.Room!.PropertyId == query.PropertyId);
        var invoices = db.Invoices.Where(i => query.PropertyId == null || i.Resident!.Room!.PropertyId == query.PropertyId);
        var payments = db.Payments.Where(p => query.PropertyId == null || p.Invoice!.Resident!.Room!.PropertyId == query.PropertyId);
        var billed = await invoices.SumAsync(i => (decimal?)i.Amount) ?? 0m;
        var income = await payments.SumAsync(p => (decimal?)p.Amount) ?? 0m;
        var active = residents.Where(r => r.Status == "Active");
        return new
        {
            income, outstanding = billed - income, invoices = await invoices.CountAsync(), activeResidents = await active.CountAsync(),
            properties = await db.Properties.CountAsync(p => !p.IsArchived && (query.PropertyId == null || p.Id == query.PropertyId)),
            depositsHeld = await active.SumAsync(r => (decimal?)r.Deposit) ?? 0m, refunds = await residents.SumAsync(r => (decimal?)r.Refund) ?? 0m, billed
        };
    }
}

public static class RentBilling
{
    // From the joining day to the end of that month, both included.
    public static decimal Prorated(decimal rent, DateOnly from)
    {
        var days = DateTime.DaysInMonth(from.Year, from.Month);
        return decimal.Round(rent * (days - from.Day + 1) / days, 2, MidpointRounding.AwayFromZero);
    }
}

public static class IdempotencyKey
{
    // Optional. A client sends the same value when it retries, so one action is never recorded twice.
    public static string? From(HttpRequest request)
    {
        var value = request.Headers["Idempotency-Key"].ToString().Trim();
        if (value.Length > 128) throw ApiException.Invalid("Idempotency-Key is too long.");
        return value.Length == 0 ? null : value;
    }
}

public sealed class InvoiceQuery : ListQuery { public string? Month { get; set; } }
public sealed class InvoiceRow
{
    public int Id { get; init; }
    public int ResidentId { get; init; }
    public string Resident { get; init; } = "";
    public string Month { get; init; } = "";
    public string Kind { get; init; } = "";
    public DateOnly? PeriodStart { get; init; }
    public DateOnly? PeriodEnd { get; init; }
    public DateOnly DueDate { get; init; }
    public decimal Amount { get; init; }
    public decimal Paid { get; init; }
    public decimal Balance { get; init; }
    public string Status { get; init; } = "";
    public bool Overdue { get; init; }
}
public sealed class PaymentRow
{
    public int Id { get; init; }
    public int InvoiceId { get; init; }
    public string Resident { get; init; } = "";
    public string Month { get; init; } = "";
    public decimal Amount { get; init; }
    public string Method { get; init; } = "";
    public DateOnly PaidOn { get; init; }
    public string Reference { get; init; } = "";
    public int? ReceiptId { get; init; }
}
public sealed class LedgerRow
{
    public int Id { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public int ResidentId { get; init; }
    public string Resident { get; init; } = "";
    public string Kind { get; init; } = "";
    public decimal Amount { get; init; }
}
public sealed record InvoiceRequest(string Month, DateOnly DueDate);
public sealed record PaymentRequest(int InvoiceId, decimal Amount, string Method, DateOnly PaidOn, string? Reference);
