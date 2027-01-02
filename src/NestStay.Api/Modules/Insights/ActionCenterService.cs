using System.Globalization;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Modules.Bookings;
using NestStay.Api.Modules.Operations;
using NestStay.Domain;
using NestStay.Application;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Insights;

// "page" and "status" tell the app which list to open, already filtered to the items counted here.
public sealed record ActionAlert(string Severity, string Title, string Page, string? Status);

// Every figure is calculated from stored records. Tenant and property limits come from the DbContext filters.
public sealed partial class ActionCenterService(NestStayDbContext db, StockService stock, FoodService food, ITenantContext tenant)
{
    const int Preview = 5, ArrivalDays = 14, AgreementDays = 30;

    IQueryable<OperationalRecord> Records(int? propertyId) => db.Records.AsNoTracking().Where(r => propertyId == null || r.PropertyId == propertyId);
    IQueryable<Resident> Residents(int? propertyId) => db.Residents.AsNoTracking().Where(r => propertyId == null || r.Room!.PropertyId == propertyId);

    IQueryable<Due> Dues(int? propertyId) => db.Invoices.AsNoTracking().Where(i => propertyId == null || i.Resident!.Room!.PropertyId == propertyId).Select(i => new Due
    {
        Id = i.Id, Month = i.Month, DueDate = i.DueDate, Resident = i.Resident!.Name, Balance = i.Amount - (i.Payments.Sum(p => (decimal?)p.Amount) ?? 0m)
    }).Where(x => x.Balance > 0);

    IQueryable<OperationalRecord> OpenComplaints(int? propertyId) => Records(propertyId).Where(r => r.Module == "complaints" && !MaintenanceService.Done.Contains(r.Status));

    IQueryable<Agreement> Agreements(int? propertyId, DateOnly today)
    {
        var horizon = today.AddDays(AgreementDays);
        return db.ResidentDocuments.AsNoTracking().Where(d => d.IsCurrent && d.DocumentType == "Agreement" && d.Status != "Rejected" && d.ExpiresOn != null && d.ExpiresOn <= horizon
                && d.Resident!.Status == "Active" && (propertyId == null || d.Resident.Room!.PropertyId == propertyId))
            .Select(d => new Agreement { Id = d.Id, Resident = d.Resident!.Name, ExpiresOn = d.ExpiresOn!.Value });
    }

    // Residents leaving soon, from their planned date or an approved notice. The planned date wins when both exist.
    async Task<List<Movement>> Departures(int? propertyId, DateOnly today)
    {
        var soon = today.AddDays(ArrivalDays);
        var notices = await Records(propertyId).Where(r => r.Module == "vacating" && r.Status == "Approved" && r.ResidentId != null).Select(r => new { ResidentId = r.ResidentId!.Value, r.RecordDate }).ToListAsync();
        var noticed = notices.Select(n => n.ResidentId).ToList();
        var leaving = await Residents(propertyId).Where(r => r.Status == "Active" && (r.ExpectedVacating != null || noticed.Contains(r.Id))).Select(r => new { r.Id, r.Name, r.ExpectedVacating }).ToListAsync();
        return leaving.Select(r => new Movement(r.Id, r.Name, r.ExpectedVacating ?? notices.Where(n => n.ResidentId == r.Id).Max(n => n.RecordDate)))
            .Where(m => m.Date >= today && m.Date <= soon).OrderBy(m => m.Date).ToList();
    }

