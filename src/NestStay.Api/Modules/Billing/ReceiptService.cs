using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Billing;

// Money in. Every rupee received has one receipt, whoever recorded it. Payment rows say which invoices it settled, and
// anything left is the resident's advance. All of it runs inside the caller's transaction, under the workspace lock.
public sealed class ReceiptService(NestStayDbContext db, ITenantContext tenant, AuditScope audit, ILogger<ReceiptService> logger)
{
    public static readonly string[] Methods = ["UPI", "Cash", "Bank transfer", "Card"];
    public const string LegacyKeyPrefix = "__neststay_idem:";
    // Left uncounted by every "available" sum: refunds that were turned down or withdrawn.
    public static readonly string[] DeadRefunds = ["Rejected", "Cancelled"];

    int? User => tenant.UserId == 0 ? null : tenant.UserId;

    // ---- Balances ----

    // What each resident owes on invoices, and the advance they hold.
    public async Task<Dictionary<int, (decimal Due, decimal Advance)>> Balances(IReadOnlyCollection<int> residentIds, CancellationToken cancellationToken = default)
    {
        if (residentIds.Count == 0) return [];
        var rows = await db.Residents.AsNoTracking().Where(r => residentIds.Contains(r.Id)).Select(r => new
        {
            r.Id,
            Billed = db.Invoices.Where(i => i.ResidentId == r.Id).Sum(i => (decimal?)i.Amount) ?? 0m, Settled = db.Payments.Where(p => p.Invoice!.ResidentId == r.Id).Sum(p => (decimal?)p.Amount) ?? 0m,
            Received = db.Receipts.Where(x => x.ResidentId == r.Id).Sum(x => (decimal?)x.Amount) ?? 0m, Allocated = db.Payments.Where(p => p.Invoice!.ResidentId == r.Id && p.ReceiptId != null).Sum(p => (decimal?)p.Amount) ?? 0m,
            Returned = db.Refunds.Where(x => x.ResidentId == r.Id && x.Source == "Advance" && !DeadRefunds.Contains(x.Status)).Sum(x => (decimal?)x.Amount) ?? 0m
        }).ToListAsync(cancellationToken);
        return rows.ToDictionary(r => r.Id, r => (r.Billed - r.Settled, r.Received - r.Allocated - r.Returned));
    }

    public async Task<decimal> Advance(int residentId) => (await Balances([residentId])).GetValueOrDefault(residentId).Advance;

    // Compared without spaces, case or punctuation, because people type the same UTR in different ways.
    public static string? ReferenceKey(string method, string reference)
    {
        var text = new string(reference.Where(char.IsAsciiLetterOrDigit).ToArray()).ToUpperInvariant();
        return method == "Cash" || text.Length < 6 ? null : text[..Math.Min(100, text.Length)];
    }

    static void Check(decimal amount, string method, DateOnly on, string reference)
    {
        if (!Money.Valid(amount) || amount <= 0) throw ApiException.Invalid("Enter an amount with up to two decimal places.");
        if (!Methods.Contains(method)) throw ApiException.Invalid("Choose UPI, Cash, Bank transfer or Card.");
        if (on == default || on > Clock.Today) throw ApiException.Invalid("The payment date cannot be in the future.");
        if (reference.Length > 200 || reference.StartsWith(LegacyKeyPrefix)) throw ApiException.Invalid("Use up to 200 characters for the reference.");
    }

    // ---- Recording ----

