using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Modules.Billing;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Operations;

public sealed record LaundryLine([Required, MaxLength(40)] string Category, [Range(1, 200)] int Count);

// The clothes behind a "laundry" record: what was counted, what it costs, and what went wrong.
public sealed class LaundryService(NestStayDbContext db, ITenantContext tenant, RulesService rules, Notifier notify, AuditScope audit)
{
    public static readonly string[] Categories = ["Shirts", "T-shirts", "Trousers", "Innerwear", "Towels", "Bed linen", "Blankets", "Other"];
    static List<LaundryLine> Lines(string json) { try { return JsonSerializer.Deserialize<List<LaundryLine>>(json, JsonSerializerOptions.Web) ?? []; } catch (JsonException) { return []; } }

    async Task<OperationalRecord> Find(int id) => await db.Records.SingleOrDefaultAsync(r => r.Id == id && r.Module == "laundry") ?? throw ApiException.NotFound("Laundry request not found.");
    public async Task<LaundryOrder> For(OperationalRecord record)
    {
        if (await db.LaundryOrders.SingleOrDefaultAsync(l => l.RecordId == record.Id) is { } known) return known;
        var order = new LaundryOrder { RecordId = record.Id, PickupOn = record.RecordDate };
        db.LaundryOrders.Add(order);
        return order;
    }

    static void Check(LaundryLine[] items)
    {
        if (items.Length > 20 || items.Any(i => !Categories.Contains(i.Category) || i.Count is < 1 or > 200) || items.Select(i => i.Category).Distinct().Count() != items.Length) throw ApiException.Invalid("Count each kind of clothing once.");
    }

    public static string Describe(LaundryLine[] items) => $"{items.Sum(i => i.Count)} pieces: {string.Join(", ", items.Select(i => $"{i.Count} {i.Category}"))}";

    // The free pieces of the month are used up first, in the order the clothes were counted.
    async Task Price(OperationalRecord record, LaundryOrder order)
    {
        var own = (await rules.For(record.PropertyId)).Laundry;
        order.Charge = 0;
        if (!own.Charged || record.ResidentId == null) return;
        var month = new DateOnly(record.RecordDate.Year, record.RecordDate.Month, 1);
        var next = month.AddMonths(1);
        var used = await (from l in db.LaundryOrders join r in db.Records on l.RecordId equals r.Id where r.ResidentId == record.ResidentId && r.Id != record.Id && r.RecordDate >= month && r.RecordDate < next && r.Status != "Requested" && r.Status != "Accepted" && r.Status != "Cancelled" && r.Status != "Archived" select (int?)l.Pieces).SumAsync() ?? 0;
        var free = Math.Max(0, own.FreePieces - used);
        foreach (var line in Lines(order.ItemsJson))
        {
            var without = Math.Min(free, line.Count);
            free -= without;
            order.Charge += own.Price(line.Category) * (line.Count - without);
        }
    }

    public async Task<object> Count(int id, LaundryCount input)
    {
        var record = await Find(id);
        if (record.Status is "Delivered" or "Cancelled" or "Archived") throw ApiException.Conflict("This laundry is finished.");
        Check(input.Items);
        if (input.Items.Length == 0) throw ApiException.Invalid("Count the clothes.");
        if (input.DeliverOn < Clock.Today) throw ApiException.Invalid("Choose today or a later day.");
        var order = await For(record);
        (order.ItemsJson, order.Pieces, order.DeliverOn) = (JsonSerializer.Serialize(input.Items, JsonSerializerOptions.Web), input.Items.Sum(i => i.Count), input.DeliverOn ?? order.DeliverOn);
        await Price(record, order);
        await db.SaveChangesAsync();
        audit.Details = $"{order.Pieces} pieces, INR {order.Charge:0.00}";
        return await Get(id);
    }

    public async Task Moving(OperationalRecord record, string to)
    {
        if (to != "Collected" || !(await rules.For(record.PropertyId)).Laundry.Charged) return;
        if ((await For(record)).Pieces == 0) throw ApiException.Conflict("Count the clothes before picking them up, so the charge is right.");
    }