    // The counts behind the notification badge. The dashboard uses the same method, so the two always agree.
    // Every page asks for them, so what comes from the same rows is counted in one query.
    public async Task<List<ActionAlert>> Alerts(int? propertyId)
    {
        var today = Clock.Today;
        var (dueBy, owner) = (today.AddDays(3), tenant.Role is "Owner" or "SuperAdmin");
        var dues = await Dues(propertyId).Where(d => d.DueDate <= dueBy).GroupBy(_ => 1).Select(g => new { Overdue = g.Count(d => d.DueDate < today), Soon = g.Count(d => d.DueDate >= today) }).SingleOrDefaultAsync();
        var open = OpenComplaints(propertyId);
        var escalated = await open.CountAsync(r => db.MaintenanceTickets.Any(t => t.RecordId == r.Id && t.EscalatedAt != null));
        var pressing = await open.GroupBy(_ => 1).Select(g => new { Emergencies = g.Count(r => r.DataJson.Contains("\"priority\":\"Emergency\"")), Urgent = g.Count(r => r.DataJson.Contains("\"priority\":\"High\"")) }).SingleOrDefaultAsync();
        var agreements = await Agreements(propertyId, today).GroupBy(_ => 1).Select(g => new { Expired = g.Count(a => a.ExpiresOn < today), Expiring = g.Count(a => a.ExpiresOn >= today) }).SingleOrDefaultAsync();
        var waiting = (await Records(propertyId).Where(r => r.Module == "bookings" && r.Status == "New" || r.Module == "expenses" && r.Status == "Awaiting approval" || (r.Module == "transfers" || r.Module == "vacating" || r.Module == "laundry") && r.Status == "Requested")
            .GroupBy(r => r.Module).Select(g => new { Module = g.Key, Count = g.Count() }).ToListAsync()).ToDictionary(w => w.Module, w => w.Count);
        var departures = (await Departures(propertyId, today)).Count;
        var alerts = new List<ActionAlert>();
        void Add(int count, string severity, string one, string many, string page, string? status = null) { if (count > 0) alerts.Add(new(severity, $"{count} {(count == 1 ? one : many)}", page, status)); }
        Add(pressing?.Emergencies ?? 0, "high", "emergency maintenance request", "emergency maintenance requests", "Maintenance", "Unresolved");
        Add(dues?.Overdue ?? 0, "high", "overdue invoice", "overdue invoices", "Payments", "Overdue");
        Add(escalated, "high", "maintenance request past its target time", "maintenance requests past their target time", "Maintenance", "Escalated");
        Add(pressing?.Urgent ?? 0, "high", "high priority maintenance request", "high priority maintenance requests", "Maintenance", "Unresolved");
        Add(agreements?.Expired ?? 0, "high", "expired agreement", "expired agreements", "Residents");
        Add(waiting.GetValueOrDefault("vacating"), "medium", "move-out notice to review", "move-out notices to review", "Move-outs", "Requested");
        Add(waiting.GetValueOrDefault("transfers"), "medium", "transfer request to review", "transfer requests to review", "Transfers", "Requested");
        Add(waiting.GetValueOrDefault("bookings"), "medium", "new booking enquiry", "new booking enquiries", "Bookings", "New");
        Add(agreements?.Expiring ?? 0, "medium", "agreement expiring within 30 days", "agreements expiring within 30 days", "Residents");
        var now = DateTimeOffset.UtcNow;
        var (soon, day) = (today.AddDays(30), now.AddHours(24));
        var leads = Records(propertyId).Where(r => r.Module == "bookings" && BookingStages.Open.Contains(r.Status));
        var registrations = await db.Onboardings.Where(o => propertyId == null || o.PropertyId == propertyId).GroupBy(_ => 1)
            .Select(g => new { Review = g.Count(o => o.Status == "Submitted" || o.Status == "Under review"), Expired = g.Count(o => o.ExpiresAt <= now && (o.Status == "Invited" || o.Status == "Changes requested")) }).SingleOrDefaultAsync();
        var leaving = Residents(propertyId).Where(r => r.Status == "Active" && Records(propertyId).Any(v => v.Module == "vacating" && v.Status == "Approved" && v.ResidentId == r.Id));
        var freeing = await leaving.GroupBy(_ => 1).Select(g => new { Past = g.Count(r => r.ExpectedVacating < today), Soon = g.Count(r => r.ExpectedVacating >= today && r.ExpectedVacating <= soon) }).SingleOrDefaultAsync();
        Add(freeing?.Past ?? 0, "high", "resident past their checkout date", "residents past their checkout date", "Vacancies");
        Add(await db.BedHolds.CountAsync(h => h.RecordId != null && h.ExpiresAt < day && leads.Any(r => r.Id == h.RecordId)), "high", "bed reservation ending within a day", "bed reservations ending within a day", "Bookings", "Reserved");
        Add(await leads.CountAsync(r => db.Bookings.Any(b => b.RecordId == r.Id && b.FollowUpOn <= today)), "medium", "booking follow-up due", "booking follow-ups due", "Bookings", "Follow-up due");
        Add(registrations?.Review ?? 0, "medium", "registration to review", "registrations to review", "Onboarding", "To review");
        Add(registrations?.Expired ?? 0, "medium", "registration link expired", "registration links expired", "Onboarding", "Expired");
        Add(await db.ResidentDocuments.CountAsync(d => d.IsCurrent && d.Status == "Pending" && d.Resident!.Status == "Active" && (propertyId == null || d.Resident.Room!.PropertyId == propertyId)), "medium", "resident document to check", "resident documents to check", "Onboarding", "Documents");
        Add(freeing?.Soon ?? 0, "medium", "bed becoming free within 30 days", "beds becoming free within 30 days", "Vacancies");
        Add(departures, "medium", "check-out in the next 14 days", "check-outs in the next 14 days", "Residents", "Active");
        // Money that is waiting for someone.
        var refunds = (await db.Refunds.Where(r => (r.Status == "Approved" || r.Status == "Requested") && (propertyId == null || r.Resident!.Room!.PropertyId == propertyId)).GroupBy(r => r.Status).Select(g => new { Status = g.Key, Count = g.Count() }).ToListAsync()).ToDictionary(r => r.Status, r => r.Count);
        Add(await db.PaymentOrders.CountAsync(o => o.Status == "Review" && (propertyId == null || o.Resident!.Room!.PropertyId == propertyId)), "high", "online payment to check", "online payments to check", "Reconciliation", "Online");
        Add(refunds.GetValueOrDefault("Approved"), "high", "approved refund to pay", "approved refunds to pay", "Settlements", "Refunds");
        Add(refunds.GetValueOrDefault("Requested"), "medium", "refund to approve", "refunds to approve", "Settlements", "Refunds");
        Add(await db.Settlements.CountAsync(s => s.Status == "Draft" && (propertyId == null || s.Resident!.Room!.PropertyId == propertyId)), "medium", "final settlement to approve", "final settlements to approve", "Settlements");
        Add(waiting.GetValueOrDefault("expenses"), "medium", "expense to approve", "expenses to approve", "Expenses", "Awaiting approval");
        Add(await db.MeterReadings.CountAsync(r => r.Status == "Recorded" && (propertyId == null || r.Meter!.PropertyId == propertyId)), "medium", "meter reading to bill", "meter readings to bill", "Meters");
        Add(await db.StatementLines.CountAsync(l => propertyId == null && l.Status == "Unmatched"), "medium", "bank entry to match", "bank entries to match", "Reconciliation");
        if (owner)
        {
            var jobs = db.AutomationRuns.Where(r => (propertyId == null || r.ScopeId == propertyId) && (r.Status == "Failed" || r.Status == "DeadLetter"));
            var deliveries = db.NotificationDeliveries.Where(d => (propertyId == null || d.PropertyId == propertyId) &&
                (d.Status == "Failed" || d.Status == "Blocked" || d.Status == "DeadLetter" || d.Status == "Bounced"));
            Add(await jobs.CountAsync(r => r.Key == "rent-invoices"), "high", "failed invoice run", "failed invoice runs", "Automations", "Problem");
            Add(await jobs.CountAsync(r => r.Key != "rent-invoices"), "medium", "failed automation", "failed automations", "Automations", "Problem");
            foreach (var group in await deliveries.GroupBy(d => d.Channel).Select(g => new { Channel = g.Key, Count = g.Count() }).ToListAsync())
                Add(group.Count, "medium", $"{group.Channel} message not delivered", $"{group.Channel} messages not delivered", "Communications", $"{group.Channel} problems");
            Add(dues?.Soon ?? 0, "medium", "invoice due within three days", "invoices due within three days", "Payments", "Due soon");
            var agreed = await db.Set<RentalAgreement>().Where(a => (a.Status == "Awaiting owner" || a.Status == "Renewal requested") && (propertyId == null || a.PropertyId == propertyId)).GroupBy(a => a.Status).Select(g => new { Status = g.Key, Count = g.Count() }).ToListAsync();
            Add(agreed.Where(a => a.Status == "Awaiting owner").Sum(a => a.Count), "medium", "agreement to approve", "agreements to approve", "Agreements", "Awaiting owner");
            Add(agreed.Where(a => a.Status == "Renewal requested").Sum(a => a.Count), "medium", "agreement renewal requested", "agreement renewals requested", "Agreements", "Renewal requested");
            Add(await db.Set<IdentityReview>().CountAsync(r => r.Status == "Manual review" && (propertyId == null || r.PropertyId == propertyId)), "medium", "identity document to review", "identity documents to review", "Agreements", "Identity");
            if (propertyId == null)
                Add(await db.GatewayEvents.CountAsync(g => g.Status == "Unmatched"), "high", "unmatched gateway event", "unmatched gateway events", "Reconciliation", "Online");
        }
        Add(waiting.GetValueOrDefault("laundry"), "medium", "laundry request to accept", "laundry requests to accept", "Laundry", "Requested");
        await Daily(propertyId, Add);
        return alerts;
    }

