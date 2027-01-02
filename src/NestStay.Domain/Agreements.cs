namespace NestStay.Domain;

public sealed class AgreementTemplate : TenantEntity
{
    public int PropertyId { get; set; }
    public int Revision { get; set; }
    public string Terms { get; set; } = "";
    public string Rules { get; set; } = "";
    public int NoticeDays { get; set; }
}

// Terms are immutable once issued. The private PDF and its record survive subsequent renewals.
public sealed class RentalAgreement : TenantEntity
{
    public int PropertyId { get; set; }
    public int ResidentId { get; set; }
    public int DocumentId { get; set; }
    public int Version { get; set; }
    public string Text { get; set; } = "";
    public DateOnly StartsOn { get; set; }
    public DateOnly EndsOn { get; set; }
    public string Status { get; set; } = "Awaiting resident";
    public DateTimeOffset? AcknowledgedAt { get; set; }
    public DateTimeOffset? ApprovedAt { get; set; }
    public DateTimeOffset? RenewalRequestedAt { get; set; }
}

// Provider references are random, generated here. Never persist identity numbers or a raw provider response.
public sealed class IdentityReview : TenantEntity
{
    public int PropertyId { get; set; }
    public int ResidentId { get; set; }
    public int ConsentedBy { get; set; }
    public string Consent { get; set; } = "";
    public int? DocumentId { get; set; }
    public string Method { get; set; } = "";
    public Guid Reference { get; set; } = Guid.NewGuid();
    public string Status { get; set; } = "";
    public DateTimeOffset? CompletedAt { get; set; }
}
