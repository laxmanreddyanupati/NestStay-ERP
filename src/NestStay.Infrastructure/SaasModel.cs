using Microsoft.EntityFrameworkCore;
using NestStay.Domain;

namespace NestStay.Infrastructure;

public sealed partial class NestStayDbContext
{
    public DbSet<Plan> Plans => Set<Plan>();
    public DbSet<TenantProfile> TenantProfiles => Set<TenantProfile>();
    public DbSet<Subscription> Subscriptions => Set<Subscription>();
    public DbSet<SubscriptionEvent> SubscriptionEvents => Set<SubscriptionEvent>();
    public DbSet<SubscriptionInvoice> SubscriptionInvoices => Set<SubscriptionInvoice>();
    public DbSet<SubscriptionPayment> SubscriptionPayments => Set<SubscriptionPayment>();
    public DbSet<SubscriptionRefund> SubscriptionRefunds => Set<SubscriptionRefund>();
    public DbSet<SubscriptionCredit> SubscriptionCredits => Set<SubscriptionCredit>();
    public DbSet<PromoCode> PromoCodes => Set<PromoCode>();
    public DbSet<PromoRedemption> PromoRedemptions => Set<PromoRedemption>();
    public DbSet<Referral> Referrals => Set<Referral>();
    public DbSet<SupportTicket> SupportTickets => Set<SupportTicket>();
    public DbSet<SupportMessage> SupportMessages => Set<SupportMessage>();
    public DbSet<SupportAccess> SupportAccess => Set<SupportAccess>();
    public DbSet<PlatformAnnouncement> PlatformAnnouncements => Set<PlatformAnnouncement>();
    public DbSet<UsageMonth> UsageMonths => Set<UsageMonth>();
    public DbSet<PlatformSetting> PlatformSettings => Set<PlatformSetting>();
    public DbSet<PlatformMember> PlatformMembers => Set<PlatformMember>();
    public DbSet<PlatformGatewayEvent> PlatformGatewayEvents => Set<PlatformGatewayEvent>();
    public DbSet<SalesLead> SalesLeads => Set<SalesLead>();

    // Plans, codes, announcements and settings belong to the platform and have no workspace. Everything else here is filtered
    // by workspace like the rest of the model, and only code that serves the platform looks past the filter.
    private void ConfigureSaas(ModelBuilder b)
    {
        void Lengths<T>(params (string Name, int Length)[] columns) where T : class { foreach (var (name, length) in columns) b.Entity<T>().Property(name).HasMaxLength(length); }
        void Money<T>(params string[] columns) where T : class { foreach (var name in columns) b.Entity<T>().Property(name).HasPrecision(18, 2); }
        void Belongs<T, TOwner>(string key) where T : class where TOwner : class => b.Entity<T>().HasOne<TOwner>().WithMany().HasForeignKey(key).OnDelete(DeleteBehavior.Restrict);
        void Workspace<T>() where T : TenantEntity => b.Entity<T>().HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);

        b.Entity<TenantProfile>().HasQueryFilter(x => x.TenantId == tenant.TenantId);
        b.Entity<Subscription>().HasQueryFilter(x => x.TenantId == tenant.TenantId);
        b.Entity<SubscriptionEvent>().HasQueryFilter(x => x.TenantId == tenant.TenantId);
        b.Entity<SubscriptionInvoice>().HasQueryFilter(x => x.TenantId == tenant.TenantId);
        b.Entity<SubscriptionPayment>().HasQueryFilter(x => x.TenantId == tenant.TenantId);
        b.Entity<SubscriptionRefund>().HasQueryFilter(x => x.TenantId == tenant.TenantId);
        b.Entity<SubscriptionCredit>().HasQueryFilter(x => x.TenantId == tenant.TenantId);
        b.Entity<PromoRedemption>().HasQueryFilter(x => x.TenantId == tenant.TenantId);
        b.Entity<Referral>().HasQueryFilter(x => x.TenantId == tenant.TenantId);
        b.Entity<SupportTicket>().HasQueryFilter(x => x.TenantId == tenant.TenantId);
        b.Entity<SupportMessage>().HasQueryFilter(x => x.TenantId == tenant.TenantId);
        b.Entity<SupportAccess>().HasQueryFilter(x => x.TenantId == tenant.TenantId);
        b.Entity<UsageMonth>().HasQueryFilter(x => x.TenantId == tenant.TenantId);

