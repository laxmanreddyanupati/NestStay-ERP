namespace NestStay.Domain;

// Tracks the work behind a "complaints" record. The record keeps the description and status.
public sealed class MaintenanceTicket : TenantEntity
{
    public int RecordId { get; set; }
    public int? AssigneeUserId { get; set; }
    public string AssigneeName { get; set; } = "";
    public DateTimeOffset? AssignedAt { get; set; }
    public DateTimeOffset DueAt { get; set; }
    public DateTimeOffset? EscalatedAt { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
    public int? ResolvedByUserId { get; set; }
    public string ResolutionNote { get; set; } = "";
    public int ReopenedCount { get; set; }
    public string Category { get; set; } = "";
    public string Subcategory { get; set; } = "";
    public int? RoomId { get; set; }
    public int? Bed { get; set; }
    public int? AssetId { get; set; }
    // The resident agreed that it is fixed, or nobody objected in time.
    public DateTimeOffset? ClosedAt { get; set; }
    public int? Rating { get; set; }
    public string Feedback { get; set; } = "";
}

public sealed class MaintenanceEvent : TenantEntity
{
    public int RecordId { get; set; }
    public string Kind { get; set; } = "";
    public string Note { get; set; } = "";
    public int? UserId { get; set; }
    // For staff only. Residents never see it.
    public bool IsInternal { get; set; }
}
