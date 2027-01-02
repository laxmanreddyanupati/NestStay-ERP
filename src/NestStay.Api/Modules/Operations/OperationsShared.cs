using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Modules.Billing;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Operations;

// ---- How each property runs ----

// HostApproval: somebody who arrives unannounced waits until the resident agrees.
public sealed record VisitRules(bool HostApproval = false, bool ManagerApproval = true, string OpensAt = "08:00", string ClosesAt = "21:00");
// A meal has to be answered by this time, so many days before it is served.
public sealed record MealDeadline(int DaysBefore, string Time);
public sealed record MealRules(Dictionary<string, MealDeadline>? Deadlines = null, decimal GuestPrice = 0, bool AssumeEating = true)
{
    static readonly Dictionary<string, MealDeadline> Usual = new() { ["breakfast"] = new(1, "21:00"), ["lunch"] = new(0, "09:00"), ["snacks"] = new(0, "14:00"), ["dinner"] = new(0, "16:00") };
    public MealDeadline For(string meal) => Deadlines?.GetValueOrDefault(meal) ?? Usual[meal];
    public Dictionary<string, MealDeadline> All => Meals.Names.ToDictionary(m => m, For);
}
public sealed record LaundryRules(bool Charged = false, int FreePieces = 0, decimal PiecePrice = 0, Dictionary<string, decimal>? Prices = null, int DeliveryDays = 2)
{
    public decimal Price(string category) => Prices?.GetValueOrDefault(category) is { } own && own > 0 ? own : PiecePrice;
}
public sealed record HouseRules(VisitRules Visits, MealRules Meals, LaundryRules Laundry)
{
    public static HouseRules Usual => new(new(), new(), new());
}

public static class Meals
{
    public static readonly string[] Names = ["breakfast", "lunch", "snacks", "dinner"];
}

public static class LocalTime
{
    public static bool Valid(string? time) => TimeOnly.TryParseExact(time, "HH:mm", out _);
    public static DateTimeOffset At(DateOnly day, string time) => Clock.StartOf(day) + TimeOnly.ParseExact(time, "HH:mm", CultureInfo.InvariantCulture).ToTimeSpan();
    public static DateOnly DayOf(DateTimeOffset moment) => DateOnly.FromDateTime(moment.ToOffset(TimeSpan.FromMinutes(330)).DateTime);
}

public sealed class RulesService(NestStayDbContext db, AuditScope audit)
{
    static HouseRules Read(string? json)
    {
        try { return (json == null ? null : JsonSerializer.Deserialize<HouseRules>(json, JsonSerializerOptions.Web)) is { } r ? new(r.Visits ?? new(), r.Meals ?? new(), r.Laundry ?? new()) : HouseRules.Usual; }
        catch (JsonException) { return HouseRules.Usual; }
    }

    public async Task<HouseRules> For(int? propertyId) => Read(await db.PropertyRules.AsNoTracking().Where(r => r.PropertyId == propertyId).Select(r => r.RulesJson).FirstOrDefaultAsync());
    public async Task<Dictionary<int, HouseRules>> All(CancellationToken cancellationToken = default) => await db.PropertyRules.AsNoTracking().ToDictionaryAsync(r => r.PropertyId, r => Read(r.RulesJson), cancellationToken);

    public async Task<object> Get(int propertyId)
    {
        if (!await db.Properties.AnyAsync(p => p.Id == propertyId)) throw ApiException.NotFound("Property not found.");
        var rules = await For(propertyId);
        return new { propertyId, rules.Visits, meals = new { deadlines = rules.Meals.All, rules.Meals.GuestPrice, rules.Meals.AssumeEating }, rules.Laundry, laundryCategories = LaundryService.Categories };
    }

