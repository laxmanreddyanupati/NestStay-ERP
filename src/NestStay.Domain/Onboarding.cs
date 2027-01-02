namespace NestStay.Domain;

// One invited person, from the link they receive to the day they move in.
public sealed class Onboarding : TenantEntity
{
    public int PropertyId { get; set; }
    public int? BookingId { get; set; }
    // The link's token is never stored, only its hash.
    public string TokenHash { get; set; } = "";
    public DateTimeOffset ExpiresAt { get; set; }
    // Invited, Submitted, Under review, Changes requested, Approved, Bed allocated, Checked in, Rejected, Cancelled.
    public string Status { get; set; } = "Invited";
    public string Name { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Email { get; set; } = "";
    public DateOnly? DateOfBirth { get; set; }
    public string Address { get; set; } = "";
    public string Occupation { get; set; } = "";
    public string Organization { get; set; } = "";
    public string EmergencyName { get; set; } = "";
    public string EmergencyPhone { get; set; } = "";
    public string GuardianName { get; set; } = "";
    public string GuardianPhone { get; set; } = "";
    public DateOnly? JoiningOn { get; set; }
    public string RoomPreference { get; set; } = "";
    public DateTimeOffset? PolicyAcceptedAt { get; set; }
    public DateTimeOffset? SubmittedAt { get; set; }
    public string ReviewNote { get; set; } = "";
    public int? RoomId { get; set; }
    public int? Bed { get; set; }
    public int? ResidentId { get; set; }
}

public sealed class OnboardingDocument : TenantEntity
{
    public int OnboardingId { get; set; }
    public string DocumentType { get; set; } = "";
    public string FileName { get; set; } = "";
    public string ContentType { get; set; } = "";
    public long SizeBytes { get; set; }
    public string? StorageKey { get; set; }
    public byte[] Content { get; set; } = [];
    public string Status { get; set; } = "Pending";
    public string Note { get; set; } = "";
}

public sealed class OnboardingEvent : TenantEntity
{
    public int OnboardingId { get; set; }
    public string Status { get; set; } = "";
    public string Note { get; set; } = "";
    public int? UserId { get; set; }
}

// The owner's choice for one kind of document. Kinds without a row use the built-in defaults.
public sealed class DocumentRule : TenantEntity
{
    public string DocumentType { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public bool Required { get; set; }
}

public sealed class DocumentEvent : TenantEntity
{
    public int DocumentId { get; set; }
    public string Status { get; set; } = "";
    public string Note { get; set; } = "";
    public int? UserId { get; set; }
}
