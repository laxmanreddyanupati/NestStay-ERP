using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Modules.Insights;
using NestStay.Api.Modules.Operations;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Automation;

// Scans committed business records inside the existing automation transaction. The source marker and
// outbox commit together; provider availability cannot change the original business transaction.
public sealed class EventNotices(NestStayDbContext db, CommunicationService messages, ActionCenterService summaries)
{
    public static readonly AutomationDefinition[] Definitions = [
        new("registration-notices", "Resident registrations", "Welcomes each newly admitted resident and tells you who joined.", Cadence.Frequent),
        new("booking-confirmations", "Booking confirmations", "Confirms a booking to the guest when you confirm it.", Cadence.Frequent),
        new("invoice-notices", "New invoices", "Tells each resident when an invoice is created.", Cadence.Frequent),
        new("failed-payment-notices", "Failed payments", "Tells the resident, or you, when an online payment does not go through.", Cadence.Frequent),
        new("maintenance-notices", "Maintenance updates", "Sends an update when a complaint is opened, assigned, resolved or closed.", Cadence.Frequent),
        new("transfer-notices", "Room transfer updates", "Sends an update when a room transfer is requested, decided or completed.", Cadence.Frequent),
        new("notice-notifications", "Move-out notices", "Sends an update when a move-out notice is given or decided.", Cadence.Frequent),
        new("settlement-notices", "Settlement statements", "Tells the resident when their final settlement is approved.", Cadence.Frequent)
    ];
    public static bool IsEvent(string key) => Definitions.Any(d => d.Key == key);

    // One window handles this many events. The rest keep their place and go out in the next one.
    const int Batch = 200, Listed = 8;
    // Line is for the staff digest, Detail for the resident. Mark says which reminder this is, so each is sent once.
    sealed record Source(int Id, int? ResidentId, int? PropertyId, string Line, string Detail, string Mark = "", string? Email = null, string? Name = null);

    static readonly string[] Shown = ["Opened", "Assigned", "In progress", "Resolved", "Closed", "Reopened", "Cancelled"];

    // A reminder repeats when it becomes more pressing, not every day.
    public static string Stage(int daysLeft) => daysLeft switch { < 0 => $"past-{-daysLeft / 7}", <= 1 => "1", <= 7 => "7", _ => "ahead" };
    public static string LateStage(int daysLate) => daysLate switch { < 3 => "late-1", < 7 => "late-3", _ => $"late-{daysLate / 7 * 7}" };

    public async Task<string> Execute(AutomationSetting setting, string period, AutomationOptions options, int? property, CancellationToken ct)
    {
        var channels = options.Channels ?? ["InApp"];
        var audience = options.Recipients ?? "Owners";
        var since = setting.EnabledAt ?? setting.CreatedAt;
        var today = Clock.Today;
        var until = today.AddDays(options.LeadDays ?? Schedule.Lead(setting.Key) ?? 0);
        var staff = await messages.Contacts().Where(c => c.Role == "Owner" || c.Role == "SuperAdmin" || c.Role == "Manager").ToListAsync(ct);

        if (setting.Key is "daily-summary" or "weekly-summary" or "monthly-summary")
        {
            var report = await summaries.BusinessSummary(property, setting.Key == "daily-summary" ? "Daily" : setting.Key == "weekly-summary" ? "Weekly" : "Monthly", AutomationService.Began(period));
            var text = (report.From == report.To ? $"{report.To:dd MMM yyyy}" : $"{report.From:dd MMM} to {report.To:dd MMM yyyy}") + "\n" + string.Join("\n", report.Rows.Select(r => $"{r.Label}: {r.Value}"));
            var sent = 0;
            foreach (var owner in staff.Where(c => c.Role != "Manager"))
                sent += await messages.Queue("summary", $"{setting.Key}:{setting.ScopeId}:{period}", property, owner.UserId!.Value, text, channels, "Daily Summary", ct: ct);
            return $"{sent} notification(s) queued";
        }

        var (sources, template, page) = await Sources(setting.Key, property, since, today, until, ct);
        var queued = 0;
        if (sources.Count > 0 && audience is "Owners" or "OwnersAndResidents" or "Managers")
        {
            // One message that lists them. Two hundred overdue invoices must not become two hundred alerts.
            // Managers get one for each of their properties, because that is how their access is checked.
            foreach (var group in sources.GroupBy(s => audience == "Managers" ? s.PropertyId : property))
            {
                var lines = group.ToList();
                var text = string.Join("\n", lines.Take(Listed).Select(s => s.Line)) + (lines.Count > Listed ? $"\nand {lines.Count - Listed} more" : "");
                foreach (var person in staff.Where(c => audience == "Managers" == (c.Role == "Manager")))
                    queued += await messages.Queue(template, $"{setting.Key}:{setting.ScopeId}:{period}:staff", group.Key, person.UserId!.Value, text, channels, page, ct: ct);
            }
        }
        if (audience is "Residents" or "OwnersAndResidents")
        {
            var ids = sources.Select(s => s.ResidentId).Distinct().ToList();
            var accounts = (await db.Users.Where(u => u.ResidentId != null && ids.Contains(u.ResidentId)).Select(u => new { u.Id, u.ResidentId }).ToListAsync(ct)).ToDictionary(u => u.ResidentId!.Value, u => u.Id);
            foreach (var source in sources)
            {
                var dedupe = $"{setting.Key}:{source.Id}" + (source.Mark == "" ? "" : ":" + source.Mark);
                if (source.ResidentId is { } resident && accounts.TryGetValue(resident, out var user)) queued += await messages.Queue(template, dedupe, source.PropertyId, user, source.Detail, channels, Home(setting.Key), ct: ct);
                else if (source.Email != null && template is "booking" or "check-in") queued += await messages.QueueGuest(template, dedupe, source.PropertyId, source.Name ?? "Guest", source.Email, null, source.Detail, channels, ct: ct);
            }
        }
        if (IsEvent(setting.Key) || setting.Key == "payment-receipts")
            db.AddRange(sources.Select(s => new ProcessedEvent { Key = setting.Key, SourceId = s.Id }));
        return $"{queued} notification(s) queued";
    }