    // The running of the houses: work, stock, assets, visitors and staff.
    async Task Daily(int? propertyId, Action<int, string, string, string, string, string?> add)
    {
        var (today, now) = (Clock.Today, DateTimeOffset.UtcNow);
        var month = today.AddDays(AssetService.WarningDays);
        var work = await (from w in db.WorkItems join r in Records(propertyId) on w.RecordId equals r.Id
                          where r.Status != "Archived" && r.Status != "Cancelled" && (r.Status == WorkService.Waiting || w.CompletedAt == null && w.DueAt < now)
                          group w by new { r.Module, r.Status } into g select new { g.Key.Module, g.Key.Status, Count = g.Count(), Late = g.Count(w => w.CompletedAt == null && w.DueAt < now) }).ToListAsync();
        add(work.Where(w => w.Module == "servicing").Sum(w => w.Late), "high", "overdue service", "overdue services", "Servicing", "Overdue");
        add(work.Where(w => w.Module == "housekeeping").Sum(w => w.Late), "medium", "missed cleaning task", "missed cleaning tasks", "Work", "Overdue");
        add(work.Where(w => w.Module == "tasks" && w.Status != WorkService.Waiting).Sum(w => w.Late), "medium", "overdue task", "overdue tasks", "Work", "Overdue");
        add(work.Where(w => w.Status == WorkService.Waiting).Sum(w => w.Count), "medium", "finished task to approve", "finished tasks to approve", "Work", "Approval");
        var visits = (await (from p in db.VisitorPasses join r in Records(propertyId) on p.RecordId equals r.Id
                             where r.Status == "Checked in" && p.ValidUntil < now || r.Status == "Requested" && (!p.NeedsHost || p.HostApprovedAt != null) && p.ValidUntil > now
                             group p by r.Status into g select new { Status = g.Key, Count = g.Count() }).ToListAsync()).ToDictionary(v => v.Status, v => v.Count);
        add(visits.GetValueOrDefault("Checked in"), "high", "visitor who should have left", "visitors who should have left", "Visitors", "overstay");
        add(visits.GetValueOrDefault("Requested"), "medium", "visitor to approve", "visitors to approve", "Visitors", "waiting");
        var (low, expiring) = await stock.Counts(propertyId);
        add(low, "medium", "item low in stock", "items low in stock", "Inventory", "Low");
        add(expiring, "medium", "item expiring soon", "items expiring soon", "Inventory", "Expiring");
        var assets = db.Assets.Where(a => a.Status != "Retired" && (propertyId == null || a.PropertyId == propertyId));
        add(await assets.CountAsync(a => a.WarrantyUntil >= today && a.WarrantyUntil <= month || a.AmcUntil >= today && a.AmcUntil <= month), "medium", "warranty or service contract ending", "warranties or service contracts ending", "Assets", "Ending");
        add(await db.RoomInspections.CountAsync(i => i.Status == "Recorded" && i.Charge > 0 && (propertyId == null || i.PropertyId == propertyId)), "medium", "damage charge to approve", "damage charges to approve", "Assets", "Inspections");
        add(await db.VendorBills.CountAsync(b => b.Status == "Submitted" && (propertyId == null || b.PropertyId == propertyId)), "medium", "vendor bill to approve", "vendor bills to approve", "Vendors", "Bills");
        add(await db.StaffLeaves.CountAsync(l => l.Status == "Requested" && (propertyId == null || db.Records.Any(r => r.Id == l.StaffId && r.PropertyId == propertyId))), "medium", "leave request to answer", "leave requests to answer", "Staff", "Leave");
    }