    public async Task<object> Save(int propertyId, HouseRules input)
    {
        if (!await db.Properties.AnyAsync(p => p.Id == propertyId && !p.IsArchived)) throw ApiException.NotFound("Property not found.");
        if (input.Visits is not { } v || input.Meals is not { } m || input.Laundry is not { } l) throw ApiException.Invalid("Send the visiting, meal and laundry settings together.");
        if (!LocalTime.Valid(v.OpensAt) || !LocalTime.Valid(v.ClosesAt) || string.CompareOrdinal(v.OpensAt, v.ClosesAt) >= 0) throw ApiException.Invalid("Visiting hours must start before they end.");
        if (m.Deadlines?.Any(d => !Meals.Names.Contains(d.Key) || d.Value == null || d.Value.DaysBefore is < 0 or > 7 || !LocalTime.Valid(d.Value.Time)) == true) throw ApiException.Invalid("Give each meal a time, up to 7 days before.");
        if (!Money.Valid(m.GuestPrice) || !Money.Valid(l.PiecePrice) || l.Prices?.Any(p => !LaundryService.Categories.Contains(p.Key) || !Money.Valid(p.Value)) == true) throw ApiException.Invalid("Enter prices with up to two decimal places.");
        if (l.FreePieces is < 0 or > 1000 || l.DeliveryDays is < 0 or > 30) throw ApiException.Invalid("Check the free pieces and the delivery days.");
        var row = await db.PropertyRules.SingleOrDefaultAsync(r => r.PropertyId == propertyId);
        if (row == null) db.PropertyRules.Add(row = new PropertyRules { PropertyId = propertyId });
        row.RulesJson = JsonSerializer.Serialize(input, JsonSerializerOptions.Web);
        await db.SaveChangesAsync();
        audit.EntityId = propertyId;
        return await Get(propertyId);
    }
}

// ---- Notices inside the app ----

// Nothing here leaves the app. The caller saves, so a notice exists only when the change it is about does.
public sealed class Notifier(NestStayDbContext db, ITenantContext tenant)
{
    static string Cut(string text, int length) => text.Length <= length ? text : text[..(length - 3)] + "...";
    public void To(int userId, string category, string title, string body, string page = "") =>
        db.Notifications.Add(new Notification { UserId = userId, Category = category, Title = Cut(title, 160), Body = Cut(body, 1000), Page = page });
    public void ToOwners(string category, string title, string body, string page = "") => db.Notifications.Add(new Notification { Category = category, Title = Cut(title, 160), Body = Cut(body, 1000), Page = page });

    public async Task ToResident(int? residentId, string category, string title, string body, string page = "")
    {
        if (residentId == null) return;
        if (await db.Users.Where(u => u.TenantId == tenant.TenantId && u.ResidentId == residentId).Select(u => (int?)u.Id).FirstOrDefaultAsync() is { } user) To(user, category, title, body, page);
    }

    // The people with one of these roles at a property.
    public async Task<int> ToStaff(int? propertyId, string[] roles, string category, string title, string body, string page = "")
    {
        var now = DateTimeOffset.UtcNow;
        var people = await db.Users.Where(u => u.TenantId == tenant.TenantId && roles.Contains(u.Role) && (u.LockoutEnd == null || u.LockoutEnd <= now) && db.PropertyMemberships.Any(m => m.UserId == u.Id && m.PropertyId == propertyId)).Select(u => u.Id).ToListAsync();
        foreach (var id in people) To(id, category, title, body, page);
        return people.Count;
    }
}

// The signed-in person's own notices.
public sealed class MyNotices(NestStayDbContext db, ITenantContext tenant)
{
    public async Task<object> List(ListQuery query, CancellationToken cancellationToken)
    {
        query.Page ??= 1;
        query.PageSize ??= 20;
        var mine = db.Notifications.AsNoTracking().Where(n => n.UserId == tenant.UserId);
        var page = await mine.OrderByDescending(n => n.Id).Select(n => new { n.Id, n.Category, n.Title, n.Body, n.Page, n.CreatedAt, n.ReadAt }).ToPage(query, cancellationToken);
        return new { unread = await mine.CountAsync(n => n.ReadAt == null, cancellationToken), page.Page, page.PageSize, page.Total, page.Items };
    }
    public async Task Read()
    {
        var now = DateTimeOffset.UtcNow;
        await db.Notifications.Where(n => n.UserId == tenant.UserId && n.ReadAt == null).ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAt, now));
    }
}

// ---- Money spent on operations ----

public sealed record CostEntry([System.ComponentModel.DataAnnotations.Required, System.ComponentModel.DataAnnotations.MaxLength(200)] string Description, decimal Amount, [System.ComponentModel.DataAnnotations.MaxLength(20)] string? Method = null, [System.ComponentModel.DataAnnotations.MaxLength(150)] string? PaidTo = null, DateOnly? Date = null);

// Every cost becomes one ordinary expense in the finance books, so it is counted once, in one place.
public sealed class CostService(NestStayDbContext db, ITenantContext tenant, BookService books, AuditScope audit)
{
    public sealed record Posted(int Id, string Status, decimal Amount);