    // The page of the resident's own portal. Staff open the page named with the sources.
    static string Home(string key) => key switch
    {
        "invoice-notices" or "payment-reminders" or "payment-due-soon" or "payment-receipts" or "failed-payment-notices" or "settlement-notices" => "Rent & Payments",
        "agreement-expiry" => "My Documents", "maintenance-notices" => "Complaints", "transfer-notices" => "Room Transfer Requests",
        "notice-notifications" or "checkout-reminders" => "Vacating Requests", _ => "Home"
    };

    async Task<(List<Source> Sources, string Template, string Page)> Sources(string key, int? property, DateTimeOffset since, DateOnly today, DateOnly until, CancellationToken ct)
    {
        var done = db.Set<ProcessedEvent>().Where(e => e.Key == key).Select(e => e.SourceId);
        switch (key)
        {
            case "invoice-notices":
                var made = await db.Invoices.Where(i => i.CancelledAt == null && i.CreatedAt >= since && !done.Contains(i.Id) && (property == null || i.Resident!.Room!.PropertyId == property))
                    .OrderBy(i => i.Id).Take(Batch).Select(i => new { i.Id, i.ResidentId, i.Resident!.Name, i.Resident.Room!.PropertyId, i.Amount, i.DueDate }).ToListAsync(ct);
                return ([.. made.Select(i => new Source(i.Id, i.ResidentId, i.PropertyId, $"{i.Name}: INR {i.Amount:N2}, due {i.DueDate:dd MMM}", $"Invoice {i.Id} for INR {i.Amount:N2} is due on {i.DueDate:dd MMM yyyy}. Sign in to view and pay it."))], "invoice", "Billing");

            case "payment-reminders" or "payment-due-soon":
                var late = key == "payment-reminders";
                var unpaid = (await db.Invoices.Where(i => i.CancelledAt == null && (late ? i.DueDate < today : i.DueDate >= today && i.DueDate <= until) && (property == null || i.Resident!.Room!.PropertyId == property))
                    .Select(i => new { i.Id, i.ResidentId, i.Resident!.Name, i.Resident.Room!.PropertyId, i.DueDate, Balance = i.Amount - (i.Payments.Sum(p => (decimal?)p.Amount) ?? 0m) }).Where(i => i.Balance > 0).ToListAsync(ct)).GroupBy(i => i.ResidentId);
                return ([.. unpaid.Select(g =>
                {
                    var first = g.OrderBy(i => i.DueDate).ThenBy(i => i.Id).First();
                    var total = g.Sum(i => i.Balance);
                    return new Source(first.Id, g.Key, first.PropertyId, $"{first.Name}: INR {total:N2} {(late ? "since" : "due")} {first.DueDate:dd MMM}",
                        late ? $"INR {total:N2} has been due since {first.DueDate:dd MMM yyyy}. Sign in to pay. If you have already paid, contact your property." : $"INR {total:N2} is due on {first.DueDate:dd MMM yyyy}. Sign in to view and pay it.",
                        late ? LateStage(today.DayNumber - first.DueDate.DayNumber) : Stage(first.DueDate.DayNumber - today.DayNumber));
                }).OrderByDescending(s => s.Mark).ThenBy(s => s.Id)], late ? "overdue" : "rent-due", "Payments");

            case "payment-receipts":
                var paid = await db.Receipts.Where(r => r.Status == "Completed" && r.CreatedAt >= since && !done.Contains(r.Id) && (property == null || r.Resident!.Room!.PropertyId == property))
                    .OrderBy(r => r.Id).Take(Batch).Select(r => new { r.Id, r.ResidentId, r.Resident!.Name, r.Resident.Room!.PropertyId, r.Amount }).ToListAsync(ct);
                return ([.. paid.Select(r => new Source(r.Id, r.ResidentId, r.PropertyId, $"{r.Name}: INR {r.Amount:N2}", $"We received your payment of INR {r.Amount:N2}. Sign in to download receipt {r.Id}."))], "receipt", "Receipts");

            case "failed-payment-notices":
                var failed = await db.PaymentOrders.Where(p => p.Status == "Failed" && p.CreatedAt >= since && !done.Contains(p.Id) && (property == null || p.Resident!.Room!.PropertyId == property))
                    .OrderBy(p => p.Id).Take(Batch).Select(p => new { p.Id, p.ResidentId, p.Resident!.Name, p.Resident.Room!.PropertyId, p.Amount }).ToListAsync(ct);
                return ([.. failed.Select(p => new Source(p.Id, p.ResidentId, p.PropertyId, $"{p.Name}: payment of INR {p.Amount:N2} failed", $"Your online payment of INR {p.Amount:N2} did not go through. Check your balance before you try again."))], "alert", "Online payments");

            case "settlement-notices":
                var settled = await db.Settlements.Where(s => s.ApprovedAt >= since && (s.Status == "Approved" || s.Status == "Completed") && !done.Contains(s.Id) && (property == null || s.Resident!.Room!.PropertyId == property))
                    .OrderBy(s => s.Id).Take(Batch).Select(s => new { s.Id, s.ResidentId, s.Resident!.Name, s.Resident.Room!.PropertyId }).ToListAsync(ct);
                return ([.. settled.Select(s => new Source(s.Id, s.ResidentId, s.PropertyId, $"{s.Name}: settlement approved", "Your final settlement has been approved. Sign in to read and download the statement."))], "settlement", "Settlements");

            case "agreement-expiry":
                var ending = await (from a in db.Set<RentalAgreement>() join r in db.Residents on a.ResidentId equals r.Id
                                    where (a.Status == "Approved" || a.Status == "Renewal requested") && a.EndsOn <= until && r.Status == "Active" && (property == null || a.PropertyId == property)
                                    orderby a.EndsOn select new { a.Id, a.ResidentId, a.PropertyId, r.Name, a.EndsOn, a.Status }).ToListAsync(ct);
                return ([.. ending.Select(a => new Source(a.Id, a.ResidentId, a.PropertyId, $"{a.Name}: {(a.EndsOn < today ? "ended" : "ends")} {a.EndsOn:dd MMM}{(a.Status == "Approved" ? "" : ", renewal requested")}",
                    $"Your rental agreement {(a.EndsOn < today ? "ended" : "ends")} on {a.EndsOn:dd MMM yyyy}. Sign in to ask for a renewal.", Stage(a.EndsOn.DayNumber - today.DayNumber)))], "agreement", "Agreements");

            case "registration-notices":
                var joined = await db.Residents.Where(r => r.Status == "Active" && r.CreatedAt >= since && !done.Contains(r.Id) && (property == null || r.Room!.PropertyId == property))
                    .OrderBy(r => r.Id).Take(Batch).Select(r => new { r.Id, r.Name, r.Room!.PropertyId, r.Room.Number, r.Bed, r.JoinedOn }).ToListAsync(ct);
                return ([.. joined.Select(r => new Source(r.Id, r.Id, r.PropertyId, $"{r.Name}: room {r.Number}, bed {r.Bed}, from {r.JoinedOn:dd MMM}", $"You are registered in room {r.Number}, bed {r.Bed}, from {r.JoinedOn:dd MMM yyyy}. Sign in to see your stay."))], "registered", "Residents");

            case "checkout-reminders":
                var leaving = await db.Residents.Where(r => r.Status == "Active" && r.ExpectedVacating != null && r.ExpectedVacating <= until && (property == null || r.Room!.PropertyId == property))
                    .OrderBy(r => r.ExpectedVacating).Select(r => new { r.Id, r.Name, r.Room!.PropertyId, r.Room.Number, On = r.ExpectedVacating!.Value }).ToListAsync(ct);
                return ([.. leaving.Select(r => new Source(r.Id, r.Id, r.PropertyId, $"{r.Name}: room {r.Number}, {(r.On < today ? "was due" : "leaves")} {r.On:dd MMM}",
                    $"Your check-out {(r.On < today ? "was" : "is")} planned for {r.On:dd MMM yyyy}. Sign in to check your notice and balance.", $"{r.On:yyyyMMdd}-{Stage(r.On.DayNumber - today.DayNumber)}"))], "checkout", "Vacancies");

            case "booking-confirmations" or "check-in-reminders":
                var soon = key == "check-in-reminders";
                // A booking is often confirmed days after the enquiry was recorded, so the confirmation is the event.
                var bookings = await db.Records.Where(r => r.Module == "bookings" && r.Status == "Confirmed" && (property == null || r.PropertyId == property)
                        && (soon ? r.RecordDate >= today && r.RecordDate <= until : !done.Contains(r.Id) && db.RecordEvents.Any(e => e.RecordId == r.Id && e.ToStatus == "Confirmed" && e.CreatedAt >= since)))
                    .OrderBy(r => r.Id).Take(Batch).Select(r => new { r.Id, r.ResidentId, r.PropertyId, r.RecordDate, r.DataJson }).ToListAsync(ct);
                return ([.. bookings.Select(b =>
                {
                    var data = RecordService.Read(b.DataJson);
                    var name = data.GetValueOrDefault("name", "Guest");
                    return new Source(b.Id, b.ResidentId, b.PropertyId, $"{name}: {b.RecordDate:dd MMM}", soon ? $"We expect you on {b.RecordDate:dd MMM yyyy}. Contact the property if your plans change." : $"Your booking is confirmed for {b.RecordDate:dd MMM yyyy}. Contact the property if your plans change.",
                        soon ? $"{b.RecordDate:yyyyMMdd}-{Stage(b.RecordDate.DayNumber - today.DayNumber)}" : "", data.GetValueOrDefault("email"), name);
                })], soon ? "check-in" : "booking", "Bookings");

            case "maintenance-notices":
                var work = await (from e in db.MaintenanceEvents join r in db.Records on e.RecordId equals r.Id
                                  where r.Module == "complaints" && !e.IsInternal && e.CreatedAt >= since && Shown.Contains(e.Kind) && !done.Contains(e.Id) && (property == null || r.PropertyId == property)
                                  orderby e.Id select new { e.Id, e.Kind, r.ResidentId, r.PropertyId, r.DataJson }).Take(Batch).ToListAsync(ct);
                return ([.. work.Select(e => { var subject = RecordService.Read(e.DataJson).GetValueOrDefault("subject", "Your request"); return new Source(e.Id, e.ResidentId, e.PropertyId, $"{subject}: {e.Kind.ToLowerInvariant()}", $"{subject}: {e.Kind.ToLowerInvariant()}. Sign in for the details."); })], "maintenance", "Maintenance");

            default:
                var module = key == "transfer-notices" ? "transfers" : "vacating";
                var what = module == "transfers" ? "room transfer" : "move-out notice";
                var page = module == "transfers" ? "Transfers" : "Move-outs";
                var decided = await (from e in db.RecordEvents join r in db.Records on e.RecordId equals r.Id
                                     where r.Module == module && e.CreatedAt >= since && e.ToStatus != "" && e.ToStatus != "Requested" && e.ToStatus != e.FromStatus && !done.Contains(e.Id) && (property == null || r.PropertyId == property)
                                     orderby e.Id select new { e.Id, Status = e.ToStatus, r.ResidentId, r.PropertyId, r.RecordDate }).Take(Batch).ToListAsync(ct);
                // A new request has no event of its own when it comes from the portal. Its record number, negated, keeps the two apart.
                var asked = await db.Records.Where(r => r.Module == module && r.CreatedAt >= since && !done.Contains(-r.Id) && (property == null || r.PropertyId == property))
                    .OrderBy(r => r.Id).Take(Batch).Select(r => new { Id = -r.Id, Status = "Requested", r.ResidentId, r.PropertyId, r.RecordDate }).ToListAsync(ct);
                var all = asked.Concat(decided).ToList();
                var people = all.Select(e => e.ResidentId).Distinct().ToList();
                var names = await db.Residents.Where(r => people.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => r.Name, ct);
                return ([.. all.Select(e => new Source(e.Id, e.ResidentId, e.PropertyId, $"{names.GetValueOrDefault(e.ResidentId ?? 0, "Resident")}: {what} {e.Status.ToLowerInvariant()}", $"Your {what} for {e.RecordDate:dd MMM yyyy}: {e.Status.ToLowerInvariant()}. Sign in for the details."))], "alert", page);
        }
    }
}
