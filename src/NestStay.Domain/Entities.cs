using Microsoft.AspNetCore.Identity;
using System.Text.Json.Serialization;
namespace NestStay.Domain;

public abstract class TenantEntity { public int Id { get; set; } public int TenantId { get; set; } public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow; }
public sealed class Tenant { public int Id { get; set; } public string Name { get; set; } = ""; public string Slug { get; set; } = ""; }
public sealed class SignupChallenge
{
    public int Id { get; set; }
    public string Email { get; set; } = "";
    public string Name { get; set; } = "";
    public string Workspace { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public string TokenHash { get; set; } = "";
    public string Phone { get; set; } = "";
    public string PlanKey { get; set; } = "";
    public string ReferralCode { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? ConsumedAt { get; set; }
}
public sealed class AppUser : IdentityUser<int> { public int TenantId { get; set; } public int? ResidentId { get; set; } public bool MustChangePassword {get;set;} public DateTimeOffset? TemporaryPasswordUntil { get; set; } public string Name { get; set; } = ""; public string Role { get; set; } = "Owner"; [JsonIgnore] public Resident? Resident { get; set; } }
public sealed class Property : TenantEntity {
    public bool IsArchived {get;set;} public string Name { get; set; } = ""; public string Location { get; set; } = ""; public string Gender { get; set; } = "Co-living"; [JsonIgnore] public ICollection<Room> Rooms { get; set; } = [];
    // The address of the public page. Null until the owner sets one, and nothing is public until IsPublished.
    public string? Slug { get; set; } public bool IsPublished { get; set; }
    public string Description { get; set; } = ""; public string Phone { get; set; } = ""; public string Email { get; set; } = ""; public string WhatsApp { get; set; } = "";
    public string Address { get; set; } = ""; public string City { get; set; } = ""; public string State { get; set; } = ""; public string Pincode { get; set; } = ""; public string MapUrl { get; set; } = "";
    public string Amenities { get; set; } = ""; public string CheckInTime { get; set; } = ""; public string CheckOutTime { get; set; } = "";
    public int NoticeDays { get; set; } = 30; public string DepositPolicy { get; set; } = ""; public int DepositMonths { get; set; }
    // Null uses the day set for the workspace's rent automation.
    public int? RentDueDay { get; set; } public bool ProrateFirstMonth { get; set; }
    public string VisitorPolicy { get; set; } = ""; public string HouseRules { get; set; } = ""; public string Food { get; set; } = "";
    public string FaqJson { get; set; } = "[]"; public int? ManagerUserId { get; set; } public int? LogoPhotoId { get; set; }
    // Calendar: rent runs from the 1st. Joining: from the day each resident joined.
    public string BillingCycle { get; set; } = "Calendar"; public int PaymentDueDays { get; set; }
    // None, Fixed, Percent or Daily. A cap of zero means no cap.
    public string LateFeeMode { get; set; } = "None"; public decimal LateFeeAmount { get; set; } public int LateFeeGraceDays { get; set; } public decimal LateFeeCap { get; set; }
    // Invoices due before late fees were switched on are never charged one.
    public DateOnly? LateFeeFrom { get; set; }
    public bool ProrateTransfers { get; set; } public bool CreditUnusedDays { get; set; } public bool ChargeShortNotice { get; set; }
    // Staff expenses above this wait for the owner. Zero means none do.
    public decimal ExpenseApprovalOver { get; set; }
}
public sealed class Room : TenantEntity {
    public string Side { get; set; } = "Auto";
    public int Position { get; set; }
    public string Layout { get; set; } = "Auto";
    public string Amenities { get; set; } = "";
    public string Name { get; set; } = "";
    public decimal Deposit { get; set; }
    public string Condition { get; set; } = "Good";
    [JsonIgnore] public string PhotosJson { get; set; } = "[]";
    public bool IsArchived {get;set;} public int PropertyId { get; set; } [JsonIgnore] public Property? Property { get; set; } public string Number { get; set; } = ""; public int Floor { get; set; } public int Capacity { get; set; } public decimal Rent { get; set; } public bool IsAc { get; set; } [JsonIgnore] public ICollection<Resident> Residents { get; set; } = []; }
public sealed class Resident : TenantEntity {
    public DateOnly? ExpectedVacating { get; set; }
    public string? PhotoUrl { get; set; }
    // Monthly, Weekly or Daily. Rent is the price for that period. An empty cycle follows the property.
    public string RentPlan { get; set; } = "Monthly"; public string BillingCycle { get; set; } = "";
    public decimal? DepositAgreed { get; set; }
    public DateOnly? DateOfBirth { get; set; }
    public string Address { get; set; } = ""; public string Occupation { get; set; } = ""; public string GuardianName { get; set; } = ""; public string GuardianPhone { get; set; } = "";
    // A former resident's link to their receipts. Only the hash is kept, and a new link replaces the old one.
    [JsonIgnore] public string? ReceiptTokenHash { get; set; } [JsonIgnore] public DateTimeOffset? ReceiptTokenExpiresAt { get; set; }
    public string Name { get; set; } = ""; public string Phone { get; set; } = ""; public string? Email { get; set; } public int? RoomId { get; set; } [JsonIgnore] public Room? Room { get; set; } public int? Bed { get; set; } public DateOnly JoinedOn { get; set; } public decimal Rent { get; set; } public decimal Deposit { get; set; } public string Status { get; set; } = "Active"; public string Organization { get; set; } = ""; public string EmergencyContact { get; set; } = ""; public DateOnly? CheckoutDate { get; set; } public decimal Damage {get;set;} public decimal ApplyRent {get;set;} public decimal Refund { get; set; } [JsonIgnore] public AppUser? User { get; set; } }
public sealed class ResidentDocument : TenantEntity {
 public int ResidentId { get; set; } public Resident? Resident { get; set; }
 public string DocumentType { get; set; } = "Supporting"; public string FileName { get; set; } = "";
 public string ContentType { get; set; } = "application/octet-stream"; public long SizeBytes { get; set; }
 public byte[] Content { get; set; } = []; public string Status { get; set; } = "Pending";
 public string VerificationNotes { get; set; } = ""; public int? UploadedByUserId { get; set; }
 public DateTimeOffset? VerifiedAt { get; set; } public int? VerifiedByUserId { get; set; }
 public int? ReplacedDocumentId { get; set; } public bool IsCurrent { get; set; } = true;
 // Null means the bytes are still in Content (all documents uploaded before file storage was added).
 public string? StorageKey { get; set; } public DateOnly? ExpiresOn { get; set; }
}
public sealed class Invoice : TenantEntity, IPlacedMoney { public int? PropertyId { get; set; } public int ResidentId { get; set; } public Resident? Resident { get; set; } public string Month { get; set; } = ""; public DateOnly DueDate { get; set; } public decimal Amount { get; set; } public ICollection<Payment> Payments { get; set; } = [];
    public string Kind { get; set; } = "Rent"; public DateOnly? PeriodStart { get; set; } public DateOnly? PeriodEnd { get; set; }
    // What the invoice is for, such as "rent:2027-01". Unique for each resident, so nothing is billed twice.
    public string? PeriodKey { get; set; } public DateTimeOffset? CancelledAt { get; set; } public string CancelReason { get; set; } = "";
    public ICollection<InvoiceLine> Lines { get; set; } = []; }
public sealed class Payment : TenantEntity { [JsonIgnore] public string? IdempotencyKey { get; set; } public int InvoiceId { get; set; } [JsonIgnore] public Invoice? Invoice { get; set; } public decimal Amount { get; set; } public string Method { get; set; } = "UPI"; public DateOnly PaidOn { get; set; } public string Reference { get; set; } = "";
    // The money this came from. Null only when a deposit was applied.
    public int? ReceiptId { get; set; } [JsonIgnore] public Receipt? Receipt { get; set; } }
public sealed class OperationalRecord : TenantEntity { public int? PropertyId { get; set; } public string Module { get; set; } = ""; public int? ResidentId { get; set; } public string DataJson { get; set; } = "{}"; [JsonIgnore] public string SearchText { get; set; } = ""; public string Status { get; set; } = "Open"; public DateOnly RecordDate { get; set; } }
public sealed class RefreshToken { public int Id { get; set; } public int UserId { get; set; } public AppUser? User { get; set; } public string TokenHash { get; set; } = ""; public DateTimeOffset ExpiresAt { get; set; } public DateTimeOffset? RevokedAt { get; set; }
 // Shared by every token in one sign-in, so ending a session ends all of them. Null on tokens issued before sessions existed.
 public Guid? SessionId { get; set; } }
public sealed class AuditEntry : TenantEntity { public int? UserId { get; set; } public string Action { get; set; } = ""; public string Entity { get; set; } = ""; public int? EntityId { get; set; } public string Details { get; set; } = ""; }
public sealed class DepositEntry : TenantEntity, IPlacedMoney {
 public int? PropertyId { get; set; }
 public int ResidentId {get;set;}
 public string Kind {get;set;}="";
 public decimal Amount {get;set;}
 [JsonIgnore] public string? IdempotencyKey { get; set; }
 public string Method { get; set; } = ""; public string Reference { get; set; } = ""; public string Note { get; set; } = "";
 public DateOnly? OccurredOn { get; set; } public int? UserId { get; set; } public int? RefundId { get; set; }
}