    // Money a member of staff received. The same key returns the first result instead of recording it twice.
    public async Task<(Receipt Receipt, bool Created)> Record(ReceiptRequest input, string? key)
    {
        if (key != null && await db.Receipts.AsNoTracking().SingleOrDefaultAsync(r => r.IdempotencyKey == key) is { } prior)
            return prior.ResidentId == input.ResidentId && prior.Amount == input.Amount ? (prior, false) : throw ApiException.Conflict("This Idempotency-Key was used for a different payment.");
        var reference = input.Reference?.Trim() ?? "";
        Check(input.Amount, input.Method, input.ReceivedOn, reference);
        if (!await db.Residents.AnyAsync(r => r.Id == input.ResidentId)) throw ApiException.NotFound("Resident not found.");
        var match = ReferenceKey(input.Method, reference);
        if (match != null && await db.Receipts.Where(r => r.Status == "Completed" && (r.ReferenceKey == match || r.Reference == reference)).Select(r => new { r.Resident!.Name, r.ReceivedOn, r.Amount }).FirstOrDefaultAsync() is { } same)
        {
            if (!input.AllowDuplicate) throw ApiException.Conflict($"This reference was already recorded for {same.Name}: INR {same.Amount:0.00} on {same.ReceivedOn:dd MMM yyyy}. Record it again only if it is a different payment.");
            match = null;
        }
        var receipt = await Take(new Receipt { ResidentId = input.ResidentId, Amount = input.Amount, Method = input.Method, ReceivedOn = input.ReceivedOn, Reference = reference, ReferenceKey = match, Note = input.Note?.Trim() ?? "", IdempotencyKey = key }, input.Allocations);
        audit.EntityId = receipt.Id;
        audit.Details = $"INR {receipt.Amount:0.00} by {receipt.Method}";
        return (receipt, true);
    }

    // Saves verified money and settles invoices with it. Callers have already checked where it came from.
    public async Task<Receipt> Take(Receipt receipt, IReadOnlyList<Allocation>? allocations = null)
    {
        receipt.UserId ??= User;
        db.Receipts.Add(receipt);
        await db.SaveChangesAsync();
        if (allocations is { Count: > 0 })
        {
            if (allocations.Select(a => a.InvoiceId).Distinct().Count() != allocations.Count) throw ApiException.Invalid("List each invoice once.");
            if (allocations.Any(a => !Money.Valid(a.Amount) || a.Amount <= 0) || allocations.Sum(a => a.Amount) > receipt.Amount) throw ApiException.Invalid("The amounts given to invoices must fit within the payment.");
            var due = (await Dues(receipt.ResidentId)).ToDictionary(d => d.Id, d => d.Balance);
            foreach (var part in allocations)
            {
                if (!due.TryGetValue(part.InvoiceId, out var balance)) throw ApiException.Invalid("Choose unpaid invoices of this resident.");
                if (part.Amount > balance) throw ApiException.Invalid($"Invoice #{part.InvoiceId} has only INR {balance:0.00} left to pay.");
                Settle(receipt, part.InvoiceId, part.Amount, receipt.ReceivedOn);
            }
        }
        // An empty list means "keep it all as an advance". No list means "oldest first".
        else if (allocations == null)
        {
            var left = receipt.Amount;
            foreach (var invoice in await Dues(receipt.ResidentId))
            {
                if (left <= 0) break;
                var part = Math.Min(left, invoice.Balance);
                Settle(receipt, invoice.Id, part, receipt.ReceivedOn);
                left -= part;
            }
        }
        await db.SaveChangesAsync();
        logger.LogInformation("Receipt {ReceiptId} recorded for resident {ResidentId} by user {UserId}", receipt.Id, receipt.ResidentId, tenant.UserId);
        return receipt;
    }

    Payment Settle(Receipt receipt, int invoiceId, decimal amount, DateOnly on, string? key = null, string? reference = null)
    {
        var payment = new Payment { InvoiceId = invoiceId, Amount = amount, Method = receipt.Method, PaidOn = on, Reference = reference ?? receipt.Reference, ReceiptId = receipt.Id, IdempotencyKey = key };
        db.Payments.Add(payment);
        return payment;
    }

    public async Task<List<DueInvoice>> Dues(int residentId) => await db.Invoices.Where(i => i.ResidentId == residentId).Select(i => new DueInvoice { Id = i.Id, Month = i.Month, DueDate = i.DueDate, Kind = i.Kind, Amount = i.Amount, Balance = i.Amount - (i.Payments.Sum(p => (decimal?)p.Amount) ?? 0m) })
        .Where(i => i.Balance > 0).OrderBy(i => i.DueDate).ThenBy(i => i.Id).ToListAsync();