    // The key makes a repeated request return the first expense. People without access to finance always wait for the owner.
    public async Task<Posted> Post(string source, int sourceId, string? key, int? propertyId, string category, CostEntry cost, string reference = "")
    {
        if (!Money.Valid(cost.Amount) || cost.Amount <= 0) throw ApiException.Invalid("Enter an amount with up to two decimal places.");
        if (key != null && await db.BookEntries.Where(b => b.RecurrenceKey == key).Join(db.Records, b => b.RecordId, r => r.Id, (b, r) => new { r.Id, r.Status, b.Amount }).SingleOrDefaultAsync() is { } prior)
            return prior.Amount == cost.Amount ? new(prior.Id, prior.Status, prior.Amount) : throw ApiException.Conflict("This Idempotency-Key was used for a different amount.");
        var date = cost.Date ?? Clock.Today;
        var data = new Dictionary<string, string> { ["category"] = category, ["subject"] = cost.Description.Trim(), ["amount"] = cost.Amount.ToString(CultureInfo.InvariantCulture), ["date"] = date.ToString("yyyy-MM-dd") };
        if (!string.IsNullOrWhiteSpace(cost.Method)) data["method"] = cost.Method;
        if (!string.IsNullOrWhiteSpace(cost.PaidTo)) data["paidTo"] = cost.PaidTo.Trim();
        if (reference != "") data["reference"] = reference;
        var record = new OperationalRecord { Module = "expenses", Status = "Recorded", PropertyId = propertyId, RecordDate = date, DataJson = JsonSerializer.Serialize(data) };
        db.Records.Add(record);
        await db.SaveChangesAsync();
        await books.Saved(record, data);
        if (!Access.Finance.Split(',').Contains(tenant.Role)) record.Status = BookService.Waiting;
        var entry = await db.BookEntries.SingleAsync(b => b.RecordId == record.Id);
        (entry.Source, entry.SourceId, entry.RecurrenceKey) = (source, sourceId, key);
        await db.SaveChangesAsync();
        audit.Details = $"{category}, INR {cost.Amount:0.00}{(record.Status == BookService.Waiting ? ", waiting for approval" : "")}";
        return new(record.Id, record.Status, cost.Amount);
    }

    public async Task<object> List(string source, int sourceId) => await (from b in db.BookEntries.AsNoTracking() join r in db.Records on b.RecordId equals r.Id where b.Source == source && b.SourceId == sourceId orderby b.Id
        select new { r.Id, r.RecordDate, r.Status, b.Category, b.Amount, b.PaidTo }).ToListAsync();
    public async Task<decimal> Total(string source, int sourceId) => await (from b in db.BookEntries join r in db.Records on b.RecordId equals r.Id where b.Source == source && b.SourceId == sourceId && r.Status == "Recorded" select (decimal?)b.Amount).SumAsync() ?? 0m;

    public static string? Key(string source, int id, string? header) => header == null ? null : $"{source}:{id}:{Tokens.Hash(header)[..32]}";
}

// ---- Who can do the work ----

public sealed class Crew(NestStayDbContext db, ITenantContext tenant)
{
    public static readonly IReadOnlyDictionary<string, string[]> Roles = new Dictionary<string, string[]>
    {
        ["complaints"] = ["MaintenanceStaff", "Warden", "Manager"], ["servicing"] = ["MaintenanceStaff", "Manager"], ["housekeeping"] = ["HousekeepingStaff", "Warden", "Manager"],
        ["laundry"] = ["HousekeepingStaff", "Receptionist", "Warden", "Manager"], ["tasks"] = StaffPermissions.StaffRoles
    };

    // Someone who works at chosen properties sees only the people of those. Scheduled work and the owner see everyone.
    public IQueryable<AppUser> At(int? propertyId, string[] roles)
    {
        var (now, everywhere) = (DateTimeOffset.UtcNow, propertyId == null && (tenant.Role == "" || StaffPermissions.IsOwner(tenant.Role)));
        return db.Users.Where(u => u.TenantId == tenant.TenantId && roles.Contains(u.Role) && (u.LockoutEnd == null || u.LockoutEnd <= now)
            && (everywhere || db.PropertyMemberships.Any(m => m.UserId == u.Id && (propertyId == null || m.PropertyId == propertyId) && db.Properties.Any(p => p.Id == m.PropertyId))));
    }

