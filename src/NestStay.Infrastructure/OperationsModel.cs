using Microsoft.EntityFrameworkCore;
using NestStay.Domain;

namespace NestStay.Infrastructure;

// Tables for day-to-day operations: work, assets, stock, meals, visitors, vendors and staff.
public sealed partial class NestStayDbContext
{
    // Staff see a row when they work at its property and may use one of these modules there.
    private void AtProperty<T>(ModelBuilder b, string module, string? also = null) where T : TenantEntity, IAtProperty
    {
        b.Entity<T>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || PropertyMemberships.Any(m => m.UserId == tenant.UserId && m.PropertyId == EF.Property<int>(x, "PropertyId")
            && (m.Modules == "" || ("," + m.Modules + ",").Contains("," + module + ",") || also != null && ("," + m.Modules + ",").Contains("," + also + ",")))));
        b.Entity<T>().HasOne<Property>().WithMany().HasForeignKey("PropertyId").OnDelete(DeleteBehavior.Restrict);
    }

    private void ConfigureWork(ModelBuilder b)
    {
        void Lengths<T>(params (string Name, int Length)[] columns) where T : class { foreach (var (name, length) in columns) b.Entity<T>().Property(name).HasMaxLength(length); }
        void Money<T>(params string[] columns) where T : class { foreach (var name in columns) b.Entity<T>().Property(name).HasPrecision(18, 2); }
        void Amount<T>(params string[] columns) where T : class { foreach (var name in columns) b.Entity<T>().Property(name).HasPrecision(18, 3); }
        void Belongs<T, TOwner>(string key) where T : class where TOwner : class => b.Entity<T>().HasOne<TOwner>().WithMany().HasForeignKey(key).OnDelete(DeleteBehavior.Restrict);
        void New<T>(string name) where T : class => b.Entity<T>().Property(name).HasDefaultValue("");

        // Columns added to what was already there.
        Lengths<MaintenanceTicket>(("Category", 60), ("Subcategory", 60), ("Feedback", 500));
        foreach (var name in new[] { "Category", "Subcategory", "Feedback" }) New<MaintenanceTicket>(name);
        Belongs<MaintenanceTicket, Room>("RoomId");
        Belongs<MaintenanceTicket, Asset>("AssetId");
        b.Entity<MaintenanceTicket>().HasIndex(x => new { x.TenantId, x.AssigneeUserId, x.ResolvedAt });
        Lengths<Attachment>(("Stage", 10));
        New<Attachment>("Stage");
        Lengths<Notification>(("Page", 40));
        New<Notification>("Page");
        b.Entity<Notification>().HasIndex(x => new { x.TenantId, x.UserId, x.Id });
        Lengths<BookEntry>(("Source", 20));
        New<BookEntry>("Source");
        b.Entity<BookEntry>().HasIndex(x => new { x.TenantId, x.Source, x.SourceId });

        b.Entity<WorkItem>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Records.Any(r => r.Id == x.RecordId)));
        Lengths<WorkItem>(("Priority", 10), ("AssigneeName", 200), ("Area", 30), ("ChecklistJson", 4000), ("ScheduleKey", 60), ("Feedback", 500));
        Money<WorkItem>("EstimatedCost");
        Belongs<WorkItem, OperationalRecord>("RecordId"); Belongs<WorkItem, AppUser>("AssigneeUserId"); Belongs<WorkItem, Room>("RoomId"); Belongs<WorkItem, Asset>("AssetId"); Belongs<WorkItem, WorkSchedule>("ScheduleId");
        b.Entity<WorkItem>().HasIndex(x => new { x.TenantId, x.RecordId }).IsUnique();
        b.Entity<WorkItem>().HasIndex(x => new { x.TenantId, x.ScheduleKey }).IsUnique();
        b.Entity<WorkItem>().HasIndex(x => new { x.TenantId, x.CompletedAt, x.DueAt });
        b.Entity<WorkItem>().HasIndex(x => new { x.TenantId, x.AssigneeUserId, x.CompletedAt });

        // Whoever may use the schedule's own module may see the schedule.
        b.Entity<WorkSchedule>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || PropertyMemberships.Any(m => m.UserId == tenant.UserId && m.PropertyId == x.PropertyId && (m.Modules == "" || ("," + m.Modules + ",").Contains("," + x.Module + ",")))));
        Belongs<WorkSchedule, Property>("PropertyId"); Belongs<WorkSchedule, Asset>("AssetId"); Belongs<WorkSchedule, Room>("RoomId"); Belongs<WorkSchedule, AppUser>("AssigneeUserId");
        Lengths<WorkSchedule>(("Module", 20), ("Title", 150), ("Category", 60), ("Area", 30), ("Frequency", 12), ("Priority", 10), ("ChecklistJson", 4000));
        Money<WorkSchedule>("EstimatedCost");
        b.Entity<WorkSchedule>().HasIndex(x => new { x.TenantId, x.IsActive, x.NextOn });

        AtProperty<Asset>(b, "inventory", "complaints");
        Lengths<Asset>(("Code", 20), ("Name", 120), ("Category", 60), ("SerialNumber", 80), ("Supplier", 150), ("Condition", 12), ("Status", 16), ("Notes", 500));
        Money<Asset>("Cost");
        Belongs<Asset, Room>("RoomId");
        b.Entity<Asset>().HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
        b.Entity<Asset>().HasIndex(x => new { x.TenantId, x.PropertyId, x.Status });
        b.Entity<Asset>().HasIndex(x => new { x.TenantId, x.SourceRecordId }).IsUnique();
        b.Entity<AssetEvent>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Assets.Any(a => a.Id == x.AssetId)));
        Lengths<AssetEvent>(("Kind", 20), ("Note", 500));
        Money<AssetEvent>("Cost");
        Belongs<AssetEvent, Asset>("AssetId");
        b.Entity<AssetEvent>().HasIndex(x => new { x.TenantId, x.AssetId, x.Id });
        AtProperty<RoomInspection>(b, "inventory", "complaints");
        Lengths<RoomInspection>(("Kind", 12), ("ItemsJson", 8000), ("Notes", 500), ("Status", 12));
        Money<RoomInspection>("Charge");
        Belongs<RoomInspection, Room>("RoomId"); Belongs<RoomInspection, Resident>("ResidentId"); Belongs<RoomInspection, Settlement>("SettlementId");
        b.Entity<RoomInspection>().HasIndex(x => new { x.TenantId, x.ResidentId, x.Status });

        b.Entity<StockItem>().HasQueryFilter(x => x.TenantId == tenant.TenantId);
        Lengths<StockItem>(("Name", 120), ("Category", 30), ("Unit", 20));
        b.Entity<StockItem>().HasIndex(x => new { x.TenantId, x.Name }).IsUnique();
        AtProperty<StockLevel>(b, "inventory");
        Amount<StockLevel>("Minimum");
        Belongs<StockLevel, StockItem>("ItemId");
        b.Entity<StockLevel>().HasIndex(x => new { x.TenantId, x.PropertyId, x.ItemId }).IsUnique();
        AtProperty<StockBatch>(b, "inventory");
        Amount<StockBatch>("Left");
        // Enough places that a cheap item bought by the gram is still worth what was paid for it.
        b.Entity<StockBatch>().Property(x => x.UnitCost).HasPrecision(18, 8);
        Belongs<StockBatch, StockItem>("ItemId");
        b.Entity<StockBatch>().HasIndex(x => new { x.TenantId, x.PropertyId, x.ItemId, x.ExpiresOn });
        AtProperty<StockMovement>(b, "inventory");
        Lengths<StockMovement>(("Kind", 20), ("Purpose", 20), ("Note", 300), ("DedupeKey", 80));
        Amount<StockMovement>("Quantity"); Money<StockMovement>("Value");
        Belongs<StockMovement, StockItem>("ItemId");
        b.Entity<StockMovement>().HasIndex(x => new { x.TenantId, x.DedupeKey }).IsUnique();
        b.Entity<StockMovement>().HasIndex(x => new { x.TenantId, x.PropertyId, x.OccurredOn });
        b.Entity<StockMovement>().HasIndex(x => new { x.TenantId, x.ItemId, x.Id });

        b.Entity<Recipe>().HasQueryFilter(x => x.TenantId == tenant.TenantId);
        b.Entity<RecipeItem>().HasQueryFilter(x => x.TenantId == tenant.TenantId);
        Lengths<Recipe>(("Dish", 80));
        b.Entity<Recipe>().HasIndex(x => new { x.TenantId, x.Dish }).IsUnique();
        b.Entity<Recipe>().HasMany(x => x.Items).WithOne().HasForeignKey(x => x.RecipeId).OnDelete(DeleteBehavior.Cascade);
        Amount<RecipeItem>("Quantity");
        Belongs<RecipeItem, StockItem>("ItemId");
        AtProperty<MealPlan>(b, "menu");
        Lengths<MealPlan>(("Name", 80), ("Meals", 40), ("Diet", 10));
        Money<MealPlan>("MonthlyPrice");
        b.Entity<MealPlan>().HasIndex(x => new { x.TenantId, x.PropertyId, x.Name }).IsUnique();
        b.Entity<MealSubscription>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || MealPlans.Any(p => p.Id == x.PlanId)));
        Lengths<MealSubscription>(("Diet", 10));
        Belongs<MealSubscription, Resident>("ResidentId"); Belongs<MealSubscription, MealPlan>("PlanId");
        b.Entity<MealSubscription>().HasIndex(x => new { x.TenantId, x.ResidentId, x.EndsOn });
        AtProperty<MealChoice>(b, "menu");
        Lengths<MealChoice>(("Meal", 10), ("Answer", 3), ("Diet", 10));
        Belongs<MealChoice, Resident>("ResidentId");
        b.Entity<MealChoice>().HasIndex(x => new { x.TenantId, x.ResidentId, x.Date, x.Meal }).IsUnique();
        b.Entity<MealChoice>().HasIndex(x => new { x.TenantId, x.PropertyId, x.Date, x.Meal });
        AtProperty<MealService>(b, "menu");
        Lengths<MealService>(("Meal", 10), ("WasteNote", 300));
        Money<MealService>("IngredientCost"); Amount<MealService>("WastedKg");
        b.Entity<MealService>().HasIndex(x => new { x.TenantId, x.PropertyId, x.Date, x.Meal }).IsUnique();

        b.Entity<LaundryOrder>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Records.Any(r => r.Id == x.RecordId)));
        Lengths<LaundryOrder>(("ItemsJson", 2000), ("Problem", 10), ("ProblemNote", 500), ("ProblemAnswer", 500));
        Money<LaundryOrder>("Charge");
        Belongs<LaundryOrder, OperationalRecord>("RecordId"); Belongs<LaundryOrder, BillingItem>("BillingItemId");
        b.Entity<LaundryOrder>().HasIndex(x => new { x.TenantId, x.RecordId }).IsUnique();
        b.Entity<VisitorPass>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Records.Any(r => r.Id == x.RecordId)));
        Lengths<VisitorPass>(("Code", 16), ("Purpose", 200));
        Belongs<VisitorPass, OperationalRecord>("RecordId");
        b.Entity<VisitorPass>().HasIndex(x => new { x.TenantId, x.RecordId }).IsUnique();
        b.Entity<VisitorPass>().HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
        b.Entity<VisitorPass>().HasIndex(x => new { x.TenantId, x.CheckedOutAt, x.ValidUntil });

        b.Entity<VendorDetail>().HasQueryFilter(x => x.TenantId == tenant.TenantId);
        Lengths<VendorDetail>(("ContactPerson", 150), ("Email", 256), ("Address", 300), ("TaxNumber", 30), ("Terms", 1000));
        Belongs<VendorDetail, OperationalRecord>("RecordId");
        b.Entity<VendorDetail>().HasIndex(x => new { x.TenantId, x.RecordId }).IsUnique();
        b.Entity<VendorProperty>().HasQueryFilter(x => x.TenantId == tenant.TenantId);
        Belongs<VendorProperty, Property>("PropertyId"); Belongs<VendorProperty, OperationalRecord>("VendorId");
        b.Entity<VendorProperty>().HasIndex(x => new { x.TenantId, x.VendorId, x.PropertyId }).IsUnique();
        AtProperty<WorkOrder>(b, "vendors");
        Lengths<WorkOrder>(("VendorName", 150), ("Title", 150), ("Details", 1000), ("Category", 60), ("Status", 12), ("CompletionNote", 500), ("RatingNote", 500));
        Money<WorkOrder>("EstimatedCost");
        Belongs<WorkOrder, OperationalRecord>("RecordId"); Belongs<WorkOrder, Asset>("AssetId");
        b.Entity<WorkOrder>().HasOne<OperationalRecord>().WithMany().HasForeignKey(x => x.VendorId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<WorkOrder>().HasIndex(x => new { x.TenantId, x.Status, x.DueOn });
        AtProperty<VendorBill>(b, "vendors");
        Lengths<VendorBill>(("VendorName", 150), ("Number", 60), ("Category", 60), ("Description", 200), ("Status", 12));
        Money<VendorBill>("Amount");
        Belongs<VendorBill, WorkOrder>("WorkOrderId");
        b.Entity<VendorBill>().HasOne<OperationalRecord>().WithMany().HasForeignKey(x => x.VendorId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<VendorBill>().HasIndex(x => new { x.TenantId, x.VendorId, x.Number }).IsUnique();
        b.Entity<VendorPayment>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || VendorBills.Any(v => v.Id == x.BillId)));
        Lengths<VendorPayment>(("Method", 20), ("Reference", 200));
        Money<VendorPayment>("Amount");
        Belongs<VendorPayment, VendorBill>("BillId"); Belongs<VendorPayment, OperationalRecord>("ExpenseId");
        b.Entity<VendorPayment>().HasIndex(x => new { x.TenantId, x.ExpenseId }).IsUnique();

        b.Entity<Shift>().HasQueryFilter(x => x.TenantId == tenant.TenantId);
        Lengths<Shift>(("Name", 60), ("StartsAt", 5), ("EndsAt", 5));
        b.Entity<Shift>().HasIndex(x => new { x.TenantId, x.Name }).IsUnique();
        b.Entity<StaffProfile>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Records.Any(r => r.Id == x.RecordId)));
        b.Entity<StaffAttendance>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Records.Any(r => r.Id == x.StaffId)));
        b.Entity<StaffLeave>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Records.Any(r => r.Id == x.StaffId)));
        b.Entity<SalaryPayment>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Records.Any(r => r.Id == x.StaffId)));
        Lengths<StaffProfile>(("Email", 256), ("EmergencyContact", 150), ("DaysOff", 80), ("Skills", 300));
        Belongs<StaffProfile, OperationalRecord>("RecordId"); Belongs<StaffProfile, AppUser>("UserId"); Belongs<StaffProfile, Shift>("ShiftId");
        b.Entity<StaffProfile>().HasIndex(x => new { x.TenantId, x.RecordId }).IsUnique();
        b.Entity<StaffProfile>().HasIndex(x => new { x.TenantId, x.UserId }).IsUnique();
        Lengths<StaffAttendance>(("Status", 10), ("Note", 200));
        Belongs<StaffAttendance, OperationalRecord>("StaffId");
        b.Entity<StaffAttendance>().HasIndex(x => new { x.TenantId, x.StaffId, x.Date }).IsUnique();
        Lengths<StaffLeave>(("Reason", 300), ("Status", 10), ("Answer", 300));
        Belongs<StaffLeave, OperationalRecord>("StaffId");
        b.Entity<StaffLeave>().HasIndex(x => new { x.TenantId, x.StaffId, x.FromOn });
        Lengths<SalaryPayment>(("Month", 7), ("Note", 300));
        Money<SalaryPayment>("Salary", "Additions", "Deductions", "Net");
        b.Entity<SalaryPayment>().HasOne<OperationalRecord>().WithMany().HasForeignKey(x => x.StaffId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<SalaryPayment>().HasOne<OperationalRecord>().WithMany().HasForeignKey(x => x.ExpenseId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<SalaryPayment>().HasIndex(x => new { x.TenantId, x.ExpenseId }).IsUnique();
        b.Entity<SalaryPayment>().HasIndex(x => new { x.TenantId, x.StaffId, x.Month });

        b.Entity<PropertyRules>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Properties.Any(p => p.Id == x.PropertyId)));
        Belongs<PropertyRules, Property>("PropertyId");
        Lengths<PropertyRules>(("RulesJson", 4000));
        b.Entity<PropertyRules>().HasIndex(x => new { x.TenantId, x.PropertyId }).IsUnique();
    }
}
