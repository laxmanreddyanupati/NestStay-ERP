using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using NestStay.Application;
using NestStay.Domain;

namespace NestStay.Infrastructure;

public sealed partial class NestStayDbContext(DbContextOptions<NestStayDbContext> options, ITenantContext tenant)
    : IdentityDbContext<AppUser, IdentityRole<int>, int, IdentityUserClaim<int>, IdentityUserRole<int>, IdentityUserLogin<int>, IdentityRoleClaim<int>, IdentityUserToken<int>>(options)
{
    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<SignupChallenge> SignupChallenges => Set<SignupChallenge>();
    public DbSet<Property> Properties => Set<Property>();
    public DbSet<Room> Rooms => Set<Room>();
    public DbSet<Resident> Residents => Set<Resident>();
    public DbSet<ResidentDocument> ResidentDocuments => Set<ResidentDocument>();
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<DepositEntry> Ledger => Set<DepositEntry>();
    public DbSet<OperationalRecord> Records => Set<OperationalRecord>();
    public DbSet<MaintenanceTicket> MaintenanceTickets => Set<MaintenanceTicket>();
    public DbSet<MaintenanceEvent> MaintenanceEvents => Set<MaintenanceEvent>();
    public DbSet<Attachment> Attachments => Set<Attachment>();
    public DbSet<BedHold> BedHolds => Set<BedHold>();
    public DbSet<BedEvent> BedEvents => Set<BedEvent>();
    public DbSet<PropertyMembership> PropertyMemberships => Set<PropertyMembership>();
    public DbSet<PropertyPhoto> PropertyPhotos => Set<PropertyPhoto>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<OtpChallenge> OtpChallenges => Set<OtpChallenge>();
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();
    public DbSet<AutomationSetting> AutomationSettings => Set<AutomationSetting>();
    public DbSet<AutomationRun> AutomationRuns => Set<AutomationRun>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<NotificationDelivery> NotificationDeliveries => Set<NotificationDelivery>();
    public DbSet<Floor> Floors => Set<Floor>();
    public DbSet<BedProfile> BedProfiles => Set<BedProfile>();
    public DbSet<Occupancy> Occupancies => Set<Occupancy>();
    public DbSet<TransferDetail> Transfers => Set<TransferDetail>();
    public DbSet<RecordEvent> RecordEvents => Set<RecordEvent>();
    public DbSet<ResidentNote> ResidentNotes => Set<ResidentNote>();
    public DbSet<BookingDetail> Bookings => Set<BookingDetail>();
    public DbSet<BookingAdvance> BookingAdvances => Set<BookingAdvance>();
    public DbSet<Onboarding> Onboardings => Set<Onboarding>();
    public DbSet<OnboardingDocument> OnboardingDocuments => Set<OnboardingDocument>();
    public DbSet<OnboardingEvent> OnboardingEvents => Set<OnboardingEvent>();
    public DbSet<DocumentRule> DocumentRules => Set<DocumentRule>();
    public DbSet<DocumentEvent> DocumentEvents => Set<DocumentEvent>();
    public DbSet<ImportBatch> ImportBatches => Set<ImportBatch>();
    public DbSet<InvoiceLine> InvoiceLines => Set<InvoiceLine>();
    public DbSet<Receipt> Receipts => Set<Receipt>();
    public DbSet<BillingItem> BillingItems => Set<BillingItem>();
    public DbSet<Refund> Refunds => Set<Refund>();
    public DbSet<Settlement> Settlements => Set<Settlement>();
    public DbSet<Meter> Meters => Set<Meter>();
    public DbSet<MeterReading> MeterReadings => Set<MeterReading>();
    public DbSet<ElectricityShare> ElectricityShares => Set<ElectricityShare>();
    public DbSet<BookEntry> BookEntries => Set<BookEntry>();
    public DbSet<RecurringExpense> RecurringExpenses => Set<RecurringExpense>();
    public DbSet<GatewayAccount> GatewayAccounts => Set<GatewayAccount>();
    public DbSet<PaymentOrder> PaymentOrders => Set<PaymentOrder>();
    public DbSet<GatewayEvent> GatewayEvents => Set<GatewayEvent>();
    public DbSet<StatementLine> StatementLines => Set<StatementLine>();
    public DbSet<WorkItem> WorkItems => Set<WorkItem>();
    public DbSet<WorkSchedule> WorkSchedules => Set<WorkSchedule>();
    public DbSet<Asset> Assets => Set<Asset>();
    public DbSet<AssetEvent> AssetEvents => Set<AssetEvent>();
    public DbSet<RoomInspection> RoomInspections => Set<RoomInspection>();
    public DbSet<StockItem> StockItems => Set<StockItem>();
    public DbSet<StockLevel> StockLevels => Set<StockLevel>();
    public DbSet<StockBatch> StockBatches => Set<StockBatch>();
    public DbSet<StockMovement> StockMovements => Set<StockMovement>();
    public DbSet<Recipe> Recipes => Set<Recipe>();
    public DbSet<RecipeItem> RecipeItems => Set<RecipeItem>();
    public DbSet<MealPlan> MealPlans => Set<MealPlan>();
    public DbSet<MealSubscription> MealSubscriptions => Set<MealSubscription>();
    public DbSet<MealChoice> MealChoices => Set<MealChoice>();
    public DbSet<MealService> MealServices => Set<MealService>();
    public DbSet<LaundryOrder> LaundryOrders => Set<LaundryOrder>();
    public DbSet<VisitorPass> VisitorPasses => Set<VisitorPass>();
    public DbSet<VendorDetail> VendorDetails => Set<VendorDetail>();
    public DbSet<VendorProperty> VendorProperties => Set<VendorProperty>();
    public DbSet<WorkOrder> WorkOrders => Set<WorkOrder>();
    public DbSet<VendorBill> VendorBills => Set<VendorBill>();
    public DbSet<VendorPayment> VendorPayments => Set<VendorPayment>();
    public DbSet<Shift> Shifts => Set<Shift>();
    public DbSet<StaffProfile> StaffProfiles => Set<StaffProfile>();
    public DbSet<StaffAttendance> StaffAttendance => Set<StaffAttendance>();
    public DbSet<StaffLeave> StaffLeaves => Set<StaffLeave>();
    public DbSet<SalaryPayment> SalaryPayments => Set<SalaryPayment>();
    public DbSet<PropertyRules> PropertyRules => Set<PropertyRules>();

    // Staff see only their assigned properties. Background work uses an empty role and is limited by tenant only.
    private bool RestrictProperties => tenant.Role is not ("Owner" or "Resident" or "");

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);
        b.Ignore<IdentityPasskeyData>();
        ConfigureFilters(b);
        ConfigureIdentity(b);
        ConfigureProperties(b);
        ConfigureResidents(b);
        ConfigureOperations(b);
        ConfigureAutomation(b);
        ConfigureCommunications(b);
        ConfigureAgreements(b);
        b.ConfigurePush();
        b.Entity<PushDevice>().HasQueryFilter(x => x.TenantId == tenant.TenantId && x.UserId == tenant.UserId);
        b.Entity<ProcessedEvent>().HasQueryFilter(x => x.TenantId == tenant.TenantId);
        b.Entity<ProcessedEvent>().Property(x => x.Key).HasMaxLength(40);
        b.Entity<ProcessedEvent>().HasIndex(x => new { x.TenantId, x.Key, x.SourceId }).IsUnique();
        ConfigureStays(b);
        ConfigureBookings(b);
        ConfigureOnboarding(b);
        ConfigureFinance(b);
        ConfigureWork(b);
        ConfigureSaas(b);
        foreach (var entity in b.Model.GetEntityTypes().Where(x => typeof(TenantEntity).IsAssignableFrom(x.ClrType)))
            entity.FindProperty(nameof(TenantEntity.CreatedAt))!.SetDefaultValueSql(Database.IsNpgsql() ? "CURRENT_TIMESTAMP" : "SYSUTCDATETIME()");
    }

    private void ConfigureFilters(ModelBuilder b)
    {
        b.Entity<Property>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || PropertyMemberships.Any(m => m.UserId == tenant.UserId && m.PropertyId == x.Id)));
        b.Entity<Room>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Properties.Any(p => p.Id == x.PropertyId)));
        b.Entity<Resident>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Rooms.Any(r => r.Id == x.RoomId)));
        b.Entity<Invoice>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Residents.Any(r => r.Id == x.ResidentId)));
        b.Entity<Payment>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Invoices.Any(i => i.Id == x.InvoiceId)));
        b.Entity<DepositEntry>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Residents.Any(r => r.Id == x.ResidentId)));
        b.Entity<ResidentDocument>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Residents.Any(r => r.Id == x.ResidentId)));
        b.Entity<OperationalRecord>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || x.PropertyId != null && Properties.Any(p => p.Id == x.PropertyId)
            && PropertyMemberships.Any(m => m.UserId == tenant.UserId && m.PropertyId == x.PropertyId && (m.Modules == "" || ("," + m.Modules + ",").Contains("," + x.Module + ","))) || x.PropertyId == null && Residents.Any(r => r.Id == x.ResidentId)));
        b.Entity<MaintenanceTicket>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Records.Any(r => r.Id == x.RecordId)));
        b.Entity<MaintenanceEvent>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Records.Any(r => r.Id == x.RecordId)));
        // An expired hold is gone for every reader at once, whether or not the clean-up job has run.
        b.Entity<BedHold>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (x.ExpiresAt == null || x.ExpiresAt > DateTimeOffset.UtcNow) && (!RestrictProperties || Rooms.Any(r => r.Id == x.RoomId)));
        b.Entity<BedEvent>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Rooms.Any(r => r.Id == x.RoomId)));
        b.Entity<PropertyPhoto>().HasQueryFilter(x => x.TenantId == tenant.TenantId && Properties.Any(p => p.Id == x.PropertyId));
        b.Entity<PropertyMembership>().HasQueryFilter(x => x.TenantId == tenant.TenantId);
        b.Entity<AuditEntry>().HasQueryFilter(x => x.TenantId == tenant.TenantId);
        // Tenant only: callers must also resolve the owning payment, invoice or record, which is property restricted.
        b.Entity<Attachment>().HasQueryFilter(x => x.TenantId == tenant.TenantId);
        b.Entity<AutomationSetting>().HasQueryFilter(x => x.TenantId == tenant.TenantId);
        b.Entity<AutomationRun>().HasQueryFilter(x => x.TenantId == tenant.TenantId);
        b.Entity<Notification>().HasQueryFilter(x => x.TenantId == tenant.TenantId);
        b.Entity<NotificationDelivery>().HasQueryFilter(x => x.TenantId == tenant.TenantId);
        b.Entity<Floor>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Properties.Any(p => p.Id == x.PropertyId)));
        b.Entity<BedProfile>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Rooms.Any(r => r.Id == x.RoomId)));
        b.Entity<Occupancy>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Rooms.Any(r => r.Id == x.RoomId)));
        b.Entity<TransferDetail>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Records.Any(r => r.Id == x.RecordId)));
        b.Entity<RecordEvent>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Records.Any(r => r.Id == x.RecordId)));
        b.Entity<BookingDetail>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Records.Any(r => r.Id == x.RecordId)));
        b.Entity<BookingAdvance>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Records.Any(r => r.Id == x.RecordId)));
        b.Entity<ResidentNote>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Residents.Any(r => r.Id == x.ResidentId)));
        b.Entity<Onboarding>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Properties.Any(p => p.Id == x.PropertyId)));
        b.Entity<OnboardingDocument>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Onboardings.Any(o => o.Id == x.OnboardingId)));
        b.Entity<OnboardingEvent>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Onboardings.Any(o => o.Id == x.OnboardingId)));
        b.Entity<DocumentEvent>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || ResidentDocuments.Any(d => d.Id == x.DocumentId)));
        b.Entity<DocumentRule>().HasQueryFilter(x => x.TenantId == tenant.TenantId);
        b.Entity<ImportBatch>().HasQueryFilter(x => x.TenantId == tenant.TenantId);
        b.Entity<InvoiceLine>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Invoices.Any(i => i.Id == x.InvoiceId)));
        b.Entity<Receipt>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Residents.Any(r => r.Id == x.ResidentId)));
        b.Entity<BillingItem>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Residents.Any(r => r.Id == x.ResidentId)));
        b.Entity<Refund>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Residents.Any(r => r.Id == x.ResidentId)));
        b.Entity<Settlement>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Residents.Any(r => r.Id == x.ResidentId)));
        b.Entity<ElectricityShare>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Residents.Any(r => r.Id == x.ResidentId)));
        b.Entity<PaymentOrder>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Residents.Any(r => r.Id == x.ResidentId)));
        b.Entity<Meter>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Properties.Any(p => p.Id == x.PropertyId)));
        b.Entity<MeterReading>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Meters.Any(m => m.Id == x.MeterId)));
        b.Entity<BookEntry>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Records.Any(r => r.Id == x.RecordId)));
        b.Entity<RecurringExpense>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || x.PropertyId != null && Properties.Any(p => p.Id == x.PropertyId)));
        b.Entity<GatewayAccount>().HasQueryFilter(x => x.TenantId == tenant.TenantId);
        b.Entity<GatewayEvent>().HasQueryFilter(x => x.TenantId == tenant.TenantId);
        b.Entity<StatementLine>().HasQueryFilter(x => x.TenantId == tenant.TenantId);
    }

    private static void ConfigureIdentity(ModelBuilder b)
    {
        b.Entity<Tenant>().HasIndex(x => x.Slug).IsUnique();
        b.Entity<SignupChallenge>().Property(x => x.Email).HasMaxLength(256);
        b.Entity<SignupChallenge>().Property(x => x.Name).HasMaxLength(100);
        b.Entity<SignupChallenge>().Property(x => x.Workspace).HasMaxLength(100);
        b.Entity<SignupChallenge>().Property(x => x.PasswordHash).HasMaxLength(500);
        b.Entity<SignupChallenge>().Property(x => x.TokenHash).HasMaxLength(128);
        b.Entity<SignupChallenge>().HasIndex(x => x.TokenHash).IsUnique();
        b.Entity<SignupChallenge>().HasIndex(x => new { x.Email, x.ExpiresAt });
        b.Entity<SignupChallenge>().Property(x => x.ConsumedAt).IsConcurrencyToken();
        b.Entity<AppUser>().HasIndex(x => new { x.TenantId, x.Email }).IsUnique();
        b.Entity<AppUser>().HasOne(x => x.Resident).WithOne(x => x.User).HasForeignKey<AppUser>(x => x.ResidentId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<RefreshToken>().Property(x => x.RevokedAt).IsConcurrencyToken();
        b.Entity<RefreshToken>().HasIndex(x => x.TokenHash).IsUnique();
        b.Entity<RefreshToken>().HasIndex(x => new { x.UserId, x.RevokedAt });
        b.Entity<RefreshToken>().HasIndex(x => new { x.SessionId, x.RevokedAt });
        b.Entity<OtpChallenge>().HasIndex(x => new { x.UserId, x.CreatedAt });
        b.Entity<OtpChallenge>().Property(x => x.Purpose).HasMaxLength(16).HasDefaultValue("SignIn");
        b.Entity<OtpChallenge>().Property(x => x.Target).HasMaxLength(20).HasDefaultValue("");
        b.Entity<PropertyMembership>().Property(x => x.Modules).HasMaxLength(400).HasDefaultValue("");
        b.Entity<OtpChallenge>().HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<PropertyMembership>().HasIndex(x => new { x.TenantId, x.UserId, x.PropertyId }).IsUnique();
        b.Entity<PropertyMembership>().HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<PropertyMembership>().HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<AuditEntry>().HasIndex(x => new { x.TenantId, x.Id });
    }

    private static void ConfigureProperties(ModelBuilder b)
    {
        b.Entity<Property>().HasIndex(x => new { x.TenantId, x.Name }).IsUnique();
        b.Entity<Property>().HasIndex(x => x.Slug).IsUnique();
        foreach (var (name, length) in new[] { ("Slug", 60), ("Phone", 30), ("Email", 256), ("WhatsApp", 30), ("Address", 300), ("City", 80), ("State", 80), ("Pincode", 12), ("MapUrl", 500), ("Amenities", 1000), ("CheckInTime", 5), ("CheckOutTime", 5), ("Food", 40) })
            b.Entity<Property>().Property(name).HasMaxLength(length);
        foreach (var (name, length) in new[] { ("Description", 3000), ("DepositPolicy", 1000), ("VisitorPolicy", 1000), ("HouseRules", 3000), ("FaqJson", 8000) })
            b.Entity<Property>().Property(name).HasMaxLength(length);
        b.Entity<Property>().Property(x => x.NoticeDays).HasDefaultValue(30).HasSentinel(-1);
        b.Entity<Property>().Property(x => x.FaqJson).HasDefaultValue("[]");
        b.Entity<Room>().HasIndex(x => new { x.TenantId, x.PropertyId, x.Number }).IsUnique();
        b.Entity<Room>().HasIndex(x => new { x.TenantId, x.PropertyId, x.Floor });
        b.Entity<Room>().Property(x => x.Name).HasMaxLength(80).HasDefaultValue("");
        b.Entity<Room>().Property(x => x.Deposit).HasPrecision(18, 2);
        b.Entity<Room>().Property(x => x.Condition).HasMaxLength(20).HasDefaultValue("Good");
        b.Entity<Room>().Property(x => x.Rent).HasPrecision(18, 2);
        b.Entity<Room>().Property(x => x.Side).HasDefaultValue("Auto");
        b.Entity<Room>().Property(x => x.Layout).HasDefaultValue("Auto");
        b.Entity<Room>().Property(x => x.PhotosJson).HasDefaultValue("[]");
        b.Entity<BedHold>().HasIndex(x => new { x.TenantId, x.RoomId, x.Bed }).IsUnique();
        b.Entity<BedHold>().HasIndex(x => x.ExpiresAt);
        b.Entity<BedHold>().HasOne<Room>().WithMany().HasForeignKey(x => x.RoomId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<BedEvent>().HasIndex(x => new { x.TenantId, x.RoomId, x.Id });
        b.Entity<BedEvent>().HasOne<Room>().WithMany().HasForeignKey(x => x.RoomId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<PropertyPhoto>().HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<PropertyPhoto>().Property(x => x.Kind).HasMaxLength(16);
        b.Entity<PropertyPhoto>().Property(x => x.Caption).HasMaxLength(120);
        b.Entity<PropertyPhoto>().Property(x => x.StorageKey).HasMaxLength(200);
        b.Entity<PropertyPhoto>().HasIndex(x => new { x.TenantId, x.PropertyId, x.Kind, x.TargetId });
    }

    private void ConfigureResidents(ModelBuilder b)
    {
        b.Entity<Resident>().Property(x => x.Rent).HasPrecision(18, 2);
        b.Entity<Resident>().Property(x => x.Deposit).HasPrecision(18, 2);
        b.Entity<Resident>().Property(x => x.Refund).HasPrecision(18, 2);
        b.Entity<Resident>().Property(x => x.ApplyRent).HasPrecision(18, 2);
        b.Entity<Resident>().Property(x => x.Damage).HasPrecision(18, 2);
        b.Entity<Resident>().HasIndex(x => new { x.TenantId, x.Status, x.JoinedOn });
        b.Entity<Resident>().HasIndex(x => new { x.TenantId, x.Status, x.ExpectedVacating });
        b.Entity<Resident>().HasIndex(x => x.ReceiptTokenHash).IsUnique();
        foreach (var (name, length) in new[] { ("Address", 500), ("Occupation", 60), ("GuardianName", 150), ("GuardianPhone", 30), ("ReceiptTokenHash", 64) }) b.Entity<Resident>().Property(name).HasMaxLength(length);
        // One active resident per bed. This is the last line of defence against double allocation.
        b.Entity<Resident>().HasIndex(x => new { x.TenantId, x.RoomId, x.Bed }).IsUnique().HasFilter(Database.IsNpgsql()
            ? "\"Status\" = 'Active' AND \"RoomId\" IS NOT NULL AND \"Bed\" IS NOT NULL"
            : "[Status] = 'Active' AND [RoomId] IS NOT NULL AND [Bed] IS NOT NULL");
        b.Entity<ResidentDocument>().HasOne(x => x.Resident).WithMany().HasForeignKey(x => x.ResidentId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<ResidentDocument>().HasIndex(x => new { x.TenantId, x.ResidentId, x.DocumentType, x.IsCurrent });
        b.Entity<ResidentDocument>().Property(x => x.Content).HasColumnType(Database.IsNpgsql() ? "bytea" : "varbinary(max)");
        b.Entity<ResidentDocument>().Property(x => x.StorageKey).HasMaxLength(200);
        b.Entity<Invoice>().HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<Receipt>().HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<Refund>().HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<DepositEntry>().HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<Invoice>().Property(x => x.Amount).HasPrecision(18, 2);
        b.Entity<Invoice>().HasIndex(x => new { x.TenantId, x.ResidentId, x.Month });
        b.Entity<Invoice>().HasIndex(x => new { x.TenantId, x.ResidentId, x.PeriodKey }).IsUnique();
        b.Entity<Invoice>().HasIndex(x => new { x.TenantId, x.DueDate });
        b.Entity<Payment>().Property(x => x.Amount).HasPrecision(18, 2);
        b.Entity<Payment>().Property(x => x.IdempotencyKey).HasMaxLength(128);
        b.Entity<Payment>().HasIndex(x => new { x.TenantId, x.InvoiceId });
        b.Entity<Payment>().HasIndex(x => new { x.TenantId, x.PaidOn });
        b.Entity<Payment>().HasIndex(x => new { x.TenantId, x.IdempotencyKey }).IsUnique();
        b.Entity<DepositEntry>().HasOne<Resident>().WithMany().HasForeignKey(x => x.ResidentId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<DepositEntry>().Property(x => x.Amount).HasPrecision(18, 2);
        b.Entity<DepositEntry>().Property(x => x.IdempotencyKey).HasMaxLength(128);
        b.Entity<DepositEntry>().HasIndex(x => new { x.TenantId, x.IdempotencyKey }).IsUnique();
    }

    private static void ConfigureOperations(ModelBuilder b)
    {
        b.Entity<OperationalRecord>().HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<OperationalRecord>().Property(x => x.SearchText).HasDefaultValue("");
        b.Entity<OperationalRecord>().HasIndex(x => new { x.TenantId, x.PropertyId });
        b.Entity<OperationalRecord>().HasIndex(x => new { x.TenantId, x.Module, x.Status, x.RecordDate });
        b.Entity<OperationalRecord>().HasIndex(x => new { x.TenantId, x.ResidentId, x.Module, x.Status });
        b.Entity<OperationalRecord>().HasIndex(x => new { x.TenantId, x.Module, x.CreatedAt });
        b.Entity<MaintenanceTicket>().HasOne<OperationalRecord>().WithMany().HasForeignKey(x => x.RecordId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<MaintenanceTicket>().HasOne<AppUser>().WithMany().HasForeignKey(x => x.AssigneeUserId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<MaintenanceTicket>().Property(x => x.AssigneeName).HasMaxLength(200);
        b.Entity<MaintenanceTicket>().Property(x => x.ResolutionNote).HasMaxLength(500);
        b.Entity<MaintenanceTicket>().HasIndex(x => new { x.TenantId, x.RecordId }).IsUnique();
        b.Entity<MaintenanceTicket>().HasIndex(x => new { x.TenantId, x.ResolvedAt, x.DueAt });
        b.Entity<MaintenanceEvent>().HasOne<OperationalRecord>().WithMany().HasForeignKey(x => x.RecordId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<MaintenanceEvent>().Property(x => x.Kind).HasMaxLength(40);
        b.Entity<MaintenanceEvent>().Property(x => x.Note).HasMaxLength(500);
        b.Entity<MaintenanceEvent>().HasIndex(x => new { x.TenantId, x.RecordId, x.Id });
        b.Entity<Attachment>().Property(x => x.OwnerType).HasMaxLength(20);
        b.Entity<Attachment>().Property(x => x.FileName).HasMaxLength(120);
        b.Entity<Attachment>().Property(x => x.ContentType).HasMaxLength(60);
        b.Entity<Attachment>().Property(x => x.StorageKey).HasMaxLength(200);
        b.Entity<Attachment>().HasIndex(x => new { x.TenantId, x.OwnerType, x.OwnerId });
    }

    private static void ConfigureAutomation(ModelBuilder b)
    {
        b.Entity<AutomationSetting>().Property(x => x.Key).HasMaxLength(40);
        b.Entity<AutomationSetting>().Property(x => x.RunHour).HasDefaultValue(6).HasSentinel(-1);
        b.Entity<AutomationSetting>().Property(x => x.OptionsJson).HasMaxLength(1000).HasDefaultValue("{}");
        b.Entity<AutomationSetting>().Property(x => x.TimeZone).HasMaxLength(100).HasDefaultValue("Asia/Kolkata");
        b.Entity<AutomationSetting>().HasIndex(x => new { x.TenantId, x.ScopeId, x.Key }).IsUnique();
        b.Entity<AutomationRun>().Property(x => x.Key).HasMaxLength(40);
        b.Entity<AutomationRun>().Property(x => x.PeriodKey).HasMaxLength(20);
        b.Entity<AutomationRun>().Property(x => x.Status).HasMaxLength(16);
        b.Entity<AutomationRun>().Property(x => x.Summary).HasMaxLength(500);
        b.Entity<AutomationRun>().HasIndex(x => new { x.TenantId, x.ScopeId, x.Key, x.PeriodKey }).IsUnique();
        // The worker looks for unfinished runs across every workspace.
        b.Entity<AutomationRun>().HasIndex(x => new { x.Status, x.NextAttemptAt });
        b.Entity<Notification>().Property(x => x.Category).HasMaxLength(40);
        b.Entity<Notification>().Property(x => x.Title).HasMaxLength(160);
        b.Entity<Notification>().Property(x => x.Body).HasMaxLength(1000);
        b.Entity<Notification>().HasIndex(x => new { x.TenantId, x.ReadAt, x.Id });
        b.Entity<NotificationDelivery>().Property(x => x.Channel).HasMaxLength(16);
        b.Entity<NotificationDelivery>().Property(x => x.Recipient).HasMaxLength(256);
        b.Entity<NotificationDelivery>().Property(x => x.Subject).HasMaxLength(160);
        b.Entity<NotificationDelivery>().Property(x => x.Body).HasMaxLength(2000);
        b.Entity<NotificationDelivery>().Property(x => x.Status).HasMaxLength(16);
        b.Entity<NotificationDelivery>().Property(x => x.Error).HasMaxLength(300);
        b.Entity<NotificationDelivery>().Property(x => x.DedupeKey).HasMaxLength(120);
        b.Entity<NotificationDelivery>().HasIndex(x => new { x.TenantId, x.DedupeKey }).IsUnique();
        b.Entity<NotificationDelivery>().HasIndex(x => new { x.Status, x.NextAttemptAt });
    }

    // A filtered unique index, written for either database.
    void One<T>(ModelBuilder b, System.Linq.Expressions.Expression<Func<T, object?>> columns, string openColumn) where T : class =>
        b.Entity<T>().HasIndex(columns).IsUnique().HasFilter(Database.IsNpgsql() ? $"\"{openColumn}\" IS NULL" : $"[{openColumn}] IS NULL");

    private void ConfigureStays(ModelBuilder b)
    {
        b.Entity<Floor>().Property(x => x.Name).HasMaxLength(60);
        b.Entity<Floor>().HasIndex(x => new { x.TenantId, x.PropertyId, x.Level }).IsUnique();
        b.Entity<Floor>().HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<BedProfile>().Property(x => x.Label).HasMaxLength(40);
        b.Entity<BedProfile>().Property(x => x.Rent).HasPrecision(18, 2);
        b.Entity<BedProfile>().HasIndex(x => new { x.TenantId, x.RoomId, x.Bed }).IsUnique();
        b.Entity<BedProfile>().HasOne<Room>().WithMany().HasForeignKey(x => x.RoomId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<Occupancy>().Property(x => x.Rent).HasPrecision(18, 2);
        b.Entity<Occupancy>().Property(x => x.Reason).HasMaxLength(40);
        b.Entity<Occupancy>().HasOne<Resident>().WithMany().HasForeignKey(x => x.ResidentId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<Occupancy>().HasOne<Room>().WithMany().HasForeignKey(x => x.RoomId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<Occupancy>().HasIndex(x => new { x.TenantId, x.ResidentId, x.FromDate });
        // The second line of defence: nobody is in two beds, and no bed has two people.
        One<Occupancy>(b, x => new { x.TenantId, x.RoomId, x.Bed }, "ToDate");
        One<Occupancy>(b, x => new { x.TenantId, x.ResidentId }, "ToDate");
        b.Entity<TransferDetail>().Property(x => x.OldRent).HasPrecision(18, 2);
        b.Entity<TransferDetail>().Property(x => x.NewRent).HasPrecision(18, 2);
        b.Entity<TransferDetail>().Property(x => x.DepositDifference).HasPrecision(18, 2);
        b.Entity<TransferDetail>().HasIndex(x => new { x.TenantId, x.RecordId }).IsUnique();
        b.Entity<TransferDetail>().HasIndex(x => new { x.CompletedAt, x.EffectiveOn });
        b.Entity<TransferDetail>().HasOne<OperationalRecord>().WithMany().HasForeignKey(x => x.RecordId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<TransferDetail>().HasOne<Resident>().WithMany().HasForeignKey(x => x.ResidentId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<ResidentNote>().Property(x => x.Text).HasMaxLength(1000);
        b.Entity<ResidentNote>().HasIndex(x => new { x.TenantId, x.ResidentId, x.Id });
        b.Entity<ResidentNote>().HasOne<Resident>().WithMany().HasForeignKey(x => x.ResidentId).OnDelete(DeleteBehavior.Restrict);
        foreach (var (name, length) in new[] { ("Kind", 30), ("FromStatus", 30), ("ToStatus", 30), ("Note", 500) }) b.Entity<RecordEvent>().Property(name).HasMaxLength(length);
        b.Entity<RecordEvent>().HasIndex(x => new { x.TenantId, x.RecordId, x.Id });
        b.Entity<RecordEvent>().HasOne<OperationalRecord>().WithMany().HasForeignKey(x => x.RecordId).OnDelete(DeleteBehavior.Restrict);
    }

    private static void ConfigureBookings(ModelBuilder b)
    {
        foreach (var (name, length) in new[] { ("PhoneKey", 15), ("EmailKey", 256), ("Cooling", 10), ("Source", 40), ("CloseReason", 300) }) b.Entity<BookingDetail>().Property(name).HasMaxLength(length);
        b.Entity<BookingDetail>().Property(x => x.Budget).HasPrecision(18, 2);
        b.Entity<BookingDetail>().HasIndex(x => new { x.TenantId, x.RecordId }).IsUnique();
        b.Entity<BookingDetail>().HasIndex(x => new { x.TenantId, x.PhoneKey });
        b.Entity<BookingDetail>().HasIndex(x => new { x.TenantId, x.FollowUpOn });
        b.Entity<BookingDetail>().HasOne<OperationalRecord>().WithMany().HasForeignKey(x => x.RecordId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<BookingDetail>().HasOne<AppUser>().WithMany().HasForeignKey(x => x.AssigneeUserId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<BookingAdvance>().Property(x => x.Amount).HasPrecision(18, 2);
        foreach (var (name, length) in new[] { ("Method", 20), ("Reference", 200), ("Status", 16), ("IdempotencyKey", 128) }) b.Entity<BookingAdvance>().Property(name).HasMaxLength(length);
        b.Entity<BookingAdvance>().HasIndex(x => new { x.TenantId, x.RecordId });
        b.Entity<BookingAdvance>().HasIndex(x => new { x.TenantId, x.IdempotencyKey }).IsUnique();
        b.Entity<BookingAdvance>().HasOne<OperationalRecord>().WithMany().HasForeignKey(x => x.RecordId).OnDelete(DeleteBehavior.Restrict);
        foreach (var (name, length) in new[] { ("Kind", 20), ("FileName", 120), ("FileHash", 64), ("Status", 16) }) b.Entity<ImportBatch>().Property(name).HasMaxLength(length);
        b.Entity<ImportBatch>().HasIndex(x => new { x.TenantId, x.Kind, x.FileHash });
    }

    private static void ConfigureOnboarding(ModelBuilder b)
    {
        foreach (var (name, length) in new[] { ("TokenHash", 64), ("Status", 20), ("Name", 150), ("Phone", 30), ("Email", 256), ("Address", 500), ("Occupation", 60), ("Organization", 200), ("EmergencyName", 150), ("EmergencyPhone", 30), ("GuardianName", 150), ("GuardianPhone", 30), ("RoomPreference", 60), ("ReviewNote", 500) })
            b.Entity<Onboarding>().Property(name).HasMaxLength(length);
        b.Entity<Onboarding>().HasIndex(x => x.TokenHash).IsUnique();
        b.Entity<Onboarding>().HasIndex(x => new { x.TenantId, x.Status, x.Id });
        b.Entity<Onboarding>().HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<Onboarding>().HasOne<Resident>().WithMany().HasForeignKey(x => x.ResidentId).OnDelete(DeleteBehavior.Restrict);
        foreach (var (name, length) in new[] { ("DocumentType", 40), ("FileName", 120), ("ContentType", 60), ("StorageKey", 200), ("Status", 16), ("Note", 500) }) b.Entity<OnboardingDocument>().Property(name).HasMaxLength(length);
        b.Entity<OnboardingDocument>().HasIndex(x => new { x.TenantId, x.OnboardingId, x.DocumentType }).IsUnique();
        b.Entity<OnboardingDocument>().HasOne<Onboarding>().WithMany().HasForeignKey(x => x.OnboardingId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<OnboardingEvent>().Property(x => x.Status).HasMaxLength(40);
        b.Entity<OnboardingEvent>().Property(x => x.Note).HasMaxLength(500);
        b.Entity<OnboardingEvent>().HasIndex(x => new { x.TenantId, x.OnboardingId, x.Id });
        b.Entity<OnboardingEvent>().HasOne<Onboarding>().WithMany().HasForeignKey(x => x.OnboardingId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<DocumentRule>().Property(x => x.DocumentType).HasMaxLength(40);
        b.Entity<DocumentRule>().HasIndex(x => new { x.TenantId, x.DocumentType }).IsUnique();
        b.Entity<DocumentEvent>().Property(x => x.Status).HasMaxLength(16);
        b.Entity<DocumentEvent>().Property(x => x.Note).HasMaxLength(500);
        b.Entity<DocumentEvent>().HasIndex(x => new { x.TenantId, x.DocumentId, x.Id });
        b.Entity<DocumentEvent>().HasOne<ResidentDocument>().WithMany().HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Restrict);
    }

    private void ConfigureFinance(ModelBuilder b)
    {
        void Lengths<T>(params (string Name, int Length)[] columns) where T : class { foreach (var (name, length) in columns) b.Entity<T>().Property(name).HasMaxLength(length); }
        void Money<T>(params string[] columns) where T : class { foreach (var name in columns) b.Entity<T>().Property(name).HasPrecision(18, 2); }
        void Belongs<T, TOwner>(string key) where T : class where TOwner : class => b.Entity<T>().HasOne<TOwner>().WithMany().HasForeignKey(key).OnDelete(DeleteBehavior.Restrict);

        Lengths<Property>(("BillingCycle", 10), ("LateFeeMode", 10));
        Money<Property>("LateFeeAmount", "LateFeeCap", "ExpenseApprovalOver");
        b.Entity<Property>().Property(x => x.BillingCycle).HasDefaultValue("Calendar");
        b.Entity<Property>().Property(x => x.LateFeeMode).HasDefaultValue("None");
        Lengths<Resident>(("RentPlan", 10), ("BillingCycle", 10));
        Money<Resident>("DepositAgreed");
        b.Entity<Resident>().Property(x => x.RentPlan).HasDefaultValue("Monthly");
        b.Entity<Resident>().Property(x => x.BillingCycle).HasDefaultValue("");
        Lengths<Invoice>(("Kind", 20), ("PeriodKey", 60), ("CancelReason", 300));
        b.Entity<Invoice>().Property(x => x.Kind).HasDefaultValue("Rent");
        b.Entity<Invoice>().Property(x => x.CancelReason).HasDefaultValue("");
        Lengths<DepositEntry>(("Method", 20), ("Reference", 200), ("Note", 300));
        foreach (var name in new[] { "Method", "Reference", "Note" }) b.Entity<DepositEntry>().Property(name).HasDefaultValue("");

        Lengths<InvoiceLine>(("Kind", 20), ("Description", 200), ("DedupeKey", 80));
        Money<InvoiceLine>("Amount");
        b.Entity<InvoiceLine>().HasOne(x => x.Invoice).WithMany(x => x.Lines).HasForeignKey(x => x.InvoiceId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<InvoiceLine>().HasIndex(x => new { x.TenantId, x.DedupeKey }).IsUnique();
        b.Entity<InvoiceLine>().HasIndex(x => new { x.TenantId, x.OccurredOn, x.Kind });

        Lengths<Receipt>(("Method", 20), ("Reference", 200), ("ReferenceKey", 100), ("Status", 12), ("Source", 12), ("Note", 300), ("IdempotencyKey", 128), ("GatewayPaymentId", 60));
        Money<Receipt>("Amount");
        b.Entity<Receipt>().HasOne(x => x.Resident).WithMany().HasForeignKey(x => x.ResidentId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<Receipt>().HasIndex(x => new { x.TenantId, x.IdempotencyKey }).IsUnique();
        b.Entity<Receipt>().HasIndex(x => new { x.TenantId, x.ReferenceKey }).IsUnique();
        b.Entity<Receipt>().HasIndex(x => new { x.TenantId, x.GatewayPaymentId }).IsUnique();
        b.Entity<Receipt>().HasIndex(x => new { x.TenantId, x.ReversesId }).IsUnique();
        b.Entity<Receipt>().HasIndex(x => new { x.TenantId, x.ReceivedOn });
        b.Entity<Receipt>().HasIndex(x => new { x.TenantId, x.ResidentId });
        b.Entity<Payment>().HasOne(x => x.Receipt).WithMany().HasForeignKey(x => x.ReceiptId).OnDelete(DeleteBehavior.Restrict);

        Lengths<BillingItem>(("Kind", 20), ("Description", 200), ("Mode", 10));
        Money<BillingItem>("Amount");
        Belongs<BillingItem, Resident>("ResidentId");
        b.Entity<BillingItem>().HasIndex(x => new { x.TenantId, x.ResidentId });

        Lengths<Refund>(("Source", 10), ("Status", 12), ("Reason", 300), ("Method", 20), ("Reference", 200), ("Note", 300), ("GatewayRefundId", 60), ("IdempotencyKey", 128));
        Money<Refund>("Amount");
        b.Entity<Refund>().HasOne(x => x.Resident).WithMany().HasForeignKey(x => x.ResidentId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<Refund>().HasIndex(x => new { x.TenantId, x.Status });
        b.Entity<Refund>().HasIndex(x => new { x.TenantId, x.IdempotencyKey }).IsUnique();
        b.Entity<Refund>().HasIndex(x => new { x.TenantId, x.GatewayRefundId }).IsUnique();
        // One refund of each kind for a settlement, however often it is completed.
        b.Entity<Refund>().HasIndex(x => new { x.TenantId, x.SettlementId, x.Source }).IsUnique().HasFilter($"{Column("SettlementId")} IS NOT NULL");
        Belongs<Refund, Settlement>("SettlementId");

        Lengths<Settlement>(("Status", 12));
        Money<Settlement>("Charges", "Credits", "DepositHeld", "Payable", "Refundable");
        b.Entity<Settlement>().HasOne(x => x.Resident).WithMany().HasForeignKey(x => x.ResidentId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<Settlement>().HasIndex(x => new { x.TenantId, x.ResidentId }).IsUnique().HasFilter($"{Column("Status")} <> 'Cancelled'");
        b.Entity<DepositEntry>().HasIndex(x => new { x.TenantId, x.RefundId }).IsUnique();

        Lengths<Meter>(("Scope", 12), ("Name", 80), ("Serial", 60), ("Sharing", 8));
        b.Entity<Meter>().Property(x => x.Rate).HasPrecision(18, 4);
        Money<Meter>("FixedCharge", "StartReading");
        Belongs<Meter, Property>("PropertyId");
        Belongs<Meter, Room>("RoomId");
        b.Entity<Meter>().HasIndex(x => new { x.TenantId, x.PropertyId, x.Name }).IsUnique();
        Lengths<MeterReading>(("Status", 12), ("Note", 300));
        Money<MeterReading>("Previous", "Current", "FixedCharge", "Amount");
        b.Entity<MeterReading>().Property(x => x.Rate).HasPrecision(18, 4);
        b.Entity<MeterReading>().HasOne(x => x.Meter).WithMany().HasForeignKey(x => x.MeterId).OnDelete(DeleteBehavior.Restrict);
        // One live reading for a meter on any day. A cancelled one can be entered again.
        b.Entity<MeterReading>().HasIndex(x => new { x.TenantId, x.MeterId, x.ReadOn }).IsUnique().HasFilter($"{Column("Status")} <> 'Cancelled'");
        b.Entity<ElectricityShare>().Property(x => x.Units).HasPrecision(18, 2);
        Money<ElectricityShare>("Amount");
        Belongs<ElectricityShare, MeterReading>("ReadingId");
        Belongs<ElectricityShare, Resident>("ResidentId");
        b.Entity<ElectricityShare>().HasIndex(x => new { x.TenantId, x.ReadingId, x.ResidentId }).IsUnique();

        Lengths<BookEntry>(("Direction", 8), ("Category", 60), ("Method", 20), ("PaidTo", 150), ("RecurrenceKey", 60));
        Money<BookEntry>("Amount");
        Belongs<BookEntry, OperationalRecord>("RecordId");
        b.Entity<BookEntry>().HasIndex(x => new { x.TenantId, x.RecordId }).IsUnique();
        b.Entity<BookEntry>().HasIndex(x => new { x.TenantId, x.RecurrenceKey }).IsUnique();
        Lengths<RecurringExpense>(("Category", 60), ("Subject", 200), ("Method", 20), ("PaidTo", 150));
        Money<RecurringExpense>("Amount");
        Belongs<RecurringExpense, Property>("PropertyId");
        b.Entity<RecurringExpense>().HasIndex(x => x.TenantId);

        Lengths<GatewayAccount>(("Provider", 20), ("KeyId", 60), ("SecretProtected", 500), ("WebhookSecretProtected", 500), ("WebhookKey", 64));
        b.Entity<GatewayAccount>().HasIndex(x => x.TenantId).IsUnique();
        b.Entity<GatewayAccount>().HasIndex(x => x.WebhookKey).IsUnique();
        Lengths<PaymentOrder>(("InvoiceIdsJson", 1000), ("Status", 12), ("ProviderOrderId", 60), ("ProviderPaymentId", 60), ("Problem", 300), ("IdempotencyKey", 128));
        Money<PaymentOrder>("Amount");
        b.Entity<PaymentOrder>().HasOne(x => x.Resident).WithMany().HasForeignKey(x => x.ResidentId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<PaymentOrder>().HasIndex(x => new { x.TenantId, x.ProviderOrderId }).IsUnique();
        b.Entity<PaymentOrder>().HasIndex(x => new { x.TenantId, x.IdempotencyKey }).IsUnique();
        b.Entity<PaymentOrder>().HasIndex(x => new { x.Status, x.CreatedAt });
        Lengths<GatewayEvent>(("EventId", 80), ("Type", 40), ("Status", 12), ("ProviderOrderId", 60), ("ProviderPaymentId", 60), ("Note", 300));
        Money<GatewayEvent>("Amount");
        b.Entity<GatewayEvent>().HasIndex(x => new { x.TenantId, x.EventId }).IsUnique();
        Lengths<StatementLine>(("Reference", 200), ("Description", 500), ("LineKey", 64), ("Status", 12), ("Note", 300));
        Money<StatementLine>("Amount");
        Belongs<StatementLine, ImportBatch>("BatchId");
        b.Entity<StatementLine>().HasIndex(x => new { x.TenantId, x.LineKey }).IsUnique();
        b.Entity<StatementLine>().HasIndex(x => new { x.TenantId, x.ReceiptId }).IsUnique();
        b.Entity<StatementLine>().HasIndex(x => new { x.TenantId, x.Status, x.PostedOn });
    }

    bool acrossWorkspaces;

    // For the few actions that write to a workspace other than the caller's: asking a property for access, sending it an
    // enquiry, and platform support. Each names the workspace itself.
    public async Task SaveAcrossWorkspaces(CancellationToken cancellationToken = default)
    {
        acrossWorkspaces = true;
        try { await SaveChangesAsync(cancellationToken); }
        finally { acrossWorkspaces = false; }
    }

    // A column name as this database writes it, for index filters.
    private string Column(string name) => Database.IsNpgsql() ? $"\"{name}\"" : $"[{name}]";

    public override int SaveChanges() { Place(PlacesOf(Unplaced()).ToList()); Prepare(); return base.SaveChanges(); }
    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        if (Unplaced() is { Count: > 0 } ids) Place(await PlacesOf(ids).ToListAsync(cancellationToken));
        Prepare();
        return await base.SaveChangesAsync(cancellationToken);
    }

    // New money is marked with the property where the resident stays now.
    private sealed record PlaceOf(int ResidentId, int? PropertyId);
    private IEnumerable<IPlacedMoney> NewMoney() => ChangeTracker.Entries<IPlacedMoney>().Where(x => x.State == EntityState.Added && x.Entity.PropertyId == null && x.Entity.ResidentId > 0).Select(x => x.Entity);
    private List<int> Unplaced() => NewMoney().Select(m => m.ResidentId).Distinct().ToList();
    private IQueryable<PlaceOf> PlacesOf(List<int> residents) => Residents.IgnoreQueryFilters().AsNoTracking().Where(r => residents.Contains(r.Id)).Select(r => new PlaceOf(r.Id, r.Room == null ? null : (int?)r.Room.PropertyId));
    private void Place(List<PlaceOf> places)
    {
        var at = places.ToDictionary(p => p.ResidentId, p => p.PropertyId);
        foreach (var money in NewMoney().ToList()) money.PropertyId = at.GetValueOrDefault(money.ResidentId);
    }

    private void Prepare()
    {
        PrepareInvoices();
        ProtectHistory();
        foreach (var entry in ChangeTracker.Entries<TenantEntity>().Where(x => x.State == EntityState.Added))
        {
            if (entry.Entity.TenantId == 0) entry.Entity.TenantId = tenant.TenantId;
            if (entry.Entity.TenantId == 0) throw new InvalidOperationException("Tenant context is required.");
            // Quietly moving the row to the caller's workspace would hide the mistake and lose the row.
            if (tenant.TenantId > 0 && entry.Entity.TenantId != tenant.TenantId && !acrossWorkspaces) throw new InvalidOperationException("This row belongs to another workspace.");
        }
        foreach (var entry in ChangeTracker.Entries<OperationalRecord>().Where(x => x.State is EntityState.Added or EntityState.Modified))
            entry.Entity.SearchText = SearchTextFor(entry.Entity.DataJson);
    }

    // Every invoice has a key for what it bills and lines that add up to its amount, whoever creates it.
    private void PrepareInvoices()
    {
        foreach (var entry in ChangeTracker.Entries<Invoice>().Where(x => x.State == EntityState.Added).ToList())
        {
            var invoice = entry.Entity;
            invoice.PeriodKey ??= $"rent:{invoice.Month}";
            if (invoice.Lines.Count == 0) invoice.Lines.Add(new InvoiceLine { Kind = invoice.Kind, Description = $"{invoice.Kind} for {invoice.Month}", Amount = invoice.Amount, OccurredOn = invoice.PeriodStart ?? invoice.DueDate });
            foreach (var line in invoice.Lines.Where(l => l.TenantId == 0)) line.TenantId = invoice.TenantId;
            if (invoice.Lines.Sum(l => l.Amount) != invoice.Amount) throw new InvalidOperationException("An invoice's lines must add up to its amount.");
        }
    }

    // Money that has been recorded is never edited or removed. A correction is a new, opposite entry.
    private void ProtectHistory()
    {
        static bool Changed(Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry entry, params string[] columns) => entry.State == EntityState.Deleted || entry.State == EntityState.Modified && columns.Any(c => entry.Property(c).IsModified && !Equals(entry.Property(c).OriginalValue, entry.Property(c).CurrentValue));
        // An invoice's amount moves only together with a line that says why.
        foreach (var entry in ChangeTracker.Entries<Invoice>().Where(x => x.State == EntityState.Modified))
        {
            var added = ChangeTracker.Entries<InvoiceLine>().Where(l => l.State == EntityState.Added && (l.Entity.InvoiceId == entry.Entity.Id || ReferenceEquals(l.Entity.Invoice, entry.Entity))).Sum(l => l.Entity.Amount);
            if (entry.Entity.Amount != entry.Property(x => x.Amount).OriginalValue + added) throw new InvalidOperationException("An invoice's amount changes only by adding a line.");
        }
        foreach (var entry in ChangeTracker.Entries())
            if (entry.Entity switch
            {
                InvoiceLine => Changed(entry, "InvoiceId", "Amount", "Kind", "OccurredOn"),
                Payment => Changed(entry, "InvoiceId", "Amount", "Method", "PaidOn", "ReceiptId"),
                DepositEntry => Changed(entry, "ResidentId", "Amount", "Kind", "OccurredOn"),
                Receipt => Changed(entry, "ResidentId", "Amount", "Method", "ReceivedOn", "ReversesId"),
                SubscriptionInvoice => Changed(entry, "Number", "PlanId", "Cycle", "Price", "Unused", "Discount", "Credit", "Tax", "Total") || !Equals(entry.Property("Status").OriginalValue, "Open") && Changed(entry, "PeriodStart", "PeriodEnd"),
                SubscriptionPayment => Changed(entry, "InvoiceId", "Amount") || entry.State == EntityState.Modified && Equals(entry.Property("Status").OriginalValue, "Paid") && Changed(entry, "Status", "ProviderPaymentId"),
                SubscriptionCredit => Changed(entry, "Amount", "InvoiceId"),
                _ => false
            }) throw new InvalidOperationException("Recorded money cannot be changed. Add a reversing entry instead.");
    }

    // Values only, lower case, so a search never matches field names or attachment bytes.
    public static string SearchTextFor(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return "";
            return string.Join(' ', document.RootElement.EnumerateObject()
                .Where(p => !p.Name.StartsWith("attachment", StringComparison.Ordinal) && p.Value.ValueKind != JsonValueKind.Null)
                .Select(p => p.Value.ToString())).ToLowerInvariant();
        }
        catch (JsonException) { return ""; }
    }
}

public sealed class TenantContext(IHttpContextAccessor accessor) : ITenantContext
{
    private int? background;
    // For scheduled work, which has no signed-in user. Never call this from a request-scoped context.
    public void UseBackgroundTenant(int tenantId) => background = tenantId;
    private string? Claim(string type) => accessor.HttpContext?.User.FindFirst(type)?.Value;
    public int TenantId => background ?? (int.TryParse(Claim("tenant_id"), out var id) ? id : 0);
    public int UserId => background == null && int.TryParse(Claim(ClaimTypes.NameIdentifier), out var id) ? id : 0;
    public string Role => background != null ? "" : Claim(ClaimTypes.Role) ?? Claim("role") ?? "";
}
