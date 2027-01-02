using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Billing;

// Security deposits. This is the resident's money, held by the property: it is never counted as income until a
// deduction is made from it, and every change is an entry in the deposit ledger.
public sealed class DepositService(NestStayDbContext db, ReceiptService receipts, ITenantContext tenant, AuditScope audit)
{
    public static readonly string[] Waiting = ["Requested", "Approved", "Processing"];
    int? User => tenant.UserId == 0 ? null : tenant.UserId;

    async Task<Resident> Active(int id) => await db.Residents.SingleOrDefaultAsync(r => r.Id == id && r.Status == "Active") ?? throw ApiException.NotFound("Resident not found.");

    // Held, less what is already promised back.
    public async Task<decimal> Available(Resident resident) => resident.Status != "Active" ? 0 : resident.Deposit - (await db.Refunds.Where(r => r.ResidentId == resident.Id && r.Source == "Deposit" && Waiting.Contains(r.Status)).SumAsync(r => (decimal?)r.Amount) ?? 0m);

    public IQueryable<DepositRow> Rows(ListQuery query)
    {
        var source = db.Residents.AsNoTracking();
        if (query.PropertyId is { } property) source = source.Where(r => r.Room!.PropertyId == property);
        if (query.ResidentId is { } id) source = source.Where(r => r.Id == id);
        if (query.Term is { } term) source = source.Where(r => r.Name.ToLower().Contains(term) || r.Room!.Number.ToLower().Contains(term));
        var rows = source.Select(r => new DepositRow
        {
            Id = r.Id, Resident = r.Name, Property = r.Room!.Property!.Name, Room = r.Room.Number, Status = r.Status, Agreed = r.DepositAgreed,
            Collected = db.Ledger.Where(e => e.ResidentId == r.Id && e.Kind == "Collection").Sum(e => (decimal?)e.Amount) ?? 0m, Damage = db.Ledger.Where(e => e.ResidentId == r.Id && e.Kind == "Damage").Sum(e => (decimal?)e.Amount) ?? 0m,
            UsedForDues = db.Ledger.Where(e => e.ResidentId == r.Id && e.Kind == "Rent").Sum(e => (decimal?)e.Amount) ?? 0m, Refunded = db.Ledger.Where(e => e.ResidentId == r.Id && e.Kind == "Refund").Sum(e => (decimal?)e.Amount) ?? 0m,
            RefundWaiting = db.Refunds.Where(f => f.ResidentId == r.Id && f.Source == "Deposit" && Waiting.Contains(f.Status)).Sum(f => (decimal?)f.Amount) ?? 0m, Recorded = r.Deposit
        });
        // A resident who left without money owed to them has no deposit to show.
        rows = query.Status switch
        {
            "Held" or null or "" => rows.Where(r => r.Status == "Active" && r.Recorded > 0 || r.RefundWaiting > 0),
            "Short" => rows.Where(r => r.Status == "Active" && r.Agreed > r.Recorded), "None" => rows.Where(r => r.Status == "Active" && r.Recorded == 0), "Returned" => rows.Where(r => r.Refunded > 0), _ => rows
        };
        return query.Sort switch
        {
            "collected" => rows.By(r => r.Collected, query.Descending).ThenBy(r => r.Id), "held" => rows.By(r => r.Recorded, query.Descending).ThenBy(r => r.Id), "property" => rows.By(r => r.Property, query.Descending).ThenBy(r => r.Resident),
            _ => rows.By(r => r.Resident, query.Descending).ThenBy(r => r.Id)
        };
    }

    public async Task<Resident> Collect(int id, DepositCollection input, string? key)
    {
        var resident = await Active(id);
        if (key != null && await db.Ledger.AsNoTracking().SingleOrDefaultAsync(x => x.IdempotencyKey == key) is { } prior)
            return prior.ResidentId == id && prior.Amount == input.Amount ? resident : throw ApiException.Conflict("This Idempotency-Key was used for a different collection.");
        if (!Money.Valid(input.Amount) || input.Amount == 0 || !Money.Valid(resident.Deposit + input.Amount)) throw ApiException.Invalid("Invalid collection");
        if (input.Method is { Length: > 0 } && !ReceiptService.Methods.Contains(input.Method)) throw ApiException.Invalid("Choose UPI, Cash, Bank transfer or Card.");
        var on = input.ReceivedOn ?? Clock.Today;
        if (on > Clock.Today || on == default) throw ApiException.Invalid("The date cannot be in the future.");
        resident.Deposit += input.Amount;
        Entry(id, "Collection", input.Amount, on, input.Method ?? "", input.Reference, input.Note, key);
        await db.SaveChangesAsync();
        audit.Details = $"INR {input.Amount:0.00}";
        return resident;
    }

    public DepositEntry Entry(int residentId, string kind, decimal amount, DateOnly on, string method = "", string? reference = null, string? note = null, string? key = null, int? refundId = null)
    {
        var entry = new DepositEntry { ResidentId = residentId, Kind = kind, Amount = amount, OccurredOn = on, Method = method, Reference = reference?.Trim() ?? "", Note = note?.Trim() ?? "", IdempotencyKey = key, RefundId = refundId, UserId = User };
        db.Ledger.Add(entry);
        return entry;
    }

