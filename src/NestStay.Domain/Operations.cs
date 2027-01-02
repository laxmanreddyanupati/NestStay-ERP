namespace NestStay.Domain;

// A row that belongs to one property, so staff see it only when they work there.
public interface IAtProperty { int PropertyId { get; } }

// The work behind a housekeeping, laundry, servicing or task record: who does it, by when, and what has to be ticked off.
// The record keeps the words and the status. Complaints have a MaintenanceTicket instead.
public sealed class WorkItem : TenantEntity
{
    public int RecordId { get; set; }
    public string Priority { get; set; } = "Medium";
    public DateTimeOffset DueAt { get; set; }
    public int? AssigneeUserId { get; set; }
    public string AssigneeName { get; set; } = "";
    public DateTimeOffset? AssignedAt { get; set; }
    public int? RoomId { get; set; }
    public int? AssetId { get; set; }
    public int? VendorId { get; set; }
    // Room, Bathroom, Corridor, Common area, or empty.
    public string Area { get; set; } = "";
    // [{"text":"Change sheets","done":false}]
    public string ChecklistJson { get; set; } = "[]";
    public bool RequiresPhoto { get; set; }
    public bool RequiresApproval { get; set; }
    public decimal EstimatedCost { get; set; }
    public int? ScheduleId { get; set; }
    // "sch:5:2027-01-31:12", so a schedule never makes the same task twice.
    public string? ScheduleKey { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public int? CompletedByUserId { get; set; }
    public int? ApprovedByUserId { get; set; }
    public DateTimeOffset? ApprovedAt { get; set; }
    public DateTimeOffset? RemindedAt { get; set; }
    // The owner was told that this is late.
    public DateTimeOffset? MissedAt { get; set; }
    // The resident's opinion of the finished work.
    public int? Rating { get; set; }
    public string Feedback { get; set; } = "";
}

// Makes tasks again and again: servicing for an asset, cleaning for a room, or anything else with a rhythm.
public sealed class WorkSchedule : TenantEntity, IAtProperty
{
    public int PropertyId { get; set; }
    // "servicing", "housekeeping" or "tasks": the module its tasks are created in.
    public string Module { get; set; } = "";
    public string Title { get; set; } = "";
    public string Category { get; set; } = "";
    public string Area { get; set; } = "";
    public int? AssetId { get; set; }
    public int? RoomId { get; set; }
    // One task for every room instead of one for the property.
    public bool EveryRoom { get; set; }
    // Daily, Weekly, Monthly, Quarterly, Half-yearly or Yearly, every so many of them.
    public string Frequency { get; set; } = "Monthly";
    public int Interval { get; set; } = 1;
    public DateOnly NextOn { get; set; }
    public DateOnly? LastOn { get; set; }
    public DateOnly? EndsOn { get; set; }
    // Create the task this many days before it is due.
    public int LeadDays { get; set; }
    // The hour of the day, India time, by which the task should be done.
    public int DueHour { get; set; } = 18;
    public string Priority { get; set; } = "Medium";
    public int? AssigneeUserId { get; set; }
    public int? VendorId { get; set; }
    public string ChecklistJson { get; set; } = "[]";
    public decimal EstimatedCost { get; set; }
    public bool RequiresPhoto { get; set; }
    public bool RequiresApproval { get; set; }
    // The law or the maker requires a qualified person. The app only reminds; it never replaces that inspection.
    public bool ProfessionalOnly { get; set; }
    public bool IsActive { get; set; } = true;
}

public sealed class Asset : TenantEntity, IAtProperty
{
    public int PropertyId { get; set; }
    public int? RoomId { get; set; }
    // Printed on the label, such as "AC-0007". Unique in the workspace.
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string Category { get; set; } = "";
    public string SerialNumber { get; set; } = "";
    public string Supplier { get; set; } = "";
    public DateOnly? PurchasedOn { get; set; }
    public decimal Cost { get; set; }
    // New, Good, Fair, Poor or Damaged.
    public string Condition { get; set; } = "Good";
    // In use, Under repair or Retired.
    public string Status { get; set; } = "In use";
    public DateOnly? WarrantyUntil { get; set; }
    public DateOnly? AmcUntil { get; set; }
    public int? AmcVendorId { get; set; }
    public string Notes { get; set; } = "";
    public DateOnly? RetiredOn { get; set; }
    // The entry in the earlier inventory register that this came from.
    public int? SourceRecordId { get; set; }
}

// An asset's history. Nothing here is edited or removed.
public sealed class AssetEvent : TenantEntity
{
    public int AssetId { get; set; }
    // Added, Edited, Moved, Condition, Damage, Repair, Service or Retired.
    public string Kind { get; set; } = "";
    public string Note { get; set; } = "";
    public decimal Cost { get; set; }
    public int? RecordId { get; set; }
    public int? UserId { get; set; }
}

// The state of a room when a resident arrives or leaves.
public sealed class RoomInspection : TenantEntity, IAtProperty
{
    public int PropertyId { get; set; }
    public int RoomId { get; set; }
    public int? ResidentId { get; set; }
    // Check-in, Checkout or Routine.
    public string Kind { get; set; } = "";
    public DateOnly InspectedOn { get; set; }
    // [{"item":"Mattress","condition":"Good","note":"","charge":0,"assetId":null}]
    public string ItemsJson { get; set; } = "[]";
    public string Notes { get; set; } = "";
    public decimal Charge { get; set; }
    // Recorded, Approved or Rejected. Only approved charges reach a settlement.
    public string Status { get; set; } = "Recorded";
    public int? UserId { get; set; }
    public int? DecidedByUserId { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public int? SettlementId { get; set; }
}

public sealed class StockItem : TenantEntity
{
    public string Name { get; set; } = "";
    // Food, Housekeeping, Maintenance or Other.
    public string Category { get; set; } = "";
    public string Unit { get; set; } = "";
    public bool IsArchived { get; set; }
}

// How much of an item a property wants to keep.
public sealed class StockLevel : TenantEntity, IAtProperty
{
    public int PropertyId { get; set; }
    public int ItemId { get; set; }
    public decimal Minimum { get; set; }
    public int? VendorId { get; set; }
}

// What is on the shelf. The stock of an item is the sum of what is left in its batches.
public sealed class StockBatch : TenantEntity, IAtProperty
{
    public int PropertyId { get; set; }
    public int ItemId { get; set; }
    public decimal Left { get; set; }
    public decimal UnitCost { get; set; }
    public DateOnly? ExpiresOn { get; set; }
    public DateOnly ReceivedOn { get; set; }
}

// Everything that ever changed the stock. Quantities in are positive, quantities out negative.
public sealed class StockMovement : TenantEntity, IAtProperty
{
    public int PropertyId { get; set; }
    public int ItemId { get; set; }
    // Opening, Purchase, Used, Adjustment, Transfer in, Transfer out, Damaged or Expired.
    public string Kind { get; set; } = "";
    public decimal Quantity { get; set; }
    public decimal Value { get; set; }
    public DateOnly OccurredOn { get; set; }
    public DateOnly? ExpiresOn { get; set; }
    public int? VendorId { get; set; }
    // What it was used for: "kitchen", "work", or empty.
    public string Purpose { get; set; } = "";
    public int? SourceId { get; set; }
    public string Note { get; set; } = "";
    public string? DedupeKey { get; set; }
    public int? UserId { get; set; }
}

// What one serving of a dish needs. Dishes are matched to the menu by name.
public sealed class Recipe : TenantEntity
{
    public string Dish { get; set; } = "";
    public int Servings { get; set; } = 1;
    public ICollection<RecipeItem> Items { get; set; } = [];
}

public sealed class RecipeItem : TenantEntity
{
    public int RecipeId { get; set; }
    public int ItemId { get; set; }
    // For all the servings of the recipe.
    public decimal Quantity { get; set; }
}

public sealed class MealPlan : TenantEntity, IAtProperty
{
    public int PropertyId { get; set; }
    public string Name { get; set; } = "";
    // "breakfast,lunch,snacks,dinner"
    public string Meals { get; set; } = "";
    public string Diet { get; set; } = "Veg";
    // Charged each month on the rent invoice. Zero when meals are part of the rent.
    public decimal MonthlyPrice { get; set; }
    public bool IsActive { get; set; } = true;
}

public sealed class MealSubscription : TenantEntity
{
    public int ResidentId { get; set; }
    public int PlanId { get; set; }
    public string Diet { get; set; } = "Veg";
    public DateOnly StartsOn { get; set; }
    public DateOnly? EndsOn { get; set; }
    public int? BillingItemId { get; set; }
}

// One resident and one meal: what they said, and whether they came.
public sealed class MealChoice : TenantEntity, IAtProperty
{
    public int PropertyId { get; set; }
    public int ResidentId { get; set; }
    public DateOnly Date { get; set; }
    public string Meal { get; set; } = "";
    // In, Out, or empty when they came without answering.
    public string Answer { get; set; } = "";
    public string Diet { get; set; } = "";
    public int Guests { get; set; }
    public int? GuestItemId { get; set; }
    public DateTimeOffset? ServedAt { get; set; }
    public int? ServedByUserId { get; set; }
}

// What the kitchen actually made for one meal.
public sealed class MealService : TenantEntity, IAtProperty
{
    public int PropertyId { get; set; }
    public DateOnly Date { get; set; }
    public string Meal { get; set; } = "";
    // How many people could have come, and how many were expected.
    public int Eligible { get; set; }
    public int Expected { get; set; }
    public int Prepared { get; set; }
    public decimal IngredientCost { get; set; }
    public decimal WastedKg { get; set; }
    public string WasteNote { get; set; } = "";
    public int? UserId { get; set; }
}

public sealed class LaundryOrder : TenantEntity
{
    public int RecordId { get; set; }
    // [{"category":"Shirts","count":4}]
    public string ItemsJson { get; set; } = "[]";
    public int Pieces { get; set; }
    public DateOnly? PickupOn { get; set; }
    public DateOnly? DeliverOn { get; set; }
    // Worked out from the property's prices when the clothes are picked up.
    public decimal Charge { get; set; }
    public int? BillingItemId { get; set; }
    // Damaged or Missing, as reported by the resident or staff.
    public string Problem { get; set; } = "";
    public int ProblemPieces { get; set; }
    public string ProblemNote { get; set; } = "";
    public string ProblemAnswer { get; set; } = "";
}

public sealed class VisitorPass : TenantEntity
{
    public int RecordId { get; set; }
    // Shown as a QR code. Only signed-in staff of the property can look it up, and it lets nobody into the app.
    public string Code { get; set; } = "";
    public string Purpose { get; set; } = "";
    public DateTimeOffset ValidFrom { get; set; }
    public DateTimeOffset ValidUntil { get; set; }
    // Needed when somebody arrives without having been announced.
    public bool NeedsHost { get; set; }
    public DateTimeOffset? HostApprovedAt { get; set; }
    public bool NeedsManager { get; set; }
    public int? ApprovedByUserId { get; set; }
    public DateTimeOffset? ApprovedAt { get; set; }
    public DateTimeOffset? CheckedInAt { get; set; }
    public int? CheckedInByUserId { get; set; }
    public DateTimeOffset? CheckedOutAt { get; set; }
    public DateTimeOffset? OverstayToldAt { get; set; }
}

// The rest of a "vendors" record.
public sealed class VendorDetail : TenantEntity
{
    public int RecordId { get; set; }
    public string ContactPerson { get; set; } = "";
    public string Email { get; set; } = "";
    public string Address { get; set; } = "";
    public string TaxNumber { get; set; } = "";
    public string Terms { get; set; } = "";
    public DateOnly? AgreementFrom { get; set; }
    public DateOnly? AgreementUntil { get; set; }
}

public sealed class VendorProperty : TenantEntity, IAtProperty
{
    public int VendorId { get; set; }
    public int PropertyId { get; set; }
}

public sealed class WorkOrder : TenantEntity, IAtProperty
{
    public int PropertyId { get; set; }
    public int VendorId { get; set; }
    // The name at the time, which stays when the vendor is renamed.
    public string VendorName { get; set; } = "";
    public string Title { get; set; } = "";
    public string Details { get; set; } = "";
    public string Category { get; set; } = "";
    // The complaint or servicing task this is for.
    public int? RecordId { get; set; }
    public int? AssetId { get; set; }
    public decimal EstimatedCost { get; set; }
    public DateOnly IssuedOn { get; set; }
    public DateOnly? DueOn { get; set; }
    // Issued, In progress, Completed or Cancelled.
    public string Status { get; set; } = "Issued";
    public DateOnly? CompletedOn { get; set; }
    public string CompletionNote { get; set; } = "";
    public int? Rating { get; set; }
    public string RatingNote { get; set; } = "";
    public int? UserId { get; set; }
}

// What a vendor asks to be paid. It is owed from the day it is approved, and becomes an expense as it is paid.
public sealed class VendorBill : TenantEntity, IAtProperty
{
    public int PropertyId { get; set; }
    public int VendorId { get; set; }
    public string VendorName { get; set; } = "";
    public int? WorkOrderId { get; set; }
    public string Number { get; set; } = "";
    public string Category { get; set; } = "";
    public string Description { get; set; } = "";
    public DateOnly BilledOn { get; set; }
    public decimal Amount { get; set; }
    // Submitted, Approved or Rejected.
    public string Status { get; set; } = "Submitted";
    public int? UserId { get; set; }
    public int? DecidedByUserId { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
}

// A payment to a vendor. The expense it created carries the money; this says which bill it was for.
public sealed class VendorPayment : TenantEntity
{
    public int BillId { get; set; }
    public decimal Amount { get; set; }
    public string Method { get; set; } = "";
    public string Reference { get; set; } = "";
    public DateOnly PaidOn { get; set; }
    public int ExpenseId { get; set; }
    public int? UserId { get; set; }
}

public sealed class Shift : TenantEntity
{
    public string Name { get; set; } = "";
    // "HH:mm", India time. A shift that ends before it starts runs past midnight.
    public string StartsAt { get; set; } = "";
    public string EndsAt { get; set; } = "";
    public bool IsArchived { get; set; }
}

// The rest of a "staff" record, and the account the person signs in with, if they have one.
public sealed class StaffProfile : TenantEntity
{
    public int RecordId { get; set; }
    public int? UserId { get; set; }
    public string Email { get; set; } = "";
    public string EmergencyContact { get; set; } = "";
    public DateOnly? JoinedOn { get; set; }
    public DateOnly? LeftOn { get; set; }
    public int? ShiftId { get; set; }
    // Days off, such as "Sunday" or "Sunday,Wednesday".
    public string DaysOff { get; set; } = "";
    // The kinds of problem this person handles, such as "Electrical,Plumbing". Empty means any.
    public string Skills { get; set; } = "";
}

public sealed class StaffAttendance : TenantEntity
{
    public int StaffId { get; set; }
    public DateOnly Date { get; set; }
    // Present, Half day, Absent or Leave.
    public string Status { get; set; } = "";
    public DateTimeOffset? InAt { get; set; }
    public DateTimeOffset? OutAt { get; set; }
    public string Note { get; set; } = "";
    public int? UserId { get; set; }
}

public sealed class StaffLeave : TenantEntity
{
    public int StaffId { get; set; }
    public DateOnly FromOn { get; set; }
    public DateOnly ToOn { get; set; }
    public string Reason { get; set; } = "";
    // Requested, Approved, Rejected or Cancelled.
    public string Status { get; set; } = "Requested";
    public string Answer { get; set; } = "";
    public int? DecidedByUserId { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
}

// One person's pay for one month. The expense it created carries the money.
public sealed class SalaryPayment : TenantEntity
{
    public int StaffId { get; set; }
    public string Month { get; set; } = "";
    public decimal Salary { get; set; }
    public decimal Additions { get; set; }
    public decimal Deductions { get; set; }
    public decimal Net { get; set; }
    public string Note { get; set; } = "";
    public DateOnly PaidOn { get; set; }
    public int ExpenseId { get; set; }
    public int? UserId { get; set; }
}

// How one property runs: visiting hours, meal deadlines and laundry prices. No row means the usual settings.
public sealed class PropertyRules : TenantEntity, IAtProperty
{
    public int PropertyId { get; set; }
    public string RulesJson { get; set; } = "{}";
}
