namespace NestStay.Domain;

// An unrestricted bed needs no row. Occupancy comes from active resident assignments.
public sealed class BedHold : TenantEntity
{
    public int RoomId { get; set; }
    public int Bed { get; set; }
    public string Status { get; set; } = "";
    public string Note { get; set; } = "";
    // A hold past this moment no longer counts anywhere. A background job then removes the row.
    public DateTimeOffset? ExpiresAt { get; set; }
    // What the bed is held for, when it is more than a note.
    public int? RecordId { get; set; }
    public int? OnboardingId { get; set; }
}

public sealed class BedEvent : TenantEntity
{
    public int RoomId { get; set; }
    public int Bed { get; set; }
    public string Action { get; set; } = "";
    public int? ResidentId { get; set; }
    public string? ResidentName { get; set; }
    public string Note { get; set; } = "";
}