    public async Task Moved(OperationalRecord record)
    {
        var order = await For(record);
        if (record.Status == "Collected")
        {
            order.DeliverOn ??= Clock.Today.AddDays((await rules.For(record.PropertyId)).Laundry.DeliveryDays);
            await Price(record, order);
        }
        // The charge goes on the next rent invoice, once.
        if (record.Status == "Delivered" && order.Charge > 0 && order.BillingItemId == null && record.ResidentId is { } resident)
        {
            var item = new BillingItem { ResidentId = resident, Kind = "Service", Description = $"Laundry, {order.Pieces} pieces, {record.RecordDate:d MMM}", Amount = order.Charge, StartsOn = Clock.Today, UserId = tenant.UserId };
            db.BillingItems.Add(item);
            await db.SaveChangesAsync();
            order.BillingItemId = item.Id;
        }
        var text = record.Status switch { "Accepted" => "Your laundry request was accepted", "Collected" => "Your laundry was picked up", "Washing" => "Your laundry is being washed", "Ready" => "Your laundry is ready", "Delivered" => "Your laundry was delivered", "Cancelled" => "Your laundry request was cancelled", _ => "" };
        if (text != "") await notify.ToResident(record.ResidentId, "laundry", text, record.Status == "Collected" && order.DeliverOn is { } on ? $"We plan to return it on {on:d MMM}.{(order.Charge > 0 ? $" It costs INR {order.Charge:0.00}." : "")}" : record.Status == "Delivered" ? "Tell us if anything is missing or damaged." : "", "Laundry Requests");
        await db.SaveChangesAsync();
    }

    public async Task<object> Get(int id, int? residentId = null)
    {
        var record = await Find(id);
        if (residentId != null && record.ResidentId != residentId) throw ApiException.NotFound("Laundry request not found.");
        var l = await db.LaundryOrders.AsNoTracking().SingleOrDefaultAsync(x => x.RecordId == id) ?? new LaundryOrder();
        return new { record.Id, record.Status, items = Lines(l.ItemsJson), l.Pieces, l.PickupOn, l.DeliverOn, l.Charge, charged = l.BillingItemId != null, l.Problem, l.ProblemPieces, l.ProblemNote, l.ProblemAnswer, categories = Categories };
    }

    // Used by the portal: what each request of one resident is about.
    public async Task<Dictionary<int, object>> Details(List<int> records) => (await db.LaundryOrders.AsNoTracking().Where(l => records.Contains(l.RecordId)).ToListAsync()).ToDictionary(l => l.RecordId, l => (object)new { items = Lines(l.ItemsJson), l.Pieces, l.DeliverOn, l.Charge, l.Problem, l.ProblemNote, l.ProblemAnswer });

    public async Task Requested(OperationalRecord record, LaundryLine[] items)
    {
        Check(items);
        var order = await For(record);
        (order.ItemsJson, order.Pieces) = (JsonSerializer.Serialize(items, JsonSerializerOptions.Web), items.Sum(i => i.Count));
        await Price(record, order);
        await db.SaveChangesAsync();
    }

    public async Task Problem(int id, LaundryProblem input, int? residentId)
    {
        var record = await Find(id);
        if (residentId != null && record.ResidentId != residentId) throw ApiException.NotFound("Laundry request not found.");
        if (record.Status is "Requested" or "Accepted" or "Cancelled" or "Archived") throw ApiException.Conflict("These clothes have not been picked up.");
        if (input.Kind is not ("Damaged" or "Missing")) throw ApiException.Invalid("Choose damaged or missing.");
        var order = await For(record);
        if (order.Pieces > 0 && input.Pieces > order.Pieces) throw ApiException.Invalid($"Only {order.Pieces} pieces were counted.");
        (order.Problem, order.ProblemPieces, order.ProblemNote, order.ProblemAnswer) = (input.Kind, input.Pieces, input.Note.Trim(), "");
        await notify.ToStaff(record.PropertyId, ["Manager"], "laundry", $"Laundry reported as {input.Kind.ToLowerInvariant()}", $"{input.Pieces} piece{(input.Pieces == 1 ? "" : "s")}. {input.Note.Trim()}", "Laundry");
        audit.Details = $"{input.Kind}, {input.Pieces} pieces";
        await db.SaveChangesAsync();
    }

