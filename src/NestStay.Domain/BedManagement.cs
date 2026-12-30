namespace NestStay.Domain;

// An unrestricted bed needs no row. Occupancy comes from active resident assignments.
public sealed class BedHold : TenantEntity
{
    public int RoomId { get; set; }
    public int Bed { get; set; }
    public string Status { get; set; } = "";
    public string Note { get; set; } = "";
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
