using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Files;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Saas;

public sealed record Definition(string Key, string Name, string Meaning);

// How NestStay itself is doing. Every amount here is what businesses pay NestStay. What residents pay those businesses is
// never read by this service.
public sealed class PlatformAnalytics(NestStayDbContext db)
{
    public static readonly Definition[] Definitions =
    [
        new("mrr", "Monthly recurring revenue", "The sum of one month's price for every subscription that is active or in its days of grace. An annual price is divided by 12. Trials, plans given for free, founding customers, tax and one-time discounts are left out."),
        new("arr", "Annual recurring revenue", "Monthly recurring revenue times 12."),
        new("collected", "Collected", "Subscription payments confirmed in the period, including tax, less refunds paid in the period."),
        new("paying", "Paying customers", "Businesses whose subscription is active or in its days of grace, with a price above zero."),
        new("trials", "On trial", "Businesses whose free trial is running."),
        new("conversion", "Trial to paid", "Of the trials that started in the period, the share that has paid at least once by today. Recent trials may still convert."),
        new("customerChurn", "Customer churn", "Paying customers that became expired or cancelled in the period, divided by the paying customers at its start."),
        new("revenueChurn", "Revenue churn", "Monthly recurring revenue lost in the period to endings and smaller plans, divided by the monthly recurring revenue at its start."),
        new("growth", "Growth", "Monthly recurring revenue at the end of the period compared with its start."),
        new("registrations", "New registrations", "Businesses that registered in the period, whether or not they were approved."),
        new("support", "Support volume", "Support tickets opened in the period.")
    ];

    static readonly string[] Ended = ["Expired", "Cancelled"];
    static decimal? Share(decimal part, decimal whole) => whole == 0 ? null : Math.Round(part * 100 / whole, 1);
    IQueryable<T> All<T>() where T : TenantEntity => db.Set<T>().IgnoreQueryFilters().AsNoTracking();

    public async Task<object> Dashboard(CancellationToken ct)
    {
        var (today, now) = (Clock.Today, DateTimeOffset.UtcNow);
        var (week, soon) = (now.AddDays(-7), today.AddDays(7));
        var states = await All<TenantProfile>().GroupBy(p => p.Status).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var subscriptions = await (from s in All<Subscription>() join p in All<TenantProfile>() on s.TenantId equals p.TenantId where p.Status == "Active" || p.Status == "Suspended" select s).ToListAsync(ct);
        var month = new DateOnly(today.Year, today.Month, 1);
        var mrr = subscriptions.Sum(SubscriptionService.Mrr);
        return new
        {
            businesses = states.Values.Sum(), active = states.GetValueOrDefault("Active"), pending = states.GetValueOrDefault("Pending"), suspended = states.GetValueOrDefault("Suspended"), archived = states.GetValueOrDefault("Archived"),
            trials = subscriptions.Count(s => s.Status == "Trialing"), paying = subscriptions.Count(s => SubscriptionService.Mrr(s) > 0), pastDue = subscriptions.Count(s => s.Status == "PastDue"), expired = subscriptions.Count(s => Ended.Contains(s.Status)), founding = subscriptions.Count(s => s.Status == "Legacy"),
            mrr, arr = mrr * 12, collectedThisMonth = await Collected(Clock.StartOf(month), now, ct),
            properties = await All<Property>().CountAsync(p => !p.IsArchived, ct), beds = await All<Room>().Where(r => !r.IsArchived && !r.Property!.IsArchived).SumAsync(r => (int?)r.Capacity, ct) ?? 0, residents = await All<Resident>().CountAsync(r => r.Status == "Active", ct),
            activeUsers = await db.RefreshTokens.Where(t => t.ExpiresAt > now.AddDays(7) && !db.Tenants.Any(x => x.Id == t.User!.TenantId && x.Slug == SaasSetup.PlatformSlug)).Select(t => t.UserId).Distinct().CountAsync(ct),
            storageBytes = await Storage(ct), newThisWeek = await All<TenantProfile>().CountAsync(p => p.CreatedAt >= week, ct),
            trialsEnding = subscriptions.Count(s => s.Status == "Trialing" && s.EndsOn <= soon), openInvoices = await All<SubscriptionInvoice>().Where(i => i.Status == "Open").SumAsync(i => (decimal?)i.Total, ct) ?? 0m,
            paymentProblems = await All<SubscriptionPayment>().CountAsync(p => p.Status == "Review" || p.Status == "Failed" && p.CreatedAt >= week, ct),
            tickets = new { open = await All<SupportTicket>().CountAsync(t => t.Status != "Resolved" && t.Status != "Closed", ct), overdue = await All<SupportTicket>().CountAsync(t => t.DueAt < now && (t.Status == "Open" || t.Status == "Assigned" || t.Status == "In progress"), ct), unassigned = await All<SupportTicket>().CountAsync(t => t.Status == "Open" && t.AssigneeUserId == null, ct) },
            failedAutomations = await All<AutomationRun>().CountAsync(r => r.Status == "DeadLetter" || r.Status == "Failed", ct), leads = await db.SalesLeads.CountAsync(l => l.Status == "New", ct)
        };
    }