    public async Task Answer(int id, string text)
    {
        var record = await Find(id);
        var order = await For(record);
        if (order.Problem == "") throw ApiException.Conflict("No problem was reported.");
        order.ProblemAnswer = text.Trim();
        await notify.ToResident(record.ResidentId, "laundry", "An answer about your laundry", order.ProblemAnswer, "Laundry Requests");
        audit.Details = RentRun.Short(order.ProblemAnswer, 300);
        await db.SaveChangesAsync();
    }

    public async Task<int> Remind(CancellationToken cancellationToken)
    {
        var today = Clock.Today;
        var due = await (from l in db.LaundryOrders join r in db.Records on l.RecordId equals r.Id where l.DeliverOn <= today && (r.Status == "Collected" || r.Status == "Washing" || r.Status == "Ready") select new { r.PropertyId, r.Id }).ToListAsync(cancellationToken);
        foreach (var g in due.GroupBy(d => d.PropertyId)) await notify.ToStaff(g.Key, ["HousekeepingStaff", "Manager"], "laundry", "Laundry to return today", $"{g.Count()} request{(g.Count() == 1 ? "" : "s")} should go back today.", "Laundry");
        await db.SaveChangesAsync(cancellationToken);
        return due.Count;
    }
}
public sealed record LaundryCount([Required] LaundryLine[] Items, DateOnly? DeliverOn = null);
public sealed record LaundryRequest([Required] LaundryLine[] Items, DateOnly PickupOn, [MaxLength(300)] string? Note = null);
public sealed record LaundryProblem([Required] string Kind, [Range(1, 200)] int Pieces, [Required, MaxLength(500)] string Note);

// Who may come in. Each visit has one pass, which works during its hours and only once.
public sealed class GateService(NestStayDbContext db, ITenantContext tenant, RulesService rules, Notifier notify, AuditScope audit)
{
    // No letters or digits that look alike, because somebody may have to read it out.
    const string Letters = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";
    static string NewCode() => RandomNumberGenerator.GetString(Letters, 10);
    static Dictionary<string, string> Data(OperationalRecord r) => RecordService.Read(r.DataJson);

    async Task<VisitorPass> Find(OperationalRecord record) => await db.VisitorPasses.SingleOrDefaultAsync(p => p.RecordId == record.Id) ?? await Create(record);
    async Task<VisitorPass> Create(OperationalRecord record)
    {
        var own = (await rules.For(record.PropertyId)).Visits;
        var (from, until) = (LocalTime.At(record.RecordDate, own.OpensAt), LocalTime.At(record.RecordDate, own.ClosesAt));
        var pass = new VisitorPass { RecordId = record.Id, Code = NewCode(), Purpose = Data(record).GetValueOrDefault("purpose", ""), ValidFrom = from, ValidUntil = until };
        db.VisitorPasses.Add(pass);
        return pass;
    }

    // A resident announced somebody. Their request is their own agreement.
    public async Task Announced(OperationalRecord record)
    {
        var own = (await rules.For(record.PropertyId)).Visits;
        var pass = await Create(record);
        if (pass.ValidUntil <= DateTimeOffset.UtcNow) throw ApiException.Invalid($"Visiting hours end at {own.ClosesAt}. Choose another day.");
        (pass.HostApprovedAt, pass.NeedsManager) = (DateTimeOffset.UtcNow, own.ManagerApproval);
        if (!own.ManagerApproval) record.Status = "Approved";
        else await notify.ToStaff(record.PropertyId, ["Manager", "Receptionist", "Warden"], "visitors", "A visitor to approve", $"{Data(record).GetValueOrDefault("name")} on {record.RecordDate:d MMM}", "Visitors");
        await db.SaveChangesAsync();
    }