        Workspace<TenantProfile>(); Workspace<Subscription>(); Workspace<SubscriptionEvent>(); Workspace<SubscriptionInvoice>(); Workspace<SubscriptionPayment>();
        Workspace<SubscriptionRefund>(); Workspace<SubscriptionCredit>(); Workspace<PromoRedemption>(); Workspace<Referral>(); Workspace<SupportTicket>();
        Workspace<SupportMessage>(); Workspace<SupportAccess>(); Workspace<UsageMonth>();

        Lengths<Plan>(("Key", 40), ("Name", 60), ("Tagline", 160), ("TermsJson", 4000));
        b.Entity<Plan>().HasIndex(x => x.Key).IsUnique();
        // Saving over someone else's change to a plan is refused.
        b.Entity<Plan>().Property(x => x.Version).IsConcurrencyToken();

        Lengths<TenantProfile>(("PublicId", 16), ("Status", 16), ("StatusReason", 300), ("OwnerName", 100), ("Email", 256), ("Phone", 30), ("BillingName", 150), ("BillingEmail", 256), ("BillingPhone", 30), ("Gstin", 15), ("Address", 300), ("City", 80), ("State", 80), ("Pincode", 12),
            ("Verification", 16), ("OnboardingSteps", 200), ("BrandName", 60), ("BrandColor", 7), ("AccentColor", 7), ("BrandFooter", 200), ("SupportEmail", 256), ("SupportPhone", 30), ("LogoKey", 200), ("LogoType", 30), ("CustomDomain", 200), ("DomainToken", 64), ("ReferralCode", 16), ("PlanKey", 40));
        b.Entity<TenantProfile>().HasIndex(x => x.TenantId).IsUnique();
        b.Entity<TenantProfile>().HasIndex(x => x.PublicId).IsUnique();
        b.Entity<TenantProfile>().HasIndex(x => x.ReferralCode).IsUnique();
        // Only a checked domain is taken. Otherwise anyone could keep its real owner from entering it.
        b.Entity<TenantProfile>().HasIndex(x => x.CustomDomain).IsUnique().HasFilter($"{Column("CustomDomain")} IS NOT NULL AND {Column("DomainVerifiedAt")} IS NOT NULL");
        b.Entity<TenantProfile>().HasIndex(x => x.Status);

        Lengths<Subscription>(("TermsJson", 4000), ("Status", 16), ("Cycle", 16), ("CancelReason", 300), ("NextCycle", 16));
        Money<Subscription>("Price");
        b.Entity<Subscription>().HasIndex(x => x.TenantId).IsUnique();
        // The daily pass looks for what ends next, across every workspace.
        b.Entity<Subscription>().HasIndex(x => new { x.Status, x.EndsOn });
        Belongs<Subscription, Plan>("PlanId");
        Belongs<Subscription, Plan>("NextPlanId");

        Lengths<SubscriptionEvent>(("Kind", 40), ("FromPlan", 60), ("ToPlan", 60), ("Detail", 400));
        Money<SubscriptionEvent>("MrrBefore", "MrrAfter");
        b.Entity<SubscriptionEvent>().HasIndex(x => new { x.TenantId, x.Id });
        b.Entity<SubscriptionEvent>().HasIndex(x => new { x.CreatedAt, x.Kind });

        Lengths<SubscriptionInvoice>(("Number", 24), ("Purpose", 16), ("PlanName", 60), ("TermsJson", 4000), ("Cycle", 16), ("PromoCode", 30), ("Status", 16), ("BillTo", 1000), ("IdempotencyKey", 128));
        Money<SubscriptionInvoice>("Price", "Unused", "Discount", "Credit", "Tax", "Total");
        b.Entity<SubscriptionInvoice>().Property(x => x.TaxRate).HasPrecision(5, 2);
        b.Entity<SubscriptionInvoice>().HasIndex(x => x.Number).IsUnique();
        b.Entity<SubscriptionInvoice>().HasIndex(x => new { x.TenantId, x.IdempotencyKey }).IsUnique();
        b.Entity<SubscriptionInvoice>().HasIndex(x => new { x.TenantId, x.Status });
        b.Entity<SubscriptionInvoice>().HasIndex(x => x.PaidAt);
        Belongs<SubscriptionInvoice, Plan>("PlanId");

        Lengths<SubscriptionPayment>(("Status", 16), ("Method", 20), ("Reference", 100), ("ProviderOrderId", 60), ("ProviderPaymentId", 60), ("Problem", 300));
        Money<SubscriptionPayment>("Amount");
        Belongs<SubscriptionPayment, SubscriptionInvoice>("InvoiceId");
        b.Entity<SubscriptionPayment>().HasIndex(x => x.ProviderOrderId).IsUnique();
        // One provider payment is recorded once, for one business. This is the last guard against counting money twice.
        b.Entity<SubscriptionPayment>().HasIndex(x => x.ProviderPaymentId).IsUnique();
        b.Entity<SubscriptionPayment>().HasIndex(x => new { x.Status, x.CompletedAt });