    // What each person already has to do.
    public async Task<Dictionary<int, int>> Load(List<int> people)
    {
        var jobs = await db.WorkItems.IgnoreQueryFilters().Where(w => w.TenantId == tenant.TenantId && w.CompletedAt == null && people.Contains(w.AssigneeUserId!.Value) && !db.Records.IgnoreQueryFilters().Any(r => r.Id == w.RecordId && (r.Status == "Cancelled" || r.Status == "Archived"))).GroupBy(w => w.AssigneeUserId!.Value).Select(g => new { g.Key, Count = g.Count() }).ToListAsync();
        var tickets = await db.MaintenanceTickets.IgnoreQueryFilters().Where(t => t.TenantId == tenant.TenantId && t.ResolvedAt == null && people.Contains(t.AssigneeUserId!.Value)).GroupBy(t => t.AssigneeUserId!.Value).Select(g => new { g.Key, Count = g.Count() }).ToListAsync();
        return people.ToDictionary(p => p, p => jobs.Where(j => j.Key == p).Sum(j => j.Count) + tickets.Where(t => t.Key == p).Sum(t => t.Count));
    }

    // Why somebody cannot work that day, for those who cannot. People without a staff profile are always counted as available.
    public async Task<Dictionary<int, string>> Away(List<int> people, DateOnly day)
    {
        var weekday = day.DayOfWeek.ToString();
        var rows = await (from p in db.StaffProfiles.IgnoreQueryFilters() where p.TenantId == tenant.TenantId && p.UserId != null && people.Contains(p.UserId.Value)
                          select new { UserId = p.UserId!.Value, p.DaysOff, p.LeftOn, OnLeave = db.StaffLeaves.IgnoreQueryFilters().Any(l => l.StaffId == p.RecordId && l.Status == "Approved" && l.FromOn <= day && l.ToOn >= day),
                              Marked = db.StaffAttendance.IgnoreQueryFilters().Where(a => a.StaffId == p.RecordId && a.Date == day).Select(a => a.Status).FirstOrDefault() }).ToListAsync();
        var away = new Dictionary<int, string>();
        foreach (var r in rows)
            if (r.LeftOn < day) away[r.UserId] = "No longer works here";
            else if (r.OnLeave || r.Marked == "Leave") away[r.UserId] = "On leave";
            else if (r.Marked == "Absent") away[r.UserId] = "Absent";
            else if (r.Marked == null && r.DaysOff.Split(',').Contains(weekday)) away[r.UserId] = "Day off";
        return away;
    }

    // The person who is working that day and has the least to do. Somebody with the right skill goes first; somebody with only other skills is not chosen.
    public async Task<AppUser?> Pick(int? propertyId, string role, string skill, DateOnly day)
    {
        var people = await At(propertyId, [role]).ToListAsync();
        var ids = people.Select(p => p.Id).ToList();
        var away = await Away(ids, day);
        var skills = await db.StaffProfiles.IgnoreQueryFilters().Where(p => p.TenantId == tenant.TenantId && p.UserId != null && ids.Contains(p.UserId.Value) && p.Skills != "").ToDictionaryAsync(p => p.UserId!.Value, p => p.Skills.Split(',', StringSplitOptions.TrimEntries));
        bool Trained(AppUser p) => skills.TryGetValue(p.Id, out var s) && s.Contains(skill, StringComparer.OrdinalIgnoreCase);
        var load = await Load(ids);
        return people.Where(p => !away.ContainsKey(p.Id) && (skill == "" || Trained(p) || !skills.ContainsKey(p.Id))).OrderByDescending(Trained).ThenBy(p => load[p.Id]).ThenBy(p => p.Id).FirstOrDefault();
    }

    public async Task<object> People(int? propertyId, string module)
    {
        if (!Roles.TryGetValue(module, out var roles)) throw ApiException.Invalid("Choose the kind of work.");
        var people = await At(propertyId, roles).OrderBy(u => u.Name).Select(u => new { u.Id, u.Name, u.Role }).ToListAsync();
        var ids = people.Select(p => p.Id).ToList();
        var (load, away) = (await Load(ids), await Away(ids, Clock.Today));
        return people.Select(p => new { p.Id, p.Name, p.Role, open = load[p.Id], away = away.GetValueOrDefault(p.Id) });
    }
}
