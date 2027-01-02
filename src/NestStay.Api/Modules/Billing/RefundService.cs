using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Billing;

// Money going back to a resident: asked for, approved by the owner, then paid once. The amount is set aside from the
// moment it is asked for, so two refunds can never promise the same money.
public sealed class RefundService(NestStayDbContext db, ReceiptService receipts, DepositService deposits, ITenantContext tenant, AuditScope audit, ILogger<RefundService> logger)
{
    int? User => tenant.UserId == 0 ? null : tenant.UserId;
    bool IsOwner => StaffPermissions.IsOwner(tenant.Role);

    public async Task<Refund> Find(int id) => await db.Refunds.SingleOrDefaultAsync(r => r.Id == id) ?? throw ApiException.NotFound("Refund not found.");

    public async Task<object> Request(RefundRequest input, string? key)
    {
        if (key != null && await db.Refunds.AsNoTracking().SingleOrDefaultAsync(r => r.IdempotencyKey == key) is { } prior)
            return prior.ResidentId == input.ResidentId && prior.Amount == input.Amount ? new { prior.Id, prior.Status } : throw ApiException.Conflict("This Idempotency-Key was used for a different refund.");
        if (input.Source is not ("Deposit" or "Advance")) throw ApiException.Invalid("Refund the deposit or the advance.");
        if (!Money.Valid(input.Amount) || input.Amount <= 0) throw ApiException.Invalid("Enter an amount with up to two decimal places.");
        var resident = await db.Residents.SingleOrDefaultAsync(r => r.Id == input.ResidentId) ?? throw ApiException.NotFound("Resident not found.");
        if (input.Source == "Deposit" && resident.Status != "Active") throw ApiException.Conflict("The deposit of someone who has left is returned through their final settlement.");
        if (await db.Settlements.AnyAsync(s => s.ResidentId == resident.Id && (s.Status == "Draft" || s.Status == "Approved"))) throw ApiException.Conflict("A final settlement is open for this resident and already includes this money.");
        var available = input.Source == "Deposit" ? await deposits.Available(resident) : await receipts.Advance(resident.Id);
        if (input.Amount > available) throw ApiException.Invalid($"Only INR {Math.Max(0, available):0.00} is available to refund.");
        if (input.ReceiptId is { } receiptId)
        {
            var online = await db.Receipts.SingleOrDefaultAsync(r => r.Id == receiptId && r.ResidentId == resident.Id && r.GatewayPaymentId != null && r.Status == "Completed") ?? throw ApiException.Invalid("Choose an online payment of this resident.");
            var back = await db.Refunds.Where(r => r.ReceiptId == receiptId && !ReceiptService.DeadRefunds.Contains(r.Status)).SumAsync(r => (decimal?)r.Amount) ?? 0m;
            if (input.Source != "Advance" || input.Amount > online.Amount - back) throw ApiException.Invalid("An online refund comes from the advance and cannot be more than that payment.");
        }
        var refund = new Refund { ResidentId = resident.Id, Source = input.Source, Amount = input.Amount, Reason = input.Reason.Trim(), ReceiptId = input.ReceiptId, RequestedByUserId = User, IdempotencyKey = key };
        db.Refunds.Add(refund);
        await db.SaveChangesAsync();
        audit.EntityId = refund.Id;
        audit.Details = $"{refund.Source} INR {refund.Amount:0.00}";
        return new { refund.Id, refund.Status };
    }

    public async Task<object> Decide(int id, string action, string? note)
    {
        var refund = await Find(id);
        if (action != "cancel" && !IsOwner) throw ApiException.Forbidden("Only the owner can decide on a refund.");
        var allowed = action switch { "approve" or "reject" => refund.Status == "Requested", "cancel" => refund.Status is "Requested" or "Approved", _ => throw ApiException.NotFound() };
        if (!allowed) throw ApiException.Conflict($"This refund is already {refund.Status.ToLowerInvariant()}.");
        // What a finished settlement promised is owed to the resident. It can be paid, not taken back.
        if (action == "cancel" && refund.SettlementId != null) throw ApiException.Conflict("This refund is part of a completed settlement and must be paid.");
        if (action == "cancel" && refund.Status == "Approved" && !IsOwner) throw ApiException.Forbidden("Only the owner can cancel an approved refund.");
        if (action == "reject" && string.IsNullOrWhiteSpace(note)) throw ApiException.Invalid("Give a reason.");
        refund.Status = action switch { "approve" => "Approved", "reject" => "Rejected", _ => "Cancelled" };
        (refund.DecidedByUserId, refund.DecidedAt, refund.Note) = (User, DateTimeOffset.UtcNow, note?.Trim() ?? "");
        await db.SaveChangesAsync();
        audit.Details = $"{refund.Status}, INR {refund.Amount:0.00}";
        return new { refund.Id, refund.Status };
    }

