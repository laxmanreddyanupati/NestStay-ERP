using System.Text.Json.Serialization;

namespace NestStay.Domain;

// One dated entry on an invoice. Charges are positive, discounts and credit notes negative. The invoice's amount is
// always their sum. Lines are never changed or removed: a correction is another line.
public sealed class InvoiceLine : TenantEntity
{
    public int InvoiceId { get; set; }
    [JsonIgnore] public Invoice? Invoice { get; set; }
    public string Kind { get; set; } = "";
    public string Description { get; set; } = "";
    public decimal Amount { get; set; }
    // The day the charge belongs to, which decides the month it counts as revenue.
    public DateOnly OccurredOn { get; set; }
    public int? UserId { get; set; }
    // Unique per workspace, so a repeated job cannot add the same charge twice.
    public string? DedupeKey { get; set; }
}

// Money received from a resident. Payments say which invoices it settled; what is left over is their advance.
// A reversal is a second receipt for the negative amount.
// Money belongs to the property where the resident stayed when it was recorded. Moving to another property later does not move it.
public interface IPlacedMoney { int ResidentId { get; } int? PropertyId { get; set; } }

public sealed class Receipt : TenantEntity, IPlacedMoney
{
    public int? PropertyId { get; set; }
    public int ResidentId { get; set; }
    [JsonIgnore] public Resident? Resident { get; set; }
    public decimal Amount { get; set; }
    public string Method { get; set; } = "";
    public string Reference { get; set; } = "";
    // The reference in a form that can be compared. Unique, unless staff confirmed that a repeat is genuine.
    public string? ReferenceKey { get; set; }
    public DateOnly ReceivedOn { get; set; }
    // Completed, Reversed, or Reversal for the entry that undoes one.
    public string Status { get; set; } = "Completed";
    public string Source { get; set; } = "Staff";
    public string Note { get; set; } = "";
    public int? UserId { get; set; }
    [JsonIgnore] public string? IdempotencyKey { get; set; }
    public string? GatewayPaymentId { get; set; }
    public int? ReversesId { get; set; }
    public DateTimeOffset? ReconciledAt { get; set; }
    public int? ReconciledByUserId { get; set; }
    // The payment this was made from when receipts were introduced.
    [JsonIgnore] public int? SourcePaymentId { get; set; }
}

// Something added to a resident's rent invoices: a service, a one-off charge, or a discount.
public sealed class BillingItem : TenantEntity
{
    public int ResidentId { get; set; }
    public string Kind { get; set; } = "";
    public string Description { get; set; } = "";
    public string Mode { get; set; } = "Amount";
    public decimal Amount { get; set; }
    public bool Recurring { get; set; }
    public DateOnly StartsOn { get; set; }
    public DateOnly? EndsOn { get; set; }
    // The invoice a one-off item went on.
    public int? InvoiceId { get; set; }
    public DateTimeOffset? CancelledAt { get; set; }
    public int? UserId { get; set; }
}