    async Task<long> Storage(CancellationToken ct) => (await All<ResidentDocument>().SumAsync(x => (long?)x.SizeBytes, ct) ?? 0) + (await All<OnboardingDocument>().SumAsync(x => (long?)x.SizeBytes, ct) ?? 0) + (await All<Attachment>().SumAsync(x => (long?)x.SizeBytes, ct) ?? 0) + (await All<PropertyPhoto>().SumAsync(x => (long?)x.SizeBytes, ct) ?? 0);

    async Task<decimal> Collected(DateTimeOffset from, DateTimeOffset to, CancellationToken ct) =>
        (await All<SubscriptionPayment>().Where(p => p.Status == "Paid" && p.CompletedAt >= from && p.CompletedAt < to).SumAsync(p => (decimal?)p.Amount, ct) ?? 0m) - (await All<SubscriptionRefund>().Where(r => r.Status == "Paid" && r.CompletedAt >= from && r.CompletedAt < to).SumAsync(r => (decimal?)r.Amount, ct) ?? 0m);

    static (DateOnly From, DateOnly To) Range(ListQuery query)
    {
        var to = query.To ?? Clock.Today;
        var from = query.From ?? new DateOnly(to.Year, to.Month, 1).AddMonths(-11);
        if (from > to || to.DayNumber - from.DayNumber > 1100) throw ApiException.Invalid("Choose a date range of up to three years.");
        return (from, to);
    }