    // One payment for one invoice, as the original API records it.
    public async Task<(Payment Payment, bool Created)> Pay(PaymentRequest input, string? key)
    {
        if (key != null)
        {
            var legacy = LegacyKeyPrefix + key;
            var prior = await db.Payments.AsNoTracking().FirstOrDefaultAsync(x => x.IdempotencyKey == key || x.Reference == legacy);
            if (prior != null)
                return prior.InvoiceId == input.InvoiceId && prior.Amount == input.Amount ? (prior, false) : throw ApiException.Conflict("This Idempotency-Key was used for a different payment.");
        }
        var invoice = await db.Invoices.SingleOrDefaultAsync(x => x.Id == input.InvoiceId) ?? throw ApiException.NotFound("Invoice not found.");
        var balance = invoice.Amount - (await db.Payments.Where(x => x.InvoiceId == input.InvoiceId).SumAsync(x => (decimal?)x.Amount) ?? 0m);
        var reference = input.Reference?.Trim() ?? "";
        if (Money.Valid(input.Amount) && input.Amount > balance) throw ApiException.Invalid("Payment exceeds outstanding balance");
        Check(input.Amount, input.Method, input.PaidOn, reference);
        // This endpoint has always accepted a repeated reference. The repeat is listed under reconciliation instead.
        var match = ReferenceKey(input.Method, reference);
        if (match != null && await db.Receipts.AnyAsync(r => r.ReferenceKey == match)) match = null;
        var receipt = new Receipt { ResidentId = invoice.ResidentId, Amount = input.Amount, Method = input.Method, ReceivedOn = input.PaidOn, Reference = reference, ReferenceKey = match, UserId = User };
        db.Receipts.Add(receipt);
        await db.SaveChangesAsync();
        var payment = Settle(receipt, invoice.Id, input.Amount, input.PaidOn, key);
        await db.SaveChangesAsync();
        audit.EntityId = payment.Id;
        logger.LogInformation("Payment {PaymentId} recorded for invoice {InvoiceId} by user {UserId}", payment.Id, invoice.Id, tenant.UserId);
        return (payment, true);
    }

    // ---- Advance ----

    sealed record Open(Receipt Receipt, decimal Left);

    // Receipts with money still on them, oldest first. Reversed ones cancel out and are left aside.
    async Task<List<Open>> OpenReceipts(int residentId)
    {
        var rows = await db.Receipts.Where(r => r.ResidentId == residentId && r.Status == "Completed").OrderBy(r => r.ReceivedOn).ThenBy(r => r.Id).ToListAsync();
        var used = await db.Payments.Where(p => p.Receipt!.ResidentId == residentId).GroupBy(p => p.ReceiptId!.Value).Select(g => new { g.Key, Sum = g.Sum(p => p.Amount) }).ToDictionaryAsync(g => g.Key, g => g.Sum);
        return rows.Select(r => new Open(r, r.Amount - used.GetValueOrDefault(r.Id))).Where(r => r.Left > 0).ToList();
    }

    // Uses a resident's advance for what they owe. Returns how much was used.
    public async Task<decimal> ApplyAdvance(int residentId, DateOnly? on = null)
    {
        var left = await Advance(residentId);
        if (left <= 0) return 0;
        var (open, next, used) = (await OpenReceipts(residentId), 0, 0m);
        foreach (var invoice in await Dues(residentId))
            for (var due = invoice.Balance; due > 0 && left > 0 && next < open.Count;)
            {
                var part = Math.Min(Math.Min(due, left), open[next].Left);
                Settle(open[next].Receipt, invoice.Id, part, on ?? Clock.Today, reference: "From advance");
                (due, left, used) = (due - part, left - part, used + part);
                open[next] = open[next] with { Left = open[next].Left - part };
                if (open[next].Left == 0) next++;
            }
        await db.SaveChangesAsync();
        return used;
    }