public sealed class Refund : TenantEntity, IPlacedMoney
{
    public int? PropertyId { get; set; }
    public int ResidentId { get; set; }
    [JsonIgnore] public Resident? Resident { get; set; }
    // Deposit or Advance.
    public string Source { get; set; } = "";
    public decimal Amount { get; set; }
    // Requested, Approved, Processing, Paid, Rejected or Cancelled.
    public string Status { get; set; } = "Requested";
    public string Reason { get; set; } = "";
    public string Method { get; set; } = "";
    public string Reference { get; set; } = "";
    public string Note { get; set; } = "";
    public int? RequestedByUserId { get; set; }
    public int? DecidedByUserId { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public DateOnly? PaidOn { get; set; }
    public int? SettlementId { get; set; }
    public int? ReceiptId { get; set; }
    public string? GatewayRefundId { get; set; }
    [JsonIgnore] public string? IdempotencyKey { get; set; }
}

// A resident's final account. Figures are worked out, approved, and posted once when the checkout is completed.
public sealed class Settlement : TenantEntity
{
    public int ResidentId { get; set; }
    [JsonIgnore] public Resident? Resident { get; set; }
    public DateOnly CheckoutOn { get; set; }
    // Draft, Approved, Completed or Cancelled.
    public string Status { get; set; } = "Draft";
    public string InputJson { get; set; } = "{}";
    // The lines shown to the owner, kept exactly as they were approved and completed.
    public string LinesJson { get; set; } = "[]";
    public decimal Charges { get; set; }
    public decimal Credits { get; set; }
    public decimal DepositHeld { get; set; }
    public decimal Payable { get; set; }
    public decimal Refundable { get; set; }
    public int? PreparedByUserId { get; set; }
    public int? ApprovedByUserId { get; set; }
    public DateTimeOffset? ApprovedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
}

public sealed class Meter : TenantEntity
{
    public int PropertyId { get; set; }
    // Room: shared by the room. Individual: one bed. Property: shared by everyone. Common: paid by the property.
    public string Scope { get; set; } = "Room";
    public int? RoomId { get; set; }
    public int? Bed { get; set; }
    public string Name { get; set; } = "";
    public string Serial { get; set; } = "";
    // Equal, or Days for a share that follows the days each person lived there.
    public string Sharing { get; set; } = "Days";
    public decimal Rate { get; set; }
    public decimal FixedCharge { get; set; }
    public decimal StartReading { get; set; }
    public DateOnly StartOn { get; set; }
    public bool IsArchived { get; set; }
}

public sealed class MeterReading : TenantEntity
{
    public int MeterId { get; set; }
    [JsonIgnore] public Meter? Meter { get; set; }
    // The day after the previous reading, and the day of this one.
    public DateOnly FromOn { get; set; }
    public DateOnly ReadOn { get; set; }
    public decimal Previous { get; set; }
    public decimal Current { get; set; }
    public decimal Rate { get; set; }
    public decimal FixedCharge { get; set; }
    public decimal Amount { get; set; }
    // Recorded, Billed or Cancelled.
    public string Status { get; set; } = "Recorded";
    public string Note { get; set; } = "";
    public int? UserId { get; set; }
    public DateTimeOffset? BilledAt { get; set; }
}

public sealed class ElectricityShare : TenantEntity
{
    public int ReadingId { get; set; }
    public int ResidentId { get; set; }
    public int Days { get; set; }
    public decimal Units { get; set; }
    public decimal Amount { get; set; }
    // Null when the person had already left, so the property carries their share.
    public int? InvoiceId { get; set; }
}

// The typed half of an "expenses" or "income" record.
public sealed class BookEntry : TenantEntity
{
    public int RecordId { get; set; }
    // Income or Expense.
    public string Direction { get; set; } = "";
    public string Category { get; set; } = "";
    public decimal Amount { get; set; }
    public string Method { get; set; } = "";
    public string PaidTo { get; set; } = "";
    public int? ApprovedByUserId { get; set; }
    public DateTimeOffset? ApprovedAt { get; set; }
    // "rec:5:2027-01" for the January entry of recurring expense 5. Unique.
    public string? RecurrenceKey { get; set; }
    // What the money was for, such as "complaint" 12. Empty for an entry typed in by hand.
    public string Source { get; set; } = "";
    public int? SourceId { get; set; }
}

public sealed class RecurringExpense : TenantEntity
{
    public int? PropertyId { get; set; }
    public string Category { get; set; } = "";
    public string Subject { get; set; } = "";
    public decimal Amount { get; set; }
    public string Method { get; set; } = "";
    public string PaidTo { get; set; } = "";
    public int DayOfMonth { get; set; } = 1;
    public DateOnly StartsOn { get; set; }
    public DateOnly? EndsOn { get; set; }
}

// A workspace's own payment gateway account. Secrets are encrypted and never returned.
public sealed class GatewayAccount : TenantEntity
{
    public string Provider { get; set; } = "Razorpay";
    public string KeyId { get; set; } = "";
    [JsonIgnore] public string SecretProtected { get; set; } = "";
    [JsonIgnore] public string WebhookSecretProtected { get; set; } = "";
    // Identifies the workspace in the webhook's address. The signature is what proves who sent it.
    public string WebhookKey { get; set; } = "";
    public bool IsEnabled { get; set; }
}

// An attempt to pay online. Only a payment confirmed by the provider turns it into a receipt.
public sealed class PaymentOrder : TenantEntity
{
    public int ResidentId { get; set; }
    [JsonIgnore] public Resident? Resident { get; set; }
    public decimal Amount { get; set; }
    public string InvoiceIdsJson { get; set; } = "[]";
    // Created, Paid, Failed, Cancelled or Review.
    public string Status { get; set; } = "Created";
    public string? ProviderOrderId { get; set; }
    public string? ProviderPaymentId { get; set; }
    public string Problem { get; set; } = "";
    public int? ReceiptId { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    [JsonIgnore] public string? IdempotencyKey { get; set; }
}

// Each provider message, once. The unique event id makes a repeated delivery harmless.
public sealed class GatewayEvent : TenantEntity
{
    public string EventId { get; set; } = "";
    public string Type { get; set; } = "";
    // Processed, Ignored or Unmatched.
    public string Status { get; set; } = "";
    public string? ProviderOrderId { get; set; }
    public string? ProviderPaymentId { get; set; }
    public decimal Amount { get; set; }
    public string Note { get; set; } = "";
}

// A credit on an imported bank or UPI statement.
public sealed class StatementLine : TenantEntity
{
    public int BatchId { get; set; }
    public DateOnly PostedOn { get; set; }
    public decimal Amount { get; set; }
    public string Reference { get; set; } = "";
    public string Description { get; set; } = "";
    // Unique, so importing overlapping statements does not repeat a line.
    public string LineKey { get; set; } = "";
    // Unmatched, Matched or Ignored.
    public string Status { get; set; } = "Unmatched";
    public int? ReceiptId { get; set; }
    public string Note { get; set; } = "";
    public int? UserId { get; set; }
}