        Lengths<SubscriptionRefund>(("Reason", 300), ("Status", 16), ("ProviderRefundId", 60), ("Reference", 100), ("IdempotencyKey", 128));
        Money<SubscriptionRefund>("Amount");
        Belongs<SubscriptionRefund, SubscriptionPayment>("PaymentId");
        b.Entity<SubscriptionRefund>().HasIndex(x => new { x.TenantId, x.IdempotencyKey }).IsUnique();

        Lengths<SubscriptionCredit>(("Reason", 300));
        Money<SubscriptionCredit>("Amount");
        b.Entity<SubscriptionCredit>().HasIndex(x => x.TenantId);

        Lengths<PromoCode>(("Code", 30), ("Description", 200), ("Kind", 10), ("PlanKeys", 300));
        Money<PromoCode>("Value", "MaxDiscount");
        b.Entity<PromoCode>().HasIndex(x => x.Code).IsUnique();
        Money<PromoRedemption>("Amount");
        Belongs<PromoRedemption, PromoCode>("PromoId");
        Belongs<PromoRedemption, SubscriptionInvoice>("InvoiceId");
        b.Entity<PromoRedemption>().HasIndex(x => new { x.TenantId, x.PromoId }).IsUnique();

        Lengths<Referral>(("Code", 16), ("Status", 16), ("Reason", 300));
        b.Entity<Referral>().HasIndex(x => x.TenantId).IsUnique();
        b.Entity<Referral>().HasIndex(x => x.ReferrerTenantId);
        Belongs<Referral, Tenant>("ReferrerTenantId");

        Lengths<SupportTicket>(("Subject", 160), ("Category", 40), ("Priority", 16), ("Status", 24), ("Feedback", 1000));
        b.Entity<SupportTicket>().HasIndex(x => new { x.TenantId, x.Id });
        b.Entity<SupportTicket>().HasIndex(x => new { x.Status, x.DueAt });
        Lengths<SupportMessage>(("Author", 100), ("Kind", 16), ("Body", 4000));
        Belongs<SupportMessage, SupportTicket>("TicketId");
        b.Entity<SupportMessage>().HasIndex(x => new { x.TicketId, x.Id });
        Lengths<SupportAccess>(("Reason", 300));
        b.Entity<SupportAccess>().HasIndex(x => new { x.TenantId, x.ExpiresAt });

        Lengths<PlatformAnnouncement>(("Kind", 20), ("Title", 120), ("Body", 600), ("Audience", 10), ("Targets", 2000), ("Status", 16));
        b.Entity<PlatformAnnouncement>().HasIndex(x => new { x.Status, x.PublishAt });

        Lengths<UsageMonth>(("Month", 7));
        b.Entity<UsageMonth>().HasIndex(x => new { x.TenantId, x.Month }).IsUnique();
        b.Entity<UsageMonth>().HasIndex(x => x.Month);

        Lengths<PlatformSetting>(("Key", 60), ("Value", 2000));
        b.Entity<PlatformSetting>().HasIndex(x => x.Key).IsUnique();
        Lengths<PlatformMember>(("Permissions", 300));
        b.Entity<PlatformMember>().HasIndex(x => x.UserId).IsUnique();
        b.Entity<PlatformMember>().HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);

        Lengths<PlatformGatewayEvent>(("EventId", 80), ("Type", 40), ("Status", 16), ("ProviderPaymentId", 60), ("Note", 300));
        Money<PlatformGatewayEvent>("Amount");
        b.Entity<PlatformGatewayEvent>().HasIndex(x => x.EventId).IsUnique();

        Lengths<SalesLead>(("Kind", 10), ("Name", 100), ("Email", 256), ("Phone", 30), ("Business", 150), ("Message", 2000), ("Status", 16), ("Note", 500));
        b.Entity<SalesLead>().HasIndex(x => new { x.Status, x.Id });

        // Counting a month's messages against a plan's allowance reads this on every send.
        b.Entity<NotificationDelivery>().HasIndex(x => new { x.TenantId, x.SentAt });
        Lengths<SignupChallenge>(("Phone", 30), ("PlanKey", 40), ("ReferralCode", 16));
    }
}