    // Damage agreed by the owner while the resident is still staying.
    public async Task<object> Deduct(int id, DeductionRequest input, string? key)
    {
        var resident = await Active(id);
        if (key != null && await db.Ledger.AsNoTracking().SingleOrDefaultAsync(x => x.IdempotencyKey == key) is { } prior)
            return prior.ResidentId == id && prior.Amount == input.Amount ? await Summary(id) : throw ApiException.Conflict("This Idempotency-Key was used for a different deduction.");
        if (!Money.Valid(input.Amount) || input.Amount <= 0) throw ApiException.Invalid("Enter an amount with up to two decimal places.");
        var available = await Available(resident);
        if (input.Amount > available) throw ApiException.Invalid($"Only INR {available:0.00} of the deposit is available.");
        resident.Deposit -= input.Amount;
        Entry(id, "Damage", input.Amount, Clock.Today, note: input.Reason, key: key);
        await db.SaveChangesAsync();
        audit.Details = RentRun.Short($"Damage INR {input.Amount:0.00}: {input.Reason.Trim()}", 300);
        return await Summary(id);
    }

    // Pays what is overdue from the deposit, oldest invoice first.
    public async Task<object> PayDues(int id, decimal amount, string reason)
    {
        var resident = await Active(id);
        await receipts.ApplyAdvance(id);
        var (due, available) = ((await receipts.Dues(id)).Sum(d => d.Balance), await Available(resident));
        if (!Money.Valid(amount) || amount <= 0) throw ApiException.Invalid("Enter an amount with up to two decimal places.");
        if (amount > due || amount > available) throw ApiException.Invalid($"Use up to INR {Math.Min(due, available):0.00}: that is what is owed and held.");
        await UseForDues(id, amount, Clock.Today, reason);
        resident.Deposit -= amount;
        await db.SaveChangesAsync();
        audit.Details = RentRun.Short($"Dues INR {amount:0.00}: {reason.Trim()}", 300);
        return await Summary(id);
    }

    public async Task UseForDues(int id, decimal amount, DateOnly on, string note)
    {
        if (amount <= 0) return;
        var left = amount;
        foreach (var invoice in await receipts.Dues(id))
        {
            if (left <= 0) break;
            var part = Math.Min(left, invoice.Balance);
            db.Payments.Add(new Payment { InvoiceId = invoice.Id, Amount = part, Method = "Deposit", PaidOn = on });
            left -= part;
        }
        if (left > 0) throw ApiException.Conflict("The amount owed changed. Check the figures again.");
        Entry(id, "Rent", amount, on, note: note);
        await db.SaveChangesAsync();
    }

    // Corrects an entry made by mistake. The entry stays and an equal, opposite one is added beside it.
    public async Task<object> Reverse(int entryId, string reason)
    {
        var entry = await db.Ledger.AsNoTracking().SingleOrDefaultAsync(e => e.Id == entryId) ?? throw ApiException.NotFound("Entry not found.");
        if (entry.Kind is not ("Collection" or "Damage") || entry.Amount <= 0) throw ApiException.Conflict("Only a collection or a damage deduction can be reversed.");
        var key = $"reverse:{entryId}";
        if (await db.Ledger.AnyAsync(e => e.IdempotencyKey == key)) throw ApiException.Conflict("This entry was already reversed.");
        var resident = await Active(entry.ResidentId);
        if (entry.Kind == "Collection" && await Available(resident) < entry.Amount) throw ApiException.Conflict("Part of this deposit has already been used or promised back.");
        resident.Deposit += entry.Kind == "Collection" ? -entry.Amount : entry.Amount;
        Entry(entry.ResidentId, entry.Kind, -entry.Amount, Clock.Today, entry.Method, entry.Reference, RentRun.Short($"Reverses entry #{entryId}: {reason.Trim()}", 300), key).PropertyId = entry.PropertyId;
        await db.SaveChangesAsync();
        audit.Details = RentRun.Short($"INR {entry.Amount:0.00}: {reason.Trim()}", 300);
        return await Summary(entry.ResidentId);
    }

    public async Task<object> Summary(int id)
    {
        var resident = await db.Residents.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id) ?? throw ApiException.NotFound("Resident not found.");
        return new
        {
            resident.Id, resident.Name, resident.Status, agreed = resident.DepositAgreed, held = resident.Status == "Active" ? resident.Deposit : 0, available = await Available(resident),
            entries = await db.Ledger.AsNoTracking().Where(e => e.ResidentId == id).OrderByDescending(e => e.Id).Select(e => new { e.Id, e.Kind, e.Amount, e.Method, e.Reference, e.Note, e.OccurredOn, e.CreatedAt, Reversed = db.Ledger.Any(x => x.IdempotencyKey == "reverse:" + e.Id) }).ToListAsync(),
            refunds = await db.Refunds.AsNoTracking().Where(r => r.ResidentId == id).OrderByDescending(r => r.Id).Select(r => new { r.Id, r.Source, r.Amount, r.Status, r.Reason, r.PaidOn, r.CreatedAt }).ToListAsync()
        };
    }
}

public sealed class DepositRow
{
    public int Id { get; init; }
    public string Resident { get; init; } = "";
    public string Property { get; init; } = "";
    public string Room { get; init; } = "";
    public string Status { get; init; } = "";
    public decimal? Agreed { get; init; }
    public decimal Collected { get; init; }
    public decimal Damage { get; init; }
    public decimal UsedForDues { get; init; }
    public decimal Refunded { get; init; }
    public decimal RefundWaiting { get; init; }
    public decimal Recorded { get; init; }
    public decimal Held => Status == "Active" ? Recorded : RefundWaiting;
}
public sealed record DepositCollection(decimal Amount, [MaxLength(20)] string? Method, DateOnly? ReceivedOn, [MaxLength(200)] string? Reference, [MaxLength(300)] string? Note = null);
public sealed record DeductionRequest(decimal Amount, [Required, MaxLength(250)] string Reason);
