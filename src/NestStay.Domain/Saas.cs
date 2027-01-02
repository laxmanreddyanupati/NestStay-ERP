using System.Text.Json.Serialization;

namespace NestStay.Domain;

// What a plan gives. A null limit means no limit. A subscription keeps its own copy, so editing a plan never changes what
// an existing customer agreed to.
public sealed record PlanTerms
{
    public string Plan { get; init; } = "";
    public decimal? MonthlyPrice { get; init; }
    public decimal? AnnualPrice { get; init; }
    public int? Properties { get; init; }
    public int? Beds { get; init; }
    public int? Staff { get; init; }
    public int? StorageMb { get; init; }
    // Email, WhatsApp, SMS and push messages in one calendar month. Notices inside the app are never counted.
    public int? Notifications { get; init; }
    public int? Automations { get; init; }
    public string[] Modules { get; init; } = [];
    public string[] Features { get; init; } = [];
    public string Support { get; init; } = "Standard";
}

// A plan on sale, or a private one made for a single customer.
public sealed class Plan
{
    public int Id { get; set; }
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Tagline { get; set; } = "";
    public bool IsTrial { get; set; }
    public int TrialDays { get; set; }
    public string TermsJson { get; set; } = "{}";
    // Shown on the website and to customers who are choosing.
    public bool IsPublished { get; set; }
    public bool IsArchived { get; set; }
    public int? ForTenantId { get; set; }
    public int SortOrder { get; set; }
    // Goes up each time the terms change.
    public int Version { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

// The business behind a workspace: who owns it, how to reach it, how far it got in setting up, and how it looks.
public sealed class TenantProfile : TenantEntity
{
    // Shown to people, such as "NS-7F3K9Q2D".
    public string PublicId { get; set; } = "";
    // Pending, Active, Suspended, Rejected or Archived. What the customer has paid for is the subscription's business.
    public string Status { get; set; } = "Active";
    public string StatusReason { get; set; } = "";
    public DateTimeOffset? StatusAt { get; set; }
    public string OwnerName { get; set; } = "";
    public string Email { get; set; } = "";
    public string Phone { get; set; } = "";
    public string BillingName { get; set; } = "";
    public string BillingEmail { get; set; } = "";
    public string BillingPhone { get; set; } = "";
    public string Gstin { get; set; } = "";
    public string Address { get; set; } = "";
    public string City { get; set; } = "";
    public string State { get; set; } = "";
    public string Pincode { get; set; } = "";
    public DateTimeOffset? EmailVerifiedAt { get; set; }
    public DateTimeOffset? PhoneVerifiedAt { get; set; }
    // Unverified, Verified or Rejected: the platform's own check of the business.
    public string Verification { get; set; } = "Unverified";
    // Steps the owner has finished or skipped, such as "details,plan".
    public string OnboardingSteps { get; set; } = "";
    public DateTimeOffset? OnboardedAt { get; set; }
    // The plan the owner was looking at when they registered.
    public string PlanKey { get; set; } = "";

    public string BrandName { get; set; } = "";
    public string BrandColor { get; set; } = "";
    public string AccentColor { get; set; } = "";
    public string BrandFooter { get; set; } = "";
    public string SupportEmail { get; set; } = "";
    public string SupportPhone { get; set; } = "";
    [JsonIgnore] public string? LogoKey { get; set; }
    [JsonIgnore] public byte[] Logo { get; set; } = [];
    public string LogoType { get; set; } = "";
    public string? CustomDomain { get; set; }
    public string DomainToken { get; set; } = "";
    public DateTimeOffset? DomainVerifiedAt { get; set; }

    public string ReferralCode { get; set; } = "";
}

// The one current subscription of a workspace. What happened before is in SubscriptionEvent.
public sealed class Subscription : TenantEntity
{
    public int? PlanId { get; set; }
    public int PlanVersion { get; set; }
    public string TermsJson { get; set; } = "{}";
    // Trialing, Active, PastDue (in the grace period), Expired or Cancelled. Legacy is a workspace from before plans existed.
    public string Status { get; set; } = "Trialing";
    // Trial, Monthly, Annual or None.
    public string Cycle { get; set; } = "Trial";
    // What one period costs, before tax and discounts.
    public decimal Price { get; set; }
    public DateOnly StartsOn { get; set; }
    // The last day paid for, or of the trial. Null has no end.
    public DateOnly? EndsOn { get; set; }
    public DateOnly? GraceUntil { get; set; }
    public bool CancelAtEnd { get; set; }
    public string CancelReason { get; set; } = "";
    public DateTimeOffset? CancelledAt { get; set; }
    // A smaller plan that begins when this period ends.
    public int? NextPlanId { get; set; }
    public string? NextCycle { get; set; }
    public bool TrialUsed { get; set; }
    public DateTimeOffset? FirstPaidAt { get; set; }
}

// Everything that happened to a subscription, with the monthly recurring revenue before and after it.
public sealed class SubscriptionEvent : TenantEntity
{
    public string Kind { get; set; } = "";
    public string FromPlan { get; set; } = "";
    public string ToPlan { get; set; } = "";
    public string Detail { get; set; } = "";
    public decimal MrrBefore { get; set; }
    public decimal MrrAfter { get; set; }
    public int? UserId { get; set; }
}

// NestStay's own bill to a business. It has nothing to do with what the residents of that business owe.
public sealed class SubscriptionInvoice : TenantEntity
{
    public string Number { get; set; } = "";
    // New, Renewal or Upgrade.
    public string Purpose { get; set; } = "";
    public int PlanId { get; set; }
    public int PlanVersion { get; set; }
    public string PlanName { get; set; } = "";
    public string TermsJson { get; set; } = "{}";
    public string Cycle { get; set; } = "";
    public DateOnly PeriodStart { get; set; }
    public DateOnly PeriodEnd { get; set; }
    public decimal Price { get; set; }
    // What was left of the earlier plan, taken off an upgrade.
    public decimal Unused { get; set; }
    public decimal Discount { get; set; }
    public decimal Credit { get; set; }
    public decimal TaxRate { get; set; }
    public decimal Tax { get; set; }
    public decimal Total { get; set; }
    public int? PromoId { get; set; }
    public string PromoCode { get; set; } = "";
    // Open, Paid or Void.
    public string Status { get; set; } = "Open";
    public DateOnly DueOn { get; set; }
    public DateTimeOffset? PaidAt { get; set; }
    public string BillTo { get; set; } = "";
    [JsonIgnore] public string? IdempotencyKey { get; set; }
}

// An attempt to pay a subscription invoice. Only the provider, or a platform administrator with a bank reference, makes it Paid.
public sealed class SubscriptionPayment : TenantEntity
{
    public int InvoiceId { get; set; }
    public decimal Amount { get; set; }
    // Created, Paid, Failed, Cancelled or Review.
    public string Status { get; set; } = "Created";
    // Online, Bank transfer, UPI, Cheque or Credit.
    public string Method { get; set; } = "Online";
    public string Reference { get; set; } = "";
    public string? ProviderOrderId { get; set; }
    public string? ProviderPaymentId { get; set; }
    public string Problem { get; set; } = "";
    public DateTimeOffset? CompletedAt { get; set; }
    public int? UserId { get; set; }
}

public sealed class SubscriptionRefund : TenantEntity
{
    public int PaymentId { get; set; }
    public decimal Amount { get; set; }
    public string Reason { get; set; } = "";
    // Processing, Paid or Failed.
    public string Status { get; set; } = "Processing";
    public string? ProviderRefundId { get; set; }
    public string Reference { get; set; } = "";
    public int? UserId { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    [JsonIgnore] public string? IdempotencyKey { get; set; }
}

// Money NestStay owes a business, used up by its next invoices. The balance is the sum.
public sealed class SubscriptionCredit : TenantEntity
{
    public decimal Amount { get; set; }
    public string Reason { get; set; } = "";
    public int? InvoiceId { get; set; }
    public int? UserId { get; set; }
}

public sealed class PromoCode
{
    public int Id { get; set; }
    public string Code { get; set; } = "";
    public string Description { get; set; } = "";
    // Percent or Amount.
    public string Kind { get; set; } = "Percent";
    public decimal Value { get; set; }
    // The most a percentage may take off. Zero is no cap.
    public decimal MaxDiscount { get; set; }
    public DateOnly? StartsOn { get; set; }
    public DateOnly? ExpiresOn { get; set; }
    public int? MaxRedemptions { get; set; }
    public int Redeemed { get; set; }
    // Only for a first paid subscription.
    public bool NewCustomersOnly { get; set; }
    // Only for a business that registered with a referral code.
    public bool ReferredOnly { get; set; }
    // Comma separated plan keys. Empty is every plan.
    public string PlanKeys { get; set; } = "";
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

// One per business and code, whatever happens to the invoice afterwards.
public sealed class PromoRedemption : TenantEntity
{
    public int PromoId { get; set; }
    public int InvoiceId { get; set; }
    public decimal Amount { get; set; }
}

// TenantId is the business that was referred. A business can be referred once.
public sealed class Referral : TenantEntity
{
    public int ReferrerTenantId { get; set; }
    public string Code { get; set; } = "";
    // Registered, Qualified (became a paying customer) or Refused.
    public string Status { get; set; } = "Registered";
    public string Reason { get; set; } = "";
    public DateTimeOffset? QualifiedAt { get; set; }
}

public sealed class SupportTicket : TenantEntity
{
    public string Subject { get; set; } = "";
    public string Category { get; set; } = "";
    public string Priority { get; set; } = "Normal";
    // Open, Assigned, In progress, Waiting for customer, Resolved or Closed.
    public string Status { get; set; } = "Open";
    public int? OpenedByUserId { get; set; }
    public int? AssigneeUserId { get; set; }
    public DateTimeOffset DueAt { get; set; }
    public DateTimeOffset? FirstReplyAt { get; set; }
    public DateTimeOffset? EscalatedAt { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
    public DateTimeOffset LastActivityAt { get; set; } = DateTimeOffset.UtcNow;
    public int Reopened { get; set; }
    public int? Rating { get; set; }
    public string Feedback { get; set; } = "";
}

public sealed class SupportMessage : TenantEntity
{
    public int TicketId { get; set; }
    public int? UserId { get; set; }
    public string Author { get; set; } = "";
    public bool FromPlatform { get; set; }
    // Seen by the platform team only.
    public bool IsInternal { get; set; }
    // Message, or Event for a change of status.
    public string Kind { get; set; } = "Message";
    public string Body { get; set; } = "";
}

// The owner's permission for the platform's support team to look at their records, for a limited time.
public sealed class SupportAccess : TenantEntity
{
    public int GrantedByUserId { get; set; }
    public string Reason { get; set; } = "";
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}

public sealed class PlatformAnnouncement
{
    public int Id { get; set; }
    // Maintenance, Feature, Security, Subscription or Availability.
    public string Kind { get; set; } = "";
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    // All, Plans or Tenants, with the plan keys or workspace ids in Targets.
    public string Audience { get; set; } = "All";
    public string Targets { get; set; } = "";
    public bool Email { get; set; }
    public DateTimeOffset PublishAt { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    // Scheduled, Published or Withdrawn.
    public string Status { get; set; } = "Scheduled";
    public DateTimeOffset? PublishedAt { get; set; }
    public int Reached { get; set; }
    public int? UserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

// One row for each workspace and month. Counts only go up; sizes are the latest seen.
public sealed class UsageMonth : TenantEntity
{
    public string Month { get; set; } = "";
    public int Properties { get; set; }
    public int Beds { get; set; }
    public int Residents { get; set; }
    public int Staff { get; set; }
    public long StorageBytes { get; set; }
    public int Notifications { get; set; }
    public int AutomationRuns { get; set; }
    public int Reports { get; set; }
    public long ApiCalls { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class PlatformSetting
{
    public int Id { get; set; }
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
    // For a row that counts something.
    public int Number { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

// What a PlatformStaff account may do. A SuperAdmin needs no row.
public sealed class PlatformMember
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public string Permissions { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

// Each message from the payment provider about NestStay's own account, once.
public sealed class PlatformGatewayEvent
{
    public int Id { get; set; }
    public string EventId { get; set; } = "";
    public string Type { get; set; } = "";
    public string Status { get; set; } = "";
    public string? ProviderPaymentId { get; set; }
    public decimal Amount { get; set; }
    public string Note { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

// Someone who wrote to NestStay from the public website.
public sealed class SalesLead
{
    public int Id { get; set; }
    // Demo or Contact.
    public string Kind { get; set; } = "";
    public string Name { get; set; } = "";
    public string Email { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Business { get; set; } = "";
    public int? Beds { get; set; }
    public string Message { get; set; } = "";
    // New, Contacted or Closed.
    public string Status { get; set; } = "New";
    public string Note { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