    // An invoice that became smaller than what was paid on it gives the difference back to the advance.
    public async Task ReleaseExcess(Invoice invoice)
    {
        var payments = await db.Payments.Include(p => p.Receipt).Where(p => p.InvoiceId == invoice.Id).ToListAsync();
        var excess = payments.Sum(p => p.Amount) - invoice.Amount;
        if (excess <= 0) return;
        foreach (var source in payments.Where(p => p.Receipt?.Status == "Completed").GroupBy(p => p.ReceiptId!.Value).OrderByDescending(g => g.Key))
        {
            var part = Math.Min(excess, source.Sum(p => p.Amount));
            if (part <= 0) continue;
            db.Payments.Add(new Payment { InvoiceId = invoice.Id, Amount = -part, Method = source.First().Method, PaidOn = Clock.Today, Reference = "Moved to advance", ReceiptId = source.Key });
            excess -= part;
            if (excess == 0) break;
        }
        // Money that came out of the deposit goes back into it. Someone who has left has no deposit any more.
        if (excess > 0)
        {
            var resident = await db.Residents.SingleAsync(r => r.Id == invoice.ResidentId);
            if (resident.Status != "Active" || payments.Where(p => p.Method == "Deposit" && p.ReceiptId == null).Sum(p => p.Amount) < excess) throw ApiException.Conflict("Part of this invoice was paid from the security deposit, so it cannot be reduced by that much.");
            db.Payments.Add(new Payment { InvoiceId = invoice.Id, Amount = -excess, Method = "Deposit", PaidOn = Clock.Today, Reference = "Returned to the deposit" });
            db.Ledger.Add(new DepositEntry { ResidentId = resident.Id, Kind = "Rent", Amount = -excess, OccurredOn = Clock.Today, Note = $"Returned from invoice #{invoice.Id}, which was reduced", UserId = User });
            resident.Deposit += excess;
        }
        await db.SaveChangesAsync();
    }

    // ---- Reversal ----

    // For a bounced cheque or a wrong entry. The original stays and a receipt for the opposite amount cancels it.
    public async Task<Receipt> Reverse(int id, string reason)
    {
        var receipt = await db.Receipts.SingleOrDefaultAsync(r => r.Id == id) ?? throw ApiException.NotFound("Receipt not found.");
        if (receipt.Status != "Completed") throw ApiException.Conflict("This payment has already been reversed.");
        if (receipt.GatewayPaymentId != null) throw ApiException.Conflict("Online payments are returned with a refund, not reversed.");
        var parts = await db.Payments.Where(p => p.ReceiptId == id).GroupBy(p => p.InvoiceId).Select(g => new { InvoiceId = g.Key, Amount = g.Sum(p => p.Amount) }).ToListAsync();
        var unused = receipt.Amount - parts.Sum(p => p.Amount);
        if (unused > 0 && await Advance(receipt.ResidentId) < unused) throw ApiException.Conflict("Part of this payment was already refunded. Cancel that refund first.");
        var reversal = new Receipt { ResidentId = receipt.ResidentId, PropertyId = receipt.PropertyId, Amount = -receipt.Amount, Method = receipt.Method, ReceivedOn = Clock.Today, Reference = receipt.Reference, Status = "Reversal", Source = receipt.Source, Note = reason.Trim(), ReversesId = id, UserId = User };
        // Frees the reference, so the correct entry can be made with it.
        (receipt.Status, receipt.ReferenceKey) = ("Reversed", null);
        if (await db.StatementLines.SingleOrDefaultAsync(l => l.ReceiptId == id) is { } line) (line.ReceiptId, line.Status) = (null, "Unmatched");
        (receipt.ReconciledAt, receipt.ReconciledByUserId) = (null, null);
        db.Receipts.Add(reversal);
        await db.SaveChangesAsync();
        foreach (var part in parts.Where(p => p.Amount != 0)) db.Payments.Add(new Payment { InvoiceId = part.InvoiceId, Amount = -part.Amount, Method = receipt.Method, PaidOn = Clock.Today, Reference = "Reversed", ReceiptId = reversal.Id });
        await db.SaveChangesAsync();
        audit.Details = RentRun.Short($"INR {receipt.Amount:0.00}: {reason.Trim()}", 300);
        logger.LogInformation("Receipt {ReceiptId} reversed by user {UserId}", id, tenant.UserId);
        return reversal;
    }

    // ---- Lists ----

