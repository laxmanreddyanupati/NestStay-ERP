using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Modules.Billing;
using NestStay.Api.Modules.Insights;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Automation;

// What an automation may do besides its own work: leave a notice, or queue one email for this run.
public sealed record Outbox(Action<string, string> Post, Action<string, string, string, string> Email, bool CanEmail, DateOnly Today, int TenantId, int? PropertyId, int? LeadDays);

// The money jobs. Each one runs inside the scheduler's transaction, so it is done once or not at all.
public sealed class FinanceAutomations(NestStayDbContext db, InvoiceService invoices, MeterService meters, BookService books, FinanceReports reports, BusinessAnalytics analytics)
{
    public const string RecurringKey = "recurring-expenses";
    public static readonly AutomationDefinition[] Definitions =
    [
        new("late-fees", "Late fees", "Adds the late fee you set for each property to rent that is past its due date.", Cadence.Daily),
        new("payment-due-soon", "Upcoming payment reminder", "Lists rent that is due soon. Can also email each of those residents.", Cadence.Daily, CanEmail: true),
        new("payment-receipts", "Receipt emails", "Emails each resident a confirmation when their payment is recorded.", Cadence.Frequent, CanEmail: true),
        new("electricity-reminders", "Electricity billing reminder", "Lists meters with no reading for 30 days, and readings that are not billed yet.", Cadence.Daily),
        new("refund-alerts", "Refunds waiting", "Tells you about refunds to approve and approved refunds that have not been paid.", Cadence.Daily),
        new("collection-summary", "Daily collections", "Tells you what was collected yesterday, by payment method. Can also be emailed to you.", Cadence.Daily, CanEmail: true),
        new("monthly-finance", "Monthly financial report", "Summarises last month's revenue, collections, expenses and dues. Can also be emailed to you.", Cadence.Monthly, CanEmail: true),
        new("monthly-analytics", "Monthly business analytics", "Compares last month's occupancy, revenue, collections, expenses and profit with the month before. Can also be emailed to you.", Cadence.Monthly, CanEmail: true),
        new("failed-payments", "Failed online payments", "Tells you about online payments that failed or need to be checked.", Cadence.Daily),
        new(RecurringKey, "Recurring expenses", "Records each recurring expense on its day of the month.", Cadence.Frequent, Always: true)
    ];