    public async Task<object> Get(int? propertyId, DateOnly? from, DateOnly? to)
    {
        var today = Clock.Today;
        var start = from ?? new DateOnly(today.Year, today.Month, 1);
        var end = to ?? today;
        if (start > end || end.DayNumber - start.DayNumber > 366) throw ApiException.Invalid("Choose a date range of up to one year.");
        var properties = await db.Properties.AsNoTracking().Where(p => !p.IsArchived && (propertyId == null || p.Id == propertyId)).OrderBy(p => p.Name).Select(p => new { p.Id, p.Name }).ToListAsync();
        if (propertyId != null && properties.Count == 0) throw ApiException.NotFound("Property not found.");

        var roomRows = await db.Rooms.AsNoTracking().Where(r => !r.IsArchived && !r.Property!.IsArchived && (propertyId == null || r.PropertyId == propertyId)).Select(r => new
        {
            r.PropertyId, r.Capacity, Occupied = r.Residents.Count(x => x.Status == "Active"),
            Reserved = db.BedHolds.Count(h => h.RoomId == r.Id && h.Status == "Reserved"), Blocked = db.BedHolds.Count(h => h.RoomId == r.Id && h.Status != "Reserved")
        }).ToListAsync();
        var occupancy = properties.Select(p =>
        {
            var own = roomRows.Where(r => r.PropertyId == p.Id).ToList();
            int beds = own.Sum(r => r.Capacity), occupied = own.Sum(r => r.Occupied), reserved = own.Sum(r => r.Reserved), blocked = own.Sum(r => r.Blocked);
            return new { p.Id, p.Name, beds, occupied, reserved, blocked, available = Math.Max(0, beds - occupied - reserved - blocked), percent = beds == 0 ? 0 : Math.Round(occupied * 100m / beds, 1) };
        }).ToList();

        // Six calendar months ending with the selected range, plus any earlier part of the range.
        var endMonth = new DateOnly(end.Year, end.Month, 1);
        var trendStart = endMonth.AddMonths(-5);
        var lower = start < trendStart ? start : trendStart;
        var upper = endMonth.AddMonths(1);
        var paid = await Collected.From(db).Where(p => p.On >= lower && p.On < upper && (propertyId == null || p.PropertyId == propertyId))
            .GroupBy(p => new { PaidOn = p.On, p.Method }).Select(g => new { g.Key.PaidOn, g.Key.Method, Amount = g.Sum(p => p.Amount) }).ToListAsync();
        var spending = (await Records(propertyId).Where(r => r.Module == "expenses" && r.Status == "Recorded" && r.RecordDate >= lower && r.RecordDate < upper).Select(r => new { r.RecordDate, r.DataJson }).ToListAsync())
            .Select(r => { var data = RecordService.Read(r.DataJson); return new { Date = r.RecordDate, Category = data.GetValueOrDefault("category", "Other"), Amount = decimal.TryParse(data.GetValueOrDefault("amount"), NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : 0m }; }).ToList();
        var stays = await Residents(propertyId).Where(r => r.CheckoutDate == null || r.CheckoutDate >= trendStart).GroupBy(r => new { r.JoinedOn, r.CheckoutDate }).Select(g => new { g.Key.JoinedOn, g.Key.CheckoutDate, Count = g.Count() }).ToListAsync();
        var trend = Enumerable.Range(0, 6).Select(n =>
        {
            var month = trendStart.AddMonths(n);
            var next = month.AddMonths(1);
            var at = next.AddDays(-1) > today ? today : next.AddDays(-1);
            return new
            {
                month = month.ToString("yyyy-MM"), income = paid.Where(x => x.PaidOn >= month && x.PaidOn < next).Sum(x => x.Amount), expenses = spending.Where(x => x.Date >= month && x.Date < next).Sum(x => x.Amount),
                residents = stays.Where(s => s.JoinedOn <= at && (s.CheckoutDate == null || s.CheckoutDate > at)).Sum(s => s.Count)
            };
        }).ToList();
        var inRange = paid.Where(x => x.PaidOn >= start && x.PaidOn <= end).ToList();
        var spent = spending.Where(x => x.Date >= start && x.Date <= end).ToList();
        decimal income = inRange.Sum(x => x.Amount), expenses = spent.Sum(x => x.Amount);

        // Of the rent that fell due in the period, how much has been paid so far.
        var billed = await db.Invoices.AsNoTracking().Where(i => i.DueDate >= start && i.DueDate <= end && (propertyId == null || i.Resident!.Room!.PropertyId == propertyId))
            .Select(i => new { i.Amount, Paid = i.Payments.Sum(p => (decimal?)p.Amount) ?? 0m }).GroupBy(_ => 1).Select(g => new { Amount = g.Sum(x => x.Amount), Paid = g.Sum(x => x.Paid) }).FirstOrDefaultAsync();
        var due = Dues(propertyId);
        var totals = await due.GroupBy(_ => 1).Select(g => new { Balance = g.Sum(x => x.Balance), Count = g.Count(), Overdue = g.Count(x => x.DueDate < today) }).FirstOrDefaultAsync();

        var soon = today.AddDays(ArrivalDays);
        var arrivals = Records(propertyId).Where(r => r.Module == "bookings" && r.Status == "Confirmed" && r.RecordDate >= today && r.RecordDate <= soon);
        var enquiries = Records(propertyId).Where(r => r.Module == "bookings" && (r.Status == "New" || r.Status == "Contacted" || r.Status == "Visit scheduled" || r.Status == "Visited"));
        var departures = await Departures(propertyId, today);
        var open = OpenComplaints(propertyId);
        var agreements = Agreements(propertyId, today);

        // Tickets resolved in the period and how long they took.
        DateTimeOffset periodStart = Clock.StartOf(start), periodEnd = Clock.StartOf(end.AddDays(1));
        var resolved = await db.MaintenanceTickets.AsNoTracking().Where(t => t.ResolvedAt >= periodStart && t.ResolvedAt < periodEnd && (propertyId == null || db.Records.Any(r => r.Id == t.RecordId && r.PropertyId == propertyId)))
            .Select(t => new { t.CreatedAt, ResolvedAt = t.ResolvedAt!.Value, t.DueAt }).ToListAsync();

        return new
        {
            generatedAt = DateTimeOffset.UtcNow, from = start, to = end, propertyId, properties, occupancy,
            totals = new { beds = occupancy.Sum(x => x.beds), occupied = occupancy.Sum(x => x.occupied), reserved = occupancy.Sum(x => x.reserved), blocked = occupancy.Sum(x => x.blocked), available = occupancy.Sum(x => x.available),
                residents = await Residents(propertyId).CountAsync(r => r.Status == "Active") },
            finance = new
            {
                income, expenses, net = income - expenses, outstanding = totals?.Balance ?? 0m, unpaid = totals?.Count ?? 0, overdue = totals?.Overdue ?? 0, billed = billed?.Amount ?? 0m,
                collectionRate = billed is { Amount: > 0 } ? Math.Round(billed.Paid * 100 / billed.Amount, 1) : (decimal?)null,
                byMethod = inRange.GroupBy(x => x.Method).Select(g => new { name = g.Key, amount = g.Sum(x => x.Amount) }).OrderByDescending(x => x.amount),
                byCategory = spent.GroupBy(x => x.Category).Select(g => new { name = g.Key, amount = g.Sum(x => x.Amount) }).OrderByDescending(x => x.amount).Take(8)
            },
            dues = await due.OrderBy(x => x.DueDate).ThenBy(x => x.Id).Take(Preview).ToListAsync(),
            checkIns = new { count = await arrivals.CountAsync(), items = (await arrivals.OrderBy(r => r.RecordDate).ThenBy(r => r.Id).Take(Preview).Select(r => new { r.Id, r.DataJson, r.RecordDate }).ToListAsync())
                .Select(r => new { r.Id, name = RecordService.Read(r.DataJson).GetValueOrDefault("name", ""), date = r.RecordDate }) },
            checkOuts = new { count = departures.Count, items = departures.Take(Preview) },
            enquiries = new { count = await enquiries.CountAsync(), items = (await enquiries.OrderByDescending(r => r.Id).Take(Preview).Select(r => new { r.Id, r.Status, r.DataJson }).ToListAsync())
                .Select(r => { var data = RecordService.Read(r.DataJson); return new { r.Id, r.Status, name = data.GetValueOrDefault("name", ""), date = data.GetValueOrDefault("date") }; }) },
            maintenance = new
            {
                count = await open.CountAsync(), resolved = resolved.Count, averageHours = resolved.Count == 0 ? (double?)null : Math.Round(resolved.Average(t => (t.ResolvedAt - t.CreatedAt).TotalHours), 1),
                withinTarget = resolved.Count == 0 ? (double?)null : Math.Round(resolved.Count(t => t.ResolvedAt <= t.DueAt) * 100.0 / resolved.Count, 1),
                items = (await open.OrderByDescending(r => r.DataJson.Contains("\"priority\":\"Emergency\"")).ThenByDescending(r => r.DataJson.Contains("\"priority\":\"High\"")).ThenBy(r => r.Id).Take(Preview).Select(r => new { r.Id, r.Status, r.DataJson }).ToListAsync())
                    .Select(r => { var data = RecordService.Read(r.DataJson); return new { r.Id, r.Status, subject = data.GetValueOrDefault("subject", ""), priority = data.GetValueOrDefault("priority", "") }; })
            },
            agreements = new { count = await agreements.CountAsync(), items = await agreements.OrderBy(a => a.ExpiresOn).ThenBy(a => a.Id).Take(Preview).ToListAsync() },
            alerts = await Alerts(propertyId), trend
        };
    }

    // The day in figures, for the summary screen, its downloads and the scheduled summary.
    // The screen shows today so far. The daily message gives the day that has just ended. Beds, dues and open work are as they are now.
    public async Task<List<(string Label, string Value)>> DailySummary(int? propertyId, DateOnly? ended = null)
    {
        var today = Clock.Today;
        var (day, when) = (ended ?? today, ended == null ? " today" : "");
        var beds = await db.Rooms.Where(r => !r.IsArchived && !r.Property!.IsArchived && (propertyId == null || r.PropertyId == propertyId)).SumAsync(r => (int?)r.Capacity) ?? 0;
        var active = Residents(propertyId).Where(r => r.Status == "Active");
        var occupied = await active.CountAsync();
        var held = await db.BedHolds.CountAsync(h => db.Rooms.Any(r => r.Id == h.RoomId && !r.IsArchived && (propertyId == null || r.PropertyId == propertyId)));
        var collected = await Collected.From(db).Where(p => p.On == day && (propertyId == null || p.PropertyId == propertyId)).SumAsync(p => (decimal?)p.Amount) ?? 0m;
        var due = Dues(propertyId);
        return
        [
            ("Occupied beds", $"{occupied} of {beds}"), ("Available beds", Math.Max(0, beds - occupied - held).ToString()), ("Admissions" + when, (await Residents(propertyId).CountAsync(r => r.JoinedOn == day)).ToString()),
            ("Check-outs in 14 days", (await Departures(propertyId, today)).Count.ToString()), ("Collected" + when, "INR " + collected.ToString("#,##0.00", CultureInfo.GetCultureInfo("en-IN"))),
            ("Outstanding rent", "INR " + (await due.SumAsync(x => (decimal?)x.Balance) ?? 0m).ToString("#,##0.00", CultureInfo.GetCultureInfo("en-IN"))), ("Overdue invoices", (await due.CountAsync(x => x.DueDate < today)).ToString()),
            ("Visits today", (await VisitsToday(propertyId)).ToString()), ("Beds held for bookings", (await db.BedHolds.CountAsync(h => h.RecordId != null && Records(propertyId).Any(r => r.Id == h.RecordId && r.Module == "bookings"))).ToString()),
            ("Open maintenance requests", (await OpenComplaints(propertyId).CountAsync()).ToString()), ("New booking enquiries", (await Records(propertyId).CountAsync(r => r.Module == "bookings" && r.Status == "New")).ToString())
        ];
    }

    async Task<int> VisitsToday(int? propertyId)
    {
        DateTimeOffset start = Clock.StartOf(Clock.Today), end = Clock.StartOf(Clock.Today.AddDays(1));
        return await db.Bookings.CountAsync(b => b.VisitAt >= start && b.VisitAt < end && Records(propertyId).Any(r => r.Id == b.RecordId && r.Status == "Visit scheduled"));
    }

    sealed class Due
    {
        public int Id { get; init; }
        public string Month { get; init; } = "";
        public DateOnly DueDate { get; init; }
        public string Resident { get; init; } = "";
        public decimal Balance { get; init; }
    }
    sealed class Agreement
    {
        public int Id { get; init; }
        public string Resident { get; init; } = "";
        public DateOnly ExpiresOn { get; init; }
    }
    sealed record Movement(int Id, string Name, DateOnly Date);
}