    public async Task<object> Get(ListQuery query, CancellationToken ct)
    {
        var (from, to) = Range(query);
        var (start, end) = (Clock.StartOf(from), Clock.StartOf(to.AddDays(1)));
        // The recurring revenue of any past moment is the sum of every change before it, so it does not depend on today's state.
        var events = await All<SubscriptionEvent>().Where(e => e.CreatedAt < end).OrderBy(e => e.Id).Select(e => new { e.TenantId, e.Kind, e.MrrBefore, e.MrrAfter, e.CreatedAt }).ToListAsync(ct);
        decimal MrrAt(DateTimeOffset moment) => events.Where(e => e.CreatedAt < moment).Sum(e => e.MrrAfter - e.MrrBefore);
        int PayingAt(DateTimeOffset moment) => events.Where(e => e.CreatedAt < moment).GroupBy(e => e.TenantId).Count(g => g.Last().MrrAfter > 0);
        (int Customers, decimal Revenue) Lost(DateTimeOffset a, DateTimeOffset b) { var own = events.Where(e => e.CreatedAt >= a && e.CreatedAt < b).ToList(); return (own.Where(e => (Ended.Contains(e.Kind) || e.Kind == "Archived") && e.MrrBefore > 0).Select(e => e.TenantId).Distinct().Count(), own.Where(e => e.MrrAfter < e.MrrBefore).Sum(e => e.MrrBefore - e.MrrAfter)); }

        var payments = await All<SubscriptionPayment>().Where(p => p.Status == "Paid" && p.CompletedAt >= start && p.CompletedAt < end).Select(p => new { At = p.CompletedAt!.Value, p.Amount }).ToListAsync(ct);
        var refunds = await All<SubscriptionRefund>().Where(r => r.Status == "Paid" && r.CompletedAt >= start && r.CompletedAt < end).Select(r => new { At = r.CompletedAt!.Value, r.Amount }).ToListAsync(ct);
        var registered = await All<TenantProfile>().Where(p => p.CreatedAt < end && All<Subscription>().Any(s => s.TenantId == p.TenantId && s.Status != "Legacy")).Select(p => p.CreatedAt).ToListAsync(ct);
        var trials = await (from e in All<SubscriptionEvent>() where e.Kind == "Trial started" && e.CreatedAt >= start && e.CreatedAt < end join s in All<Subscription>() on e.TenantId equals s.TenantId select s.FirstPaidAt != null).ToListAsync(ct);
        var failures = await All<SubscriptionPayment>().Where(p => p.Status == "Failed" && p.CreatedAt >= start && p.CreatedAt < end).Select(p => p.CreatedAt).ToListAsync(ct);
        var tickets = await All<SupportTicket>().Where(t => t.CreatedAt >= start && t.CreatedAt < end).Select(t => new { t.Category, t.CreatedAt, t.ResolvedAt, t.Rating }).ToListAsync(ct);
        var now = await (from s in All<Subscription>() join p in All<TenantProfile>() on s.TenantId equals p.TenantId where p.Status == "Active" || p.Status == "Suspended" select s).ToListAsync(ct);
        var running = now.Where(s => !Ended.Contains(s.Status)).Select(s => (Subscription: s, Terms: PlanCatalog.Read(s.TermsJson))).ToList();

        var months = new List<object>();
        for (var m = new DateOnly(from.Year, from.Month, 1); m <= to; m = m.AddMonths(1))
        {
            var (a, b) = (Clock.StartOf(m), Clock.StartOf(m.AddMonths(1)));
            var lost = Lost(a, b);
            months.Add(new { month = m.ToString("yyyy-MM"), mrr = MrrAt(b), paying = PayingAt(b), registrations = registered.Count(r => r >= a && r < b), collected = payments.Where(p => p.At >= a && p.At < b).Sum(p => p.Amount) - refunds.Where(r => r.At >= a && r.At < b).Sum(r => r.Amount), lostCustomers = lost.Customers, lostMrr = lost.Revenue, failedPayments = failures.Count(f => f >= a && f < b), tickets = tickets.Count(t => t.CreatedAt >= a && t.CreatedAt < b) });
        }
        var usageMonths = Enumerable.Range(0, 12).Select(n => new DateOnly(to.Year, to.Month, 1).AddMonths(-n).ToString("yyyy-MM")).ToList();
        var usage = await All<UsageMonth>().Where(u => usageMonths.Contains(u.Month)).GroupBy(u => u.Month).Select(g => new { month = g.Key, storageBytes = g.Sum(u => u.StorageBytes), notifications = g.Sum(u => u.Notifications), automationRuns = g.Sum(u => u.AutomationRuns), reports = g.Sum(u => u.Reports), apiCalls = g.Sum(u => u.ApiCalls) }).OrderBy(g => g.month).ToListAsync(ct);
        var (opening, closing, churn, before) = (MrrAt(start), MrrAt(end), Lost(start, end), PayingAt(start));
        var solved = tickets.Where(t => t.ResolvedAt != null).Select(t => (t.ResolvedAt!.Value - t.CreatedAt).TotalHours).ToList();
        return new
        {
            from, to, businesses = registered.Count + await All<Subscription>().CountAsync(s => s.Status == "Legacy", ct), paying = PayingAt(end), trials = now.Count(s => s.Status == "Trialing"), mrr = closing, arr = closing * 12, openingMrr = opening, growth = Share(closing - opening, opening),
            collected = payments.Sum(p => p.Amount) - refunds.Sum(r => r.Amount), refunded = refunds.Sum(r => r.Amount), registrations = registered.Count(r => r >= start), trialsStarted = trials.Count, trialsPaid = trials.Count(p => p), conversion = Share(trials.Count(p => p), trials.Count),
            lostCustomers = churn.Customers, customerChurn = Share(churn.Customers, before), lostMrr = churn.Revenue, revenueChurn = Share(churn.Revenue, opening), failedPayments = failures.Count, months, usage,
            plans = running.GroupBy(r => r.Terms.Plan).Select(g => new { name = g.Key, customers = g.Count(), mrr = g.Sum(r => SubscriptionService.Mrr(r.Subscription)) }).OrderByDescending(g => g.customers),
            features = await Features(running.Select(r => r.Subscription.TenantId).ToHashSet(), ct),
            support = new { opened = tickets.Count, resolved = solved.Count, averageHours = solved.Count == 0 ? (double?)null : Math.Round(solved.Average(), 1), rating = tickets.Any(t => t.Rating != null) ? Math.Round(tickets.Where(t => t.Rating != null).Average(t => t.Rating!.Value), 1) : (double?)null, categories = tickets.GroupBy(t => t.Category).Select(g => new { name = g.Key, count = g.Count() }).OrderByDescending(g => g.count) },
            definitions = Definitions
        };
    }