    // Somebody is at the door. They are let in, unless this property asks the resident first.
    public async Task Arrived(OperationalRecord record)
    {
        var (own, now) = ((await rules.For(record.PropertyId)).Visits, DateTimeOffset.UtcNow);
        var pass = await Create(record);
        if (record.RecordDate > Clock.Today || own.HostApproval && record.ResidentId != null)
        {
            record.Status = "Requested";
            pass.NeedsHost = record.ResidentId != null;
            if (pass.NeedsHost) await notify.ToResident(record.ResidentId, "visitors", record.RecordDate > Clock.Today ? "A visitor was announced for you" : "Somebody is here for you", $"{Data(record).GetValueOrDefault("name")}. Say whether they may come in.", "Visitor Requests");
        }
        else
        {
            if (pass.ValidUntil <= now) pass.ValidUntil = now.AddHours(2);
            (pass.ValidFrom, pass.CheckedInAt, pass.CheckedInByUserId, pass.ApprovedAt, pass.ApprovedByUserId) = (now, now, tenant.UserId, now, tenant.UserId);
        }
        await db.SaveChangesAsync();
    }

    public async Task Moving(OperationalRecord record, string to)
    {
        var pass = await Find(record);
        if (to == "Approved")
        {
            if (pass.NeedsHost && pass.HostApprovedAt == null) throw ApiException.Conflict("The resident has not agreed to this visit yet.");
            if (pass.NeedsManager && tenant.Role == "SecurityStaff") throw ApiException.Forbidden("Reception or a manager approves this visit.");
            if (pass.ValidUntil <= DateTimeOffset.UtcNow) throw ApiException.Conflict("The time for this visit has passed.");
        }
        if (to == "Checked in" && Problem(record, pass) is { } problem) throw ApiException.Conflict(problem);
    }

    // Why a pass does not open the door, or null when it does.
    static string? Problem(OperationalRecord record, VisitorPass pass)
    {
        var now = DateTimeOffset.UtcNow;
        string At(DateTimeOffset t) => t.ToOffset(TimeSpan.FromMinutes(330)).ToString("d MMM, HH:mm");
        return record.Status switch
        {
            "Requested" => pass.NeedsHost && pass.HostApprovedAt == null ? "The resident has not agreed to this visit yet." : "This visit has not been approved yet.",
            "Rejected" => "This visit was refused.", "Cancelled" => "This visit was cancelled.", "Expired" => "This pass has expired.", "Checked in" => $"This pass was already used at {At(pass.CheckedInAt ?? now)}.", "Checked out" => "This visit is over. The pass cannot be used again.",
            "Approved" => now > pass.ValidUntil ? $"This pass expired on {At(pass.ValidUntil)}." : now < pass.ValidFrom ? $"This pass is valid from {At(pass.ValidFrom)}." : null, _ => "This pass is not valid."
        };
    }

    public async Task Moved(OperationalRecord record, string from, string note)
    {
        var (pass, now) = (await Find(record), DateTimeOffset.UtcNow);
        var name = Data(record).GetValueOrDefault("name", "Your visitor");
        switch (record.Status)
        {
            case "Approved": (pass.ApprovedAt, pass.ApprovedByUserId) = (now, tenant.UserId); await notify.ToResident(record.ResidentId, "visitors", "Your visitor is approved", $"Send {name} the pass. It works on {record.RecordDate:d MMM}.", "Visitor Requests"); break;
            case "Rejected": await notify.ToResident(record.ResidentId, "visitors", "Your visitor was not approved", note == "" ? name : $"{name}: {note}", "Visitor Requests"); break;
            case "Checked in": (pass.CheckedInAt, pass.CheckedInByUserId) = (now, tenant.UserId); await notify.ToResident(record.ResidentId, "visitors", "Your visitor is here", name, "Visitor Requests"); break;
            case "Checked out": pass.CheckedOutAt = now; break;
        }
        db.RecordEvents.Add(new RecordEvent { RecordId = record.Id, Kind = "Status", FromStatus = from, ToStatus = record.Status, Note = RentRun.Short(note, 500), UserId = tenant.UserId == 0 ? null : tenant.UserId });
        await db.SaveChangesAsync();
    }

