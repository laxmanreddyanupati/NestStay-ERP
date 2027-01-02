namespace NestStay.Domain;

// A named level of a building. Rooms keep their level number; a level without a row here uses its default name.
public sealed class Floor : TenantEntity
{
    public int PropertyId { get; set; }
    public int Level { get; set; }
    public string Name { get; set; } = "";
    public bool IsArchived { get; set; }
}

// Only for beds that differ from their room: a label of their own, or a price of their own.
public sealed class BedProfile : TenantEntity
{
    public int RoomId { get; set; }
    public int Bed { get; set; }
    public string Label { get; set; } = "";
    public decimal? Rent { get; set; }
}

// Who had which bed, from when until when and at what rent. A row without an end is the current one, and a unique
// index allows one of those per bed and per resident.
public sealed class Occupancy : TenantEntity
{
    public int ResidentId { get; set; }
    public int RoomId { get; set; }
    public int Bed { get; set; }
    public DateOnly FromDate { get; set; }
    public DateOnly? ToDate { get; set; }
    public decimal Rent { get; set; }
    public string Reason { get; set; } = "";
}

// The typed half of a "transfers" record: where from, where to, when, and the money agreed at the time.
public sealed class TransferDetail : TenantEntity
{
    public int RecordId { get; set; }
    public int ResidentId { get; set; }
    public int FromRoomId { get; set; }
    public int FromBed { get; set; }
    public int ToRoomId { get; set; }
    public int ToBed { get; set; }
    public DateOnly EffectiveOn { get; set; }
    public decimal OldRent { get; set; }
    public decimal NewRent { get; set; }
    public decimal DepositDifference { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
}

public sealed class ResidentNote : TenantEntity
{
    public int ResidentId { get; set; }
    public string Text { get; set; } = "";
    public bool OwnerOnly { get; set; }
    public int? UserId { get; set; }
}

// What happened to a booking, transfer or move-out record, and who did it.
public sealed class RecordEvent : TenantEntity
{
    public int RecordId { get; set; }
    public string Kind { get; set; } = "";
    public string FromStatus { get; set; } = "";
    public string ToStatus { get; set; } = "";
    public string Note { get; set; } = "";
    public int? UserId { get; set; }
}
