using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Modules.Operations;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Automation;

// The daily running of the properties. Each job runs inside the scheduler's transaction, so it is done once or not at all.
public sealed class OperationsAutomations(NestStayDbContext db, WorkService work, FoodService food, LaundryService laundry, GateService gate, StockService stock, MaintenanceService maintenance)
{
    public static readonly AutomationDefinition[] Definitions =
    [
        new("service-schedules", "Preventive maintenance", "Creates servicing tasks when they come due, gives them to staff, and tells you about late ones.", Cadence.Frequent),
        new("housekeeping-tasks", "Daily cleaning tasks", "Creates each day's cleaning and other repeating tasks from your schedules, and reports missed ones.", Cadence.Frequent),
        new("complaint-closing", "Close solved complaints", $"Closes a complaint when the resident has not answered for {MaintenanceService.CloseAfterDays} days after it was solved.", Cadence.Daily),
        new("meal-reminders", "Meal confirmation reminder", "Asks residents who have not answered whether they will eat, before the deadline.", Cadence.Daily),
        new("kitchen-summary", "Kitchen plan", "Sends the kitchen an estimate of tomorrow's meals.", Cadence.Daily),
        new("laundry-reminders", "Laundry delivery reminder", "Reminds staff about laundry to return today.", Cadence.Daily),
        new("low-stock", "Low stock", "Lists items below the level you want to keep.", Cadence.Daily),
        new("stock-expiry", "Expiring stock", $"Lists stock that expires within {StockService.ExpiryDays} days.", Cadence.Daily),
        new("warranty-expiry", "Warranty ending", $"Lists assets whose warranty ends within {AssetService.WarningDays} days.", Cadence.Daily),
        new("amc-expiry", "Service contract ending", $"Lists assets whose annual maintenance contract ends within {AssetService.WarningDays} days.", Cadence.Daily),
        new("visitor-overstay", "Visitors staying too long", "Ends passes that were not used, and tells security and you about visitors who have not left.", Cadence.Frequent),
        new("task-reminders", "Staff task reminder", "Sends each person the tasks they have today.", Cadence.Daily),
        new("operations-summary", "Daily operations summary", "Summarises open work, cleaning, visitors and stock. Can also be emailed to you.", Cadence.Daily, CanEmail: true)
    ];