    object View(OperationalRecord r, VisitorPass p, string? resident, string? room, string? property)
    {
        var d = Data(r);
        return new { r.Id, r.Status, name = d.GetValueOrDefault("name"), phone = d.GetValueOrDefault("phone"), host = resident ?? d.GetValueOrDefault("resident"), room, r.PropertyId, property, r.RecordDate, p.Code, p.Purpose, p.ValidFrom, p.ValidUntil, p.NeedsHost, hostApproved = p.HostApprovedAt != null, p.CheckedInAt, p.CheckedOutAt, overstay = r.Status == "Checked in" && p.ValidUntil < DateTimeOffset.UtcNow, problem = Problem(r, p) };
    }
    sealed class Visit { public OperationalRecord Record { get; init; } = null!; public VisitorPass Pass { get; init; } = null!; public string? Resident { get; init; } public string? Room { get; init; } public string? Property { get; init; } }
    IQueryable<Visit> Visits() => from r in db.Records.AsNoTracking() join p in db.VisitorPasses.AsNoTracking() on r.Id equals p.RecordId where r.Module == "visitors" && r.Status != "Archived"
        select new Visit { Record = r, Pass = p, Resident = db.Residents.Where(x => x.Id == r.ResidentId).Select(x => x.Name).FirstOrDefault(), Room = db.Residents.Where(x => x.Id == r.ResidentId).Select(x => x.Room!.Number).FirstOrDefault(), Property = db.Properties.Where(x => x.Id == r.PropertyId).Select(x => x.Name).FirstOrDefault() };

    public async Task<object> Register(ListQuery query, string? view, CancellationToken cancellationToken)
    {
        var (today, now) = (Clock.Today, DateTimeOffset.UtcNow);
        var rows = Visits();
        if (query.PropertyId is { } property) rows = rows.Where(v => v.Record.PropertyId == property);
        if (query.Term is { } term) rows = rows.Where(v => v.Record.SearchText.Contains(term) || v.Resident!.ToLower().Contains(term));
        if (query.From is { } from) rows = rows.Where(v => v.Record.RecordDate >= from);
        if (query.To is { } to) rows = rows.Where(v => v.Record.RecordDate <= to);
        rows = view switch
        {
            "expected" => rows.Where(v => v.Record.Status == "Approved" && v.Record.RecordDate >= today).OrderBy(v => v.Record.RecordDate).ThenBy(v => v.Record.Id), "waiting" => rows.Where(v => v.Record.Status == "Requested").OrderBy(v => v.Record.RecordDate).ThenBy(v => v.Record.Id),
            "overstay" => rows.Where(v => v.Record.Status == "Checked in" && v.Pass.ValidUntil < now).OrderBy(v => v.Pass.ValidUntil), "history" => rows.OrderByDescending(v => v.Record.Id), _ => rows.Where(v => v.Record.Status == "Checked in").OrderBy(v => v.Pass.CheckedInAt)
        };
        query.Page ??= 1;
        var page = await rows.ToPage(query, cancellationToken);
        return new Paged<object>(page.Page, page.PageSize, page.Total, page.Items.Select(v => View(v.Record, v.Pass, v.Resident, v.Room, v.Property)).ToList());
    }

    // Who a visitor can ask for. Only the name and the room, because the gate needs nothing else.
    public async Task<object> Hosts(int propertyId) => await db.Residents.AsNoTracking().Where(r => r.Status == "Active" && r.Room!.PropertyId == propertyId).OrderBy(r => r.Name).Select(r => new { r.Id, r.Name, room = r.Room!.Number }).ToListAsync();

    // For the person at the door. Anyone else has no use for the code.
    public async Task<object> Look(string code)
    {
        var wanted = code.Trim().ToUpperInvariant();
        var v = await Visits().SingleOrDefaultAsync(x => x.Pass.Code == wanted) ?? throw ApiException.NotFound("No visit has this pass.");
        return View(v.Record, v.Pass, v.Resident, v.Room, v.Property);
    }