    // Staff paid the resident in cash or by transfer.
    public async Task<object> Pay(int id, RefundPayment input)
    {
        var refund = await Find(id);
        if (refund.Status != "Approved") throw ApiException.Conflict(refund.Status == "Requested" ? "The owner has not approved this refund yet." : $"This refund is already {refund.Status.ToLowerInvariant()}.");
        if (!ReceiptService.Methods.Contains(input.Method)) throw ApiException.Invalid("Choose UPI, Cash, Bank transfer or Card.");
        if (input.PaidOn == default || input.PaidOn > Clock.Today) throw ApiException.Invalid("The payment date cannot be in the future.");
        refund.Method = input.Method;
        await Paid(refund, input.PaidOn, input.Reference?.Trim() ?? "");
        audit.Details = $"INR {refund.Amount:0.00} by {refund.Method}";
        return new { refund.Id, refund.Status };
    }

    // The only place a refund becomes paid. The unique RefundId on the deposit ledger stops it from counting twice.
    public async Task Paid(Refund refund, DateOnly on, string reference)
    {
        if (refund.Status is not ("Approved" or "Processing")) throw ApiException.Conflict($"This refund is already {refund.Status.ToLowerInvariant()}.");
        (refund.Status, refund.PaidOn, refund.Reference) = ("Paid", on, reference);
        if (refund.Source == "Deposit")
        {
            deposits.Entry(refund.ResidentId, "Refund", refund.Amount, on, refund.Method, reference, refund.Reason, refundId: refund.Id);
            // Someone who has left keeps the figures agreed at checkout.
            if (await db.Residents.SingleOrDefaultAsync(r => r.Id == refund.ResidentId && r.Status == "Active") is { } resident) resident.Deposit -= refund.Amount;
        }
        await db.SaveChangesAsync();
        logger.LogInformation("Refund {RefundId} paid by user {UserId}", refund.Id, tenant.UserId);
    }

    public IQueryable<RefundRow> List(ListQuery query)
    {
        var source = db.Refunds.AsNoTracking();
        if (query.PropertyId is { } property) source = source.Where(r => r.Resident!.Room!.PropertyId == property);
        if (query.ResidentId is { } resident) source = source.Where(r => r.ResidentId == resident);
        if (query.Status is { Length: > 0 } status) source = status == "Open" ? source.Where(r => DepositService.Waiting.Contains(r.Status)) : source.Where(r => r.Status == status);
        if (query.From is { } from) source = source.Where(r => r.PaidOn >= from);
        if (query.To is { } to) source = source.Where(r => r.PaidOn <= to);
        if (query.Term is { } term) source = source.Where(r => r.Resident!.Name.ToLower().Contains(term) || r.Reference.ToLower().Contains(term));
        var rows = source.Select(r => new RefundRow
        {
            Id = r.Id, ResidentId = r.ResidentId, Resident = r.Resident!.Name, Property = r.Resident.Room!.Property!.Name, Source = r.Source, Amount = r.Amount, Status = r.Status, Reason = r.Reason, Method = r.Method, Reference = r.Reference, Note = r.Note, PaidOn = r.PaidOn,
            CreatedAt = r.CreatedAt, SettlementId = r.SettlementId, Online = r.ReceiptId != null, RequestedBy = db.Users.Where(u => u.Id == r.RequestedByUserId && u.TenantId == r.TenantId).Select(u => u.Name).FirstOrDefault(), DecidedBy = db.Users.Where(u => u.Id == r.DecidedByUserId && u.TenantId == r.TenantId).Select(u => u.Name).FirstOrDefault()
        });
        return query.Sort switch
        {
            "resident" => rows.By(r => r.Resident, query.Descending).ThenByDescending(r => r.Id), "amount" => rows.By(r => r.Amount, query.Descending).ThenByDescending(r => r.Id), "status" => rows.By(r => r.Status, query.Descending).ThenByDescending(r => r.Id),
            "paidOn" => rows.By(r => r.PaidOn, query.Descending).ThenByDescending(r => r.Id), _ => rows.OrderByDescending(r => r.Id)
        };
    }
}

public sealed class RefundRow
{
    public int Id { get; init; }
    public int ResidentId { get; init; }
    public string Resident { get; init; } = "";
    public string Property { get; init; } = "";
    public string Source { get; init; } = "";
    public decimal Amount { get; init; }
    public string Status { get; init; } = "";
    public string Reason { get; init; } = "";
    public string Method { get; init; } = "";
    public string Reference { get; init; } = "";
    public string Note { get; init; } = "";
    public DateOnly? PaidOn { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public int? SettlementId { get; init; }
    public bool Online { get; init; }
    public string? RequestedBy { get; init; }
    public string? DecidedBy { get; init; }
}
public sealed record RefundRequest(int ResidentId, [Required, MaxLength(10)] string Source, decimal Amount, [Required, MaxLength(250)] string Reason, int? ReceiptId = null);
public sealed record RefundPayment([Required, MaxLength(20)] string Method, DateOnly PaidOn, [MaxLength(200)] string? Reference);