    static string Names(IEnumerable<string> names) { var list = names.ToList(); return string.Join(", ", list.Take(8)) + (list.Count > 8 ? $" and {list.Count - 8} more" : ""); }
    static string Plural(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";

    public async Task<string> Execute(string key, Outbox outbox, CancellationToken cancellationToken)
    {
        var today = outbox.Today;
        switch (key)
        {
            case "service-schedules":
                var services = await work.Generate(["servicing"], cancellationToken);
                var overdue = await work.Missed("servicing", cancellationToken);
                if (overdue.Count > 0) outbox.Post("Servicing is overdue", Names(overdue) + ".");
                return $"{services} task(s) created, {overdue.Count} overdue";

            case "housekeeping-tasks":
                var tasks = await work.Generate(["housekeeping", "tasks"], cancellationToken);
                var missed = await work.Missed("housekeeping", cancellationToken);
                var late = await work.Missed("tasks", cancellationToken);
                if (missed.Count > 0) outbox.Post("Cleaning was missed", Names(missed) + ".");
                if (late.Count > 0) outbox.Post("Tasks are overdue", Names(late) + ".");
                return $"{tasks} task(s) created, {missed.Count + late.Count} missed";

            case "complaint-closing": return $"{await maintenance.CloseSilent(cancellationToken)} complaint(s) closed";
            case "meal-reminders": return $"{await food.Remind(cancellationToken)} resident(s) reminded";

            case "kitchen-summary":
                var plans = await food.Summary(cancellationToken);
                if (plans.Count > 0) outbox.Post($"Kitchen plan for {today.AddDays(1):ddd d MMM}", string.Join(". ", plans) + ". These are estimates.");
                return $"{plans.Count} kitchen(s) planned";

            case "laundry-reminders": return $"{await laundry.Remind(cancellationToken)} request(s) to return";

            case "low-stock":
                var low = await stock.Low(outbox.PropertyId, cancellationToken);
                if (low.Count > 0) outbox.Post("Stock is low", Names(low.Select(r => $"{r.Name} at {r.Property}, {r.Quantity:0.###} of {r.Minimum:0.###} {r.Unit}")) + ".");
                return $"{low.Count} item(s) low";

            case "stock-expiry":
                var ending = await stock.Expiring(outbox.PropertyId, cancellationToken);
                if (ending.Count > 0) outbox.Post("Stock is expiring", Names(ending.Select(r => $"{r.Name} at {r.Property}{(r.ExpiresOn is { } on ? $", {(on < today ? "expired" : "by")} {on:d MMM}" : "")}")) + ".");
                return $"{ending.Count} item(s) expiring";

            case "warranty-expiry":
            case "amc-expiry":
                var (warranty, limit) = (key == "warranty-expiry", today.AddDays(outbox.LeadDays ?? AssetService.WarningDays));
                var assets = await db.Assets.Where(a => (outbox.PropertyId == null || a.PropertyId == outbox.PropertyId) && a.Status != "Retired" && (warranty ? a.WarrantyUntil >= today && a.WarrantyUntil <= limit : a.AmcUntil >= today.AddDays(-7) && a.AmcUntil <= limit)).OrderBy(a => a.Code).Select(a => new { a.Code, a.Name, On = warranty ? a.WarrantyUntil : a.AmcUntil }).ToListAsync(cancellationToken);
                if (assets.Count > 0) outbox.Post(warranty ? "Warranties ending" : "Service contracts ending", Names(assets.Select(a => $"{a.Code} {a.Name} on {a.On:d MMM}")) + ".");
                return $"{assets.Count} asset(s)";

            case "visitor-overstay":
                var (expired, staying) = await gate.Watch(cancellationToken);
                if (staying.Count > 0) outbox.Post("Visitors have not left", Names(staying) + ".");
                return $"{expired} pass(es) expired, {staying.Count} overstaying";

            case "task-reminders": return $"{await work.Remind(cancellationToken)} person(s) reminded";

            case "operations-summary":
                var (now, start, end) = (DateTimeOffset.UtcNow, Clock.StartOf(today), Clock.StartOf(today.AddDays(1)));
                var complaints = db.Records.Where(r => r.Module == "complaints" && !MaintenanceService.Done.Contains(r.Status));
                var open = from w in db.WorkItems join r in db.Records on w.RecordId equals r.Id where w.CompletedAt == null && r.Status != "Cancelled" && r.Status != "Archived" select new { r.Module, w.DueAt };
                var text = string.Join(", ", Plural(await complaints.CountAsync(cancellationToken), "open complaint", "open complaints"), Plural(await open.CountAsync(w => w.DueAt >= start && w.DueAt < end, cancellationToken), "task for today", "tasks for today"), Plural(await open.CountAsync(w => w.DueAt < now, cancellationToken), "overdue task", "overdue tasks"),
                    Plural(await open.CountAsync(w => w.Module == "laundry", cancellationToken), "laundry request", "laundry requests"), Plural(await db.Records.CountAsync(r => r.Module == "visitors" && r.Status == "Checked in", cancellationToken), "visitor inside", "visitors inside"), Plural((await stock.Low(null, cancellationToken)).Count, "item low in stock", "items low in stock")) + ".";
                outbox.Post($"Operations on {today:dd MMM}", text);
                if (outbox.CanEmail)
                    foreach (var owner in await db.Users.Where(u => u.Role == "Owner" && u.TenantId == outbox.TenantId && u.Email != null).Select(u => new { u.Id, u.Email }).ToListAsync(cancellationToken)) outbox.Email(owner.Email!, $"NestStay operations for {today:dd MMM yyyy}", text, $"owner-{owner.Id}");
                return "Summary posted";

            default: throw new InvalidOperationException("Unknown automation.");
        }
    }
}