    // How many running customers have used each part at least once. Counts only: nothing about what they recorded.
    async Task<object> Features(HashSet<int> running, CancellationToken ct)
    {
        async Task<int> Count(IQueryable<int> tenants) => (await tenants.Distinct().ToListAsync(ct)).Count(running.Contains);
        var rows = new List<(string Name, int Customers)>
        {
            ("Bookings", await Count(All<BookingDetail>().Select(x => x.TenantId))), ("Online registration", await Count(All<Domain.Onboarding>().Select(x => x.TenantId))), ("Property website", await Count(All<Property>().Where(x => x.IsPublished).Select(x => x.TenantId))),
            ("Accounting", await Count(All<BookEntry>().Select(x => x.TenantId))), ("Electricity", await Count(All<Meter>().Select(x => x.TenantId))), ("Online rent payments", await Count(All<GatewayAccount>().Where(x => x.IsEnabled).Select(x => x.TenantId))), ("Agreements", await Count(All<RentalAgreement>().Select(x => x.TenantId))),
            ("Stock", await Count(All<StockItem>().Select(x => x.TenantId))), ("Assets", await Count(All<Asset>().Select(x => x.TenantId))), ("Team", await Count(All<StaffAttendance>().Select(x => x.TenantId))), ("Automations", await Count(All<AutomationSetting>().Where(x => x.Enabled).Select(x => x.TenantId))), ("Own branding", await Count(All<TenantProfile>().Where(x => x.BrandName != "").Select(x => x.TenantId)))
        };
        return rows.OrderByDescending(r => r.Customers).Select(r => new { name = r.Name, customers = r.Customers, share = Share(r.Customers, running.Count) });
    }

    // Subscription money, line by line, for accounting.
    public async Task<TableData> Revenue(ListQuery query, CancellationToken ct)
    {
        var (from, to) = Range(query);
        var (start, end) = (Clock.StartOf(from), Clock.StartOf(to.AddDays(1)));
        var rows = await (from i in All<SubscriptionInvoice>() where i.Status == "Paid" && i.PaidAt >= start && i.PaidAt < end join t in db.Tenants on i.TenantId equals t.Id orderby i.PaidAt
            select new { i.Number, i.PaidAt, t.Name, i.PlanName, i.Cycle, i.Price, i.Unused, i.Discount, i.Tax, i.Credit, i.Total, Refunded = db.SubscriptionRefunds.IgnoreQueryFilters().Where(r => r.Status == "Paid" && db.SubscriptionPayments.IgnoreQueryFilters().Any(p => p.Id == r.PaymentId && p.InvoiceId == i.Id)).Sum(r => (decimal?)r.Amount) ?? 0m }).Take(Paging.ExportLimit).ToListAsync(ct);
        TableColumn M(string key, string title) => new(key, title, "money");
        var table = rows.Select(r => new object?[] { r.Number, DateOnly.FromDateTime(r.PaidAt!.Value.ToOffset(TimeSpan.FromMinutes(330)).DateTime), r.Name, r.PlanName, r.Cycle, r.Price, r.Unused + r.Discount, r.Tax, r.Credit, r.Total, r.Refunded }).ToList();
        return new("Subscription revenue", $"{from:dd MMM yyyy} to {to:dd MMM yyyy}", [new("number", "Invoice"), new("paid", "Paid on", "date"), new("business", "Business"), new("plan", "Plan"), new("cycle", "Billing"), M("price", "Price"), M("less", "Reductions"), M("tax", "Tax"), M("credit", "Credit used"), M("total", "Received"), M("refunded", "Refunded")], table,
            table.Count == 0 ? null : ["Total", null, null, null, null, .. Enumerable.Range(5, 6).Select(c => (object?)table.Sum(r => (decimal)r[c]!))]);
    }
}
