using Microsoft.AspNetCore.Identity;
using System.Text.Json.Serialization;
namespace NestStay.Domain;

public abstract class TenantEntity { public int Id { get; set; } public int TenantId { get; set; } public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow; }
public sealed class Tenant { public int Id { get; set; } public string Name { get; set; } = ""; public string Slug { get; set; } = ""; }
public sealed class AppUser : IdentityUser<int> { public int TenantId { get; set; } public int? ResidentId { get; set; } public bool MustChangePassword {get;set;} public string Name { get; set; } = ""; public string Role { get; set; } = "Owner"; [JsonIgnore] public Resident? Resident { get; set; } }
public sealed class Property : TenantEntity { public bool IsArchived {get;set;} public string Name { get; set; } = ""; public string Location { get; set; } = ""; public string Gender { get; set; } = "Co-living"; [JsonIgnore] public ICollection<Room> Rooms { get; set; } = []; }
public sealed class Room : TenantEntity {
    public string Side { get; set; } = "Auto";
    public int Position { get; set; }
    public string Layout { get; set; } = "Auto";
    public string Amenities { get; set; } = "";
    [JsonIgnore] public string PhotosJson { get; set; } = "[]";
    public bool IsArchived {get;set;} public int PropertyId { get; set; } [JsonIgnore] public Property? Property { get; set; } public string Number { get; set; } = ""; public int Floor { get; set; } public int Capacity { get; set; } public decimal Rent { get; set; } public bool IsAc { get; set; } [JsonIgnore] public ICollection<Resident> Residents { get; set; } = []; }
public sealed class Resident : TenantEntity {
    public DateOnly? ExpectedVacating { get; set; }
    public string? PhotoUrl { get; set; }
    public string Name { get; set; } = ""; public string Phone { get; set; } = ""; public string? Email { get; set; } public int? RoomId { get; set; } [JsonIgnore] public Room? Room { get; set; } public int? Bed { get; set; } public DateOnly JoinedOn { get; set; } public decimal Rent { get; set; } public decimal Deposit { get; set; } public string Status { get; set; } = "Active"; public string Organization { get; set; } = ""; public string EmergencyContact { get; set; } = ""; public DateOnly? CheckoutDate { get; set; } public decimal Damage {get;set;} public decimal ApplyRent {get;set;} public decimal Refund { get; set; } [JsonIgnore] public AppUser? User { get; set; } }
public sealed class ResidentDocument : TenantEntity {
 public int ResidentId { get; set; } public Resident? Resident { get; set; }
 public string DocumentType { get; set; } = "Supporting"; public string FileName { get; set; } = "";
 public string ContentType { get; set; } = "application/octet-stream"; public long SizeBytes { get; set; }
 public byte[] Content { get; set; } = []; public string Status { get; set; } = "Pending";
 public string VerificationNotes { get; set; } = ""; public int? UploadedByUserId { get; set; }
 public DateTimeOffset? VerifiedAt { get; set; } public int? VerifiedByUserId { get; set; }
 public int? ReplacedDocumentId { get; set; } public bool IsCurrent { get; set; } = true;
}
public sealed class Invoice : TenantEntity { public int ResidentId { get; set; } public Resident? Resident { get; set; } public string Month { get; set; } = ""; public DateOnly DueDate { get; set; } public decimal Amount { get; set; } public ICollection<Payment> Payments { get; set; } = []; }
public sealed class Payment : TenantEntity { public int InvoiceId { get; set; } [JsonIgnore] public Invoice? Invoice { get; set; } public decimal Amount { get; set; } public string Method { get; set; } = "UPI"; public DateOnly PaidOn { get; set; } public string Reference { get; set; } = ""; }
public sealed class OperationalRecord : TenantEntity { public int? PropertyId { get; set; } public string Module { get; set; } = ""; public int? ResidentId { get; set; } public string DataJson { get; set; } = "{}"; public string Status { get; set; } = "Open"; public DateOnly RecordDate { get; set; } }
public sealed class RefreshToken { public int Id { get; set; } public int UserId { get; set; } public AppUser? User { get; set; } public string TokenHash { get; set; } = ""; public DateTimeOffset ExpiresAt { get; set; } public DateTimeOffset? RevokedAt { get; set; } }
public sealed class AuditEntry : TenantEntity { public int? UserId { get; set; } public string Action { get; set; } = ""; public string Entity { get; set; } = ""; public int? EntityId { get; set; } public string Details { get; set; } = ""; }
public sealed class DepositEntry : TenantEntity {
 public int ResidentId {get;set;}
 public string Kind {get;set;}="";
 public decimal Amount {get;set;}
}
