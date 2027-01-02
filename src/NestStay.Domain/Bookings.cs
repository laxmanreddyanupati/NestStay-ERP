namespace NestStay.Domain;

// The typed half of a "bookings" record. The record keeps the contact details and the stage.
public sealed class BookingDetail : TenantEntity
{
    public int RecordId { get; set; }
    // Last ten digits and lower-case address, so the same person is recognised however they typed it.
    public string PhoneKey { get; set; } = "";
    public string EmailKey { get; set; } = "";
    public string Cooling { get; set; } = "";
    public decimal? Budget { get; set; }
    public string Source { get; set; } = "";
    public int? AssigneeUserId { get; set; }
    public DateOnly? FollowUpOn { get; set; }
    public DateTimeOffset? VisitAt { get; set; }
    public string CloseReason { get; set; } = "";
    public int? ResidentId { get; set; }
    public DateTimeOffset? ConvertedAt { get; set; }
    // The day the waiting list last told staff that a bed suits this person.
    public DateOnly? MatchedOn { get; set; }
}

// Money taken before admission. It becomes part of the deposit at check-in, or is refunded.
public sealed class BookingAdvance : TenantEntity
{
    public int RecordId { get; set; }
    public decimal Amount { get; set; }
    public string Method { get; set; } = "";
    public DateOnly PaidOn { get; set; }
    public string Reference { get; set; } = "";
    public string Status { get; set; } = "Held";
    public DateOnly? RefundedOn { get; set; }
    public string? IdempotencyKey { get; set; }
}