    static string Count(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";
    static string Names(IEnumerable<string> names) { var list = names.ToList(); return string.Join(", ", list.Take(8)) + (list.Count > 8 ? $" and {list.Count - 8} more" : ""); }

    public async Task<string> Execute(string key, Outbox outbox, CancellationToken cancellationToken)
    {
        var (today, now) = (outbox.Today, DateTimeOffset.UtcNow);
        async Task Owners(string subject, string body)
        {
            if (!outbox.CanEmail) return;
            foreach (var owner in await db.Users.Where(u => u.Role == "Owner" && u.TenantId == outbox.TenantId && u.Email != null).Select(u => new { u.Id, u.Email }).ToListAsync(cancellationToken)) outbox.Email(owner.Email!, subject, body, $"owner-{owner.Id}");
        }
        switch (key)
        {
            case "late-fees":
                var (charged, fees) = await invoices.ChargeLateFees(cancellationToken);
                if (charged > 0) outbox.Post("Late fees added", $"INR {fees:N2} on {Count(charged, "invoice", "invoices")}.");
                return $"{charged} late fee(s) added";

            case "payment-due-soon":
                var limit = today.AddDays(outbox.LeadDays ?? 3);
                var soon = await db.Invoices.Where(i => (outbox.PropertyId == null || i.Resident!.Room!.PropertyId == outbox.PropertyId) && i.DueDate >= today && i.DueDate <= limit && i.Resident!.Status == "Active").Select(i => new { i.ResidentId, i.DueDate, i.Resident!.Name, i.Resident.Email, Balance = i.Amount - (i.Payments.Sum(p => (decimal?)p.Amount) ?? 0m) }).Where(x => x.Balance > 0).ToListAsync(cancellationToken);
                if (soon.Count == 0) return $"Nothing due in {outbox.LeadDays ?? 3} days";
                outbox.Post("Rent due soon", $"{Count(soon.Select(x => x.ResidentId).Distinct().Count(), "resident has", "residents have")} INR {soon.Sum(x => x.Balance):N2} to pay by {limit:dd MMM}.");
                var reminded = 0;
                if (outbox.CanEmail)
                    foreach (var person in soon.Where(x => !string.IsNullOrWhiteSpace(x.Email)).GroupBy(x => x.ResidentId))
                    {
                        var first = person.First();
                        outbox.Email(first.Email!, "Your rent is due soon", $"{MailText.Greeting(first.Name)}\n\nINR {person.Sum(x => x.Balance):N2} is due on {person.Min(x => x.DueDate):dd MMM yyyy}. Sign in to see your invoice. If you have already paid, contact your property manager.", $"resident-{person.Key}");
                        reminded++;
                    }
                return $"{soon.Count} invoice(s) due in {outbox.LeadDays ?? 3} days" + (outbox.CanEmail ? $", {reminded} email(s) queued" : "");

            case "payment-receipts":
                // Only recent payments, so switching this on does not write to people about old ones.
                var since = now.AddDays(-2);
                var recent = await db.Receipts.Where(r => (outbox.PropertyId == null || r.Resident!.Room!.PropertyId == outbox.PropertyId) && r.Status == "Completed" && r.CreatedAt >= since && r.Resident!.Email != null && r.Resident.Email != "" && !db.NotificationDeliveries.Any(d => d.DedupeKey == "receipt:" + r.Id)).OrderBy(r => r.Id).Take(200)
                    .Select(r => new { r.Id, r.Amount, r.Method, r.ReceivedOn, r.Resident!.Name, r.Resident.Email }).ToListAsync(cancellationToken);
                if (!outbox.CanEmail) return "Email is switched off for receipts";
                foreach (var r in recent)
                    db.NotificationDeliveries.Add(new NotificationDelivery
                    {
                        Channel = "Email", Recipient = r.Email!, Subject = $"Payment received, receipt {r.Id}", NextAttemptAt = now, DedupeKey = $"receipt:{r.Id}",
                        Body = $"{MailText.Greeting(r.Name)}\n\nWe received INR {r.Amount:N2} by {r.Method} on {r.ReceivedOn:dd MMM yyyy}. Your receipt number is {r.Id}. Sign in to download the PDF receipt."
                    });
                return $"{recent.Count} receipt email(s) queued";

            case "electricity-reminders":
                var month = today.AddDays(-30);
                var unread = await db.Meters.Where(m => !m.IsArchived && m.StartOn <= month && !db.MeterReadings.Any(r => r.MeterId == m.Id && r.Status != "Cancelled" && r.ReadOn > month)).OrderBy(m => m.Name).Select(m => m.Name).ToListAsync(cancellationToken);
                var unbilled = await meters.Unbilled(null, null, cancellationToken);
                if (unread.Count > 0 || unbilled.Count > 0)
                    outbox.Post("Electricity needs attention", string.Join(" ", new[] { unread.Count > 0 ? $"No reading for 30 days: {Names(unread)}." : "", unbilled.Count > 0 ? $"INR {unbilled.Sum(s => s.Amount):N2} has been read and not billed." : "" }.Where(t => t != "")));
                return $"{unread.Count} meter(s) to read, INR {unbilled.Sum(s => s.Amount):0.00} to bill";

            case "refund-alerts":
                var refunds = await db.Refunds.Where(r => DepositService.Waiting.Contains(r.Status)).Select(r => new { r.Status, r.Amount }).ToListAsync(cancellationToken);
                int asked = refunds.Count(r => r.Status == "Requested"), unpaid = refunds.Count - asked;
                if (refunds.Count > 0) outbox.Post("Refunds waiting", $"{asked} to approve and {unpaid} to pay, INR {refunds.Sum(r => r.Amount):N2} in all.");
                return $"{asked} to approve, {unpaid} to pay";

            case "collection-summary":
                var day = today.AddDays(-1);
                var taken = await db.Receipts.Where(r => r.ReceivedOn == day).GroupBy(r => r.Method).Select(g => new { g.Key, Amount = g.Sum(r => r.Amount) }).ToListAsync(cancellationToken);
                var report = $"INR {taken.Sum(t => t.Amount):N2} collected on {day:dd MMM}" + (taken.Count == 0 ? "." : ": " + string.Join(", ", taken.OrderByDescending(t => t.Amount).Select(t => $"{t.Key} {t.Amount:N2}")) + ".");
                outbox.Post("Yesterday's collections", report);
                await Owners($"Collections for {day:dd MMM yyyy}", report);
                return $"INR {taken.Sum(t => t.Amount):0.00} on {day:yyyy-MM-dd}";

            case "monthly-finance":
                var end = new DateOnly(today.Year, today.Month, 1).AddDays(-1);
                var query = new ListQuery { From = new DateOnly(end.Year, end.Month, 1), To = end };
                var table = await reports.Build("profit-loss", query, null, cancellationToken);
                var received = await db.Receipts.Where(r => r.ReceivedOn >= query.From && r.ReceivedOn <= end).SumAsync(r => (decimal?)r.Amount, cancellationToken) ?? 0m;
                var owed = (await db.Invoices.SumAsync(i => (decimal?)i.Amount, cancellationToken) ?? 0m) - (await db.Payments.SumAsync(p => (decimal?)p.Amount, cancellationToken) ?? 0m);
                decimal Of(string column) => (decimal)table.Totals![Array.FindIndex(table.Columns, c => c.Key == column)]!;
                var summary = $"{end:MMMM yyyy}: revenue INR {Of("revenue"):N2}, collected INR {received:N2}, expenses INR {Of("expenses"):N2}, profit INR {Of("profit"):N2}. Outstanding today: INR {owed:N2}.";
                outbox.Post("Monthly financial report", summary);
                await Owners($"Financial report for {end:MMMM yyyy}", summary + " Open Reports to download the details.");
                return $"{end:MMMM yyyy} reported";

            case "monthly-analytics":
                var brief = await analytics.Brief(new DateOnly(today.Year, today.Month, 1).AddMonths(-1), new DateOnly(today.Year, today.Month, 1).AddDays(-1), cancellationToken);
                outbox.Post("Monthly business analytics", brief);
                await Owners("Monthly business analytics", brief + "\n\nOpen Analytics in NestStay for each property and to download the figures.");
                return "Sent";

            case "failed-payments":
                var yesterday = now.AddDays(-1);
                var failed = await db.PaymentOrders.Where(o => o.Status == "Failed" && o.CreatedAt >= yesterday || o.Status == "Review").Select(o => new { o.Resident!.Name, o.Amount, o.Status }).ToListAsync(cancellationToken);
                if (failed.Count > 0) outbox.Post("Online payments need attention", $"{failed.Count(f => f.Status == "Failed")} failed since yesterday and {failed.Count(f => f.Status == "Review")} to check: {Names(failed.Select(f => $"{f.Name} INR {f.Amount:N2}"))}.");
                return $"{failed.Count} payment(s) to check";

            case RecurringKey:
                var recorded = await books.PostRecurring(cancellationToken);
                if (recorded > 0) outbox.Post("Recurring expenses recorded", $"{Count(recorded, "expense was", "expenses were")} added to your books.");
                return $"{recorded} expense(s) recorded";

            default:
                throw new InvalidOperationException("Unknown automation.");
        }
    }
}