    public async Task<object> ForResident(int id, int residentId)
    {
        var v = await Visits().SingleOrDefaultAsync(x => x.Record.Id == id && x.Record.ResidentId == residentId) ?? throw ApiException.NotFound("Visit not found.");
        return View(v.Record, v.Pass, v.Resident, v.Room, v.Property);
    }
    public async Task<Dictionary<int, object>> Details(List<int> records) => (await db.VisitorPasses.AsNoTracking().Where(p => records.Contains(p.RecordId)).ToListAsync()).ToDictionary(p => p.RecordId, p => (object)new { p.ValidFrom, p.ValidUntil, askHost = p.NeedsHost && p.HostApprovedAt == null, p.Purpose });

    // The resident answers for somebody at the door, or takes back an announcement.
    public async Task Answer(int id, int residentId, bool approve)
    {
        var record = await db.Records.SingleOrDefaultAsync(r => r.Id == id && r.Module == "visitors" && r.ResidentId == residentId) ?? throw ApiException.NotFound("Visit not found.");
        var (pass, from) = (await Find(record), record.Status);
        if (!approve)
        {
            if (record.Status is not ("Requested" or "Approved")) throw ApiException.Conflict($"This visit is {record.Status.ToLowerInvariant()}, so it cannot be cancelled.");
            record.Status = pass.NeedsHost && pass.HostApprovedAt == null ? "Rejected" : "Cancelled";
        }
        else
        {
            if (record.Status != "Requested" || !pass.NeedsHost || pass.HostApprovedAt != null) throw ApiException.Conflict("This visit does not need your answer.");
            if (pass.ValidUntil <= DateTimeOffset.UtcNow) throw ApiException.Conflict("The time for this visit has passed.");
            pass.HostApprovedAt = DateTimeOffset.UtcNow;
            if (!pass.NeedsManager) record.Status = "Approved";
            await notify.ToStaff(record.PropertyId, ["SecurityStaff", "Receptionist"], "visitors", "A resident agreed to a visit", $"{Data(record).GetValueOrDefault("name")} may come in.", "Visitors");
        }
        db.RecordEvents.Add(new RecordEvent { RecordId = id, Kind = "Resident", FromStatus = from, ToStatus = record.Status, Note = approve ? "Agreed to the visit" : "Did not agree, or cancelled", UserId = tenant.UserId });
        audit.Details = record.Status;
        await db.SaveChangesAsync();
    }

    // Marks passes whose time is over, and lists people who have not left. Each is reported once.
    public async Task<(int Expired, List<string> Staying)> Watch(CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var old = await (from r in db.Records join p in db.VisitorPasses on r.Id equals p.RecordId where r.Module == "visitors" && (r.Status == "Requested" || r.Status == "Approved") && p.ValidUntil < now select r).ToListAsync(cancellationToken);
        foreach (var r in old) { db.RecordEvents.Add(new RecordEvent { RecordId = r.Id, Kind = "Status", FromStatus = r.Status, ToStatus = "Expired", Note = "The time of the visit passed" }); r.Status = "Expired"; }
        var staying = await (from r in db.Records join p in db.VisitorPasses on r.Id equals p.RecordId where r.Module == "visitors" && r.Status == "Checked in" && p.ValidUntil < now && p.OverstayToldAt == null select new { r, p }).ToListAsync(cancellationToken);
        foreach (var s in staying) s.p.OverstayToldAt = now;
        foreach (var g in staying.GroupBy(s => s.r.PropertyId)) await notify.ToStaff(g.Key, ["SecurityStaff", "Warden", "Manager"], "visitors", "Visitors have not left", string.Join(", ", g.Take(10).Select(s => Data(s.r).GetValueOrDefault("name"))), "Visitors");
        await db.SaveChangesAsync(cancellationToken);
        return (old.Count, staying.Select(s => Data(s.r).GetValueOrDefault("name", "Visitor")).ToList());
    }
}