    public IQueryable<ReceiptRow> List(ListQuery query, string? method)
    {
        var source = db.Receipts.AsNoTracking();
        if (query.PropertyId is { } property) source = source.Where(r => r.Resident!.Room!.PropertyId == property);
        if (query.ResidentId is { } resident) source = source.Where(r => r.ResidentId == resident);
        if (method is { Length: > 0 }) source = source.Where(r => r.Method == method);
        if (query.Status is { Length: > 0 } status) source = status switch { "Unreconciled" => source.Where(r => r.Status == "Completed" && r.ReconciledAt == null), "Online" => source.Where(r => r.GatewayPaymentId != null), _ => source.Where(r => r.Status == status) };
        if (query.From is { } from) source = source.Where(r => r.ReceivedOn >= from);
        if (query.To is { } to) source = source.Where(r => r.ReceivedOn <= to);
        if (query.Term is { } term) source = source.Where(r => r.Resident!.Name.ToLower().Contains(term) || r.Reference.ToLower().Contains(term) || r.GatewayPaymentId != null && r.GatewayPaymentId.ToLower().Contains(term));
        var rows = source.Select(r => new ReceiptRow
        {
            Id = r.Id, ResidentId = r.ResidentId, Resident = r.Resident!.Name, Property = r.Resident.Room!.Property!.Name, Amount = r.Amount, Method = r.Method, ReceivedOn = r.ReceivedOn, Reference = r.Reference.StartsWith(LegacyKeyPrefix) ? "" : r.Reference,
            Status = r.Status, Source = r.Source, Note = r.Note, Settled = db.Payments.Where(p => p.ReceiptId == r.Id).Sum(p => (decimal?)p.Amount) ?? 0m, Reconciled = r.ReconciledAt != null, RecordedBy = db.Users.Where(u => u.Id == r.UserId && u.TenantId == r.TenantId).Select(u => u.Name).FirstOrDefault()
        });
        return query.Sort switch
        {
            "resident" => rows.By(r => r.Resident, query.Descending).ThenByDescending(r => r.Id),
            "amount" => rows.By(r => r.Amount, query.Descending).ThenByDescending(r => r.Id),
            "method" => rows.By(r => r.Method, query.Descending).ThenByDescending(r => r.Id),
            "receivedOn" => rows.By(r => r.ReceivedOn, query.Descending).ThenByDescending(r => r.Id),
            _ => rows.OrderByDescending(r => r.Id)
        };
    }

    public async Task<object> Get(int id)
    {
        var row = await List(new ListQuery(), null).SingleOrDefaultAsync(r => r.Id == id) ?? throw ApiException.NotFound("Receipt not found.");
        return new
        {
            receipt = row,
            invoices = await db.Payments.AsNoTracking().Where(p => p.ReceiptId == id).OrderBy(p => p.Id).Select(p => new { p.Id, p.InvoiceId, p.Invoice!.Month, p.Invoice.Kind, p.Amount, p.PaidOn, p.Reference }).ToListAsync(),
            reversal = await db.Receipts.AsNoTracking().Where(r => r.ReversesId == id).Select(r => new { r.Id, r.ReceivedOn, r.Note }).SingleOrDefaultAsync()
        };
    }
}

public sealed class DueInvoice
{
    public int Id { get; init; }
    public string Month { get; init; } = "";
    public string Kind { get; init; } = "";
    public DateOnly DueDate { get; init; }
    public decimal Amount { get; init; }
    public decimal Balance { get; init; }
}
public sealed class ReceiptRow
{
    public int Id { get; init; }
    public int ResidentId { get; init; }
    public string Resident { get; init; } = "";
    public string Property { get; init; } = "";
    public decimal Amount { get; init; }
    public decimal Settled { get; init; }
    public string Method { get; init; } = "";
    public DateOnly ReceivedOn { get; init; }
    public string Reference { get; init; } = "";
    public string Status { get; init; } = "";
    public string Source { get; init; } = "";
    public string Note { get; init; } = "";
    public bool Reconciled { get; init; }
    public string? RecordedBy { get; init; }
}
public sealed record Allocation(int InvoiceId, decimal Amount);
public sealed record ReceiptRequest(int ResidentId, decimal Amount, [Required, MaxLength(20)] string Method, DateOnly ReceivedOn, [MaxLength(200)] string? Reference, [MaxLength(300)] string? Note = null, List<Allocation>? Allocations = null, bool AllowDuplicate = false);
public sealed record ReasonInput([Required, MaxLength(250)] string Reason);
