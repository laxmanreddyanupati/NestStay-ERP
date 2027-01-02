using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Modules.Billing;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Operations;

// The people who work at the properties: who they are, when they work, and what they were paid. It is a register, not a payroll system.
public sealed class TeamService(NestStayDbContext db, ITenantContext tenant, Crew crew, CostService costs, Notifier notify, AuditScope audit)
{
    static readonly string[] Days = ["Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday"];
    static readonly string[] Marks = ["Present", "Half day", "Absent", "Leave"];

    static decimal Salary(Dictionary<string, string> data) => decimal.TryParse(data.GetValueOrDefault("salary"), NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : 0;
    async Task<OperationalRecord> Find(int id) => await db.Records.SingleOrDefaultAsync(r => r.Id == id && r.Module == "staff") ?? throw ApiException.NotFound("Staff member not found.");

    // ---- People ----

    public async Task<object> List(ListQuery query, CancellationToken cancellationToken)
    {
        var source = db.Records.AsNoTracking().Where(r => r.Module == "staff" && (query.Status == null || query.Status == "" ? r.Status != "Archived" : r.Status == query.Status));
        if (query.PropertyId is { } property) source = source.Where(r => r.PropertyId == property);
        if (query.Term is { } term) source = source.Where(r => r.SearchText.Contains(term));
        query.Page ??= 1;
        var page = await (from r in source join p in db.StaffProfiles on r.Id equals p.RecordId into profiles from p in profiles.DefaultIfEmpty() orderby r.Status, r.Id descending
                          select new { r.Id, r.Status, r.PropertyId, Property = db.Properties.Where(x => x.Id == r.PropertyId).Select(x => x.Name).FirstOrDefault(), r.DataJson, Profile = p, Shift = db.Shifts.Where(s => s.Id == p.ShiftId).Select(s => s.Name).FirstOrDefault() }).ToPage(query, cancellationToken);
        var ids = page.Items.Where(i => i.Profile?.UserId != null).Select(i => i.Profile!.UserId!.Value).ToList();
        var (load, away) = (await crew.Load(ids), await crew.Away(ids, Clock.Today));
        return new Paged<object>(page.Page, page.PageSize, page.Total, page.Items.Select(i =>
        {
            var d = RecordService.Read(i.DataJson);
            var user = i.Profile?.UserId;
            return (object)new { i.Id, i.Status, i.PropertyId, i.Property, name = d.GetValueOrDefault("name"), designation = d.GetValueOrDefault("role"), phone = d.GetValueOrDefault("phone"), salary = Salary(d), userId = user, shiftId = i.Profile?.ShiftId, i.Shift, daysOff = i.Profile?.DaysOff ?? "", skills = i.Profile?.Skills ?? "", email = i.Profile?.Email ?? "", emergencyContact = i.Profile?.EmergencyContact ?? "", joinedOn = i.Profile?.JoinedOn, leftOn = i.Profile?.LeftOn, open = user is { } u ? load[u] : (int?)null, away = user is { } a ? away.GetValueOrDefault(a) : null };
        }).ToList());
    }

    // Sign-in accounts that can be connected to a person.
    public async Task<object> Accounts(int? propertyId) => await crew.At(propertyId, StaffPermissions.StaffRoles).OrderBy(u => u.Name).Select(u => new { u.Id, u.Name, u.Role, Linked = db.StaffProfiles.Any(p => p.UserId == u.Id) }).ToListAsync();

    public async Task<object> Save(StaffRequest input, int? id)
    {
        if (!Money.Valid(input.Salary)) throw ApiException.Invalid("Enter an amount with up to two decimal places.");
        if (!await db.Properties.AnyAsync(p => p.Id == input.PropertyId && !p.IsArchived)) throw ApiException.Invalid("Choose an assigned active property.");
        if ((input.DaysOff ?? []).Except(Days).Any()) throw ApiException.Invalid("Choose days of the week.");
        if ((input.Skills ?? []).Any(s => s.Contains(',') || s.Length > 60) || string.Join(',', input.Skills ?? []).Length > 300) throw ApiException.Invalid("Choose kinds of work.");
        if (input.LeftOn < input.JoinedOn) throw ApiException.Invalid("The last day must be after the first.");
        if (input.ShiftId is { } shift && !await db.Shifts.AnyAsync(s => s.Id == shift && !s.IsArchived)) throw ApiException.Invalid("Choose a shift.");
        OperationalRecord record;
        if (id is { } existing) { record = await Find(existing); if (record.Status == "Archived") throw ApiException.Conflict("This staff member is archived."); }
        else db.Records.Add(record = new OperationalRecord { Module = "staff", RecordDate = Clock.Today });
        if (input.UserId is { } user)
        {
            // An account that the owner connected earlier stays, even when this manager does not work with it.
            if (!await crew.At(null, StaffPermissions.StaffRoles).AnyAsync(u => u.Id == user) && !await db.StaffProfiles.AnyAsync(p => p.UserId == user && p.RecordId == record.Id)) throw ApiException.Invalid("Choose a staff account.");
            if (await db.StaffProfiles.IgnoreQueryFilters().AnyAsync(p => p.TenantId == tenant.TenantId && p.UserId == user && p.RecordId != record.Id)) throw ApiException.Conflict("This account already belongs to another staff member.");
        }
        (record.PropertyId, record.Status) = (input.PropertyId, input.LeftOn <= Clock.Today || !input.IsActive ? "Inactive" : "Active");
        record.DataJson = JsonSerializer.Serialize(new Dictionary<string, string> { ["name"] = input.Name.Trim(), ["role"] = input.Designation.Trim(), ["phone"] = input.Phone.Trim(), ["salary"] = input.Salary.ToString(CultureInfo.InvariantCulture) });
        await db.SaveChangesAsync();
        var profile = await db.StaffProfiles.SingleOrDefaultAsync(p => p.RecordId == record.Id);
        if (profile == null) db.StaffProfiles.Add(profile = new StaffProfile { RecordId = record.Id });
        (profile.UserId, profile.Email, profile.EmergencyContact, profile.JoinedOn, profile.LeftOn, profile.ShiftId) = (input.UserId, input.Email?.Trim() ?? "", input.EmergencyContact?.Trim() ?? "", input.JoinedOn, input.LeftOn, input.ShiftId);
        (profile.DaysOff, profile.Skills) = (string.Join(',', Days.Where(d => input.DaysOff?.Contains(d) == true)), string.Join(',', (input.Skills ?? []).Select(s => s.Trim()).Distinct()));
        await db.SaveChangesAsync();
        (audit.EntityId, audit.Details) = (record.Id, input.Name.Trim());
        return new { record.Id };
    }

    // ---- Shifts ----

    public async Task<object> Shifts() => await db.Shifts.AsNoTracking().Where(s => !s.IsArchived).OrderBy(s => s.StartsAt).Select(s => new { s.Id, s.Name, s.StartsAt, s.EndsAt, people = db.StaffProfiles.Count(p => p.ShiftId == s.Id) }).ToListAsync();
    public async Task<object> SaveShift(ShiftRequest input, int? id)
    {
        if (!LocalTime.Valid(input.StartsAt) || !LocalTime.Valid(input.EndsAt) || input.StartsAt == input.EndsAt) throw ApiException.Invalid("Enter when the shift starts and ends, as HH:mm.");
        var name = input.Name.Trim();
        if (await db.Shifts.AnyAsync(s => s.Id != id && s.Name == name)) throw ApiException.Conflict("Another shift has this name.");
        var shift = id is { } existing ? await db.Shifts.SingleOrDefaultAsync(s => s.Id == existing) ?? throw ApiException.NotFound("Shift not found.") : db.Shifts.Add(new Shift()).Entity;
        (shift.Name, shift.StartsAt, shift.EndsAt) = (name, input.StartsAt, input.EndsAt);
        await db.SaveChangesAsync();
        (audit.EntityId, audit.Details) = (shift.Id, $"{name}, {input.StartsAt} to {input.EndsAt}");
        return new { shift.Id };
    }

    // ---- Attendance ----

    public async Task<object> Sheet(int? propertyId, DateOnly date)
    {
        var people = await (from r in db.Records.AsNoTracking() join p in db.StaffProfiles on r.Id equals p.RecordId into profiles from p in profiles.DefaultIfEmpty() where r.Module == "staff" && r.Status == "Active" && (propertyId == null || r.PropertyId == propertyId) && (p == null || p.JoinedOn == null || p.JoinedOn <= date) orderby r.Id
                            select new { r.Id, r.DataJson, DaysOff = p == null ? "" : p.DaysOff, Shift = db.Shifts.Where(s => s.Id == p.ShiftId).Select(s => s.Name + " " + s.StartsAt + "-" + s.EndsAt).FirstOrDefault(), Mark = db.StaffAttendance.FirstOrDefault(a => a.StaffId == r.Id && a.Date == date), OnLeave = db.StaffLeaves.Any(l => l.StaffId == r.Id && l.Status == "Approved" && l.FromOn <= date && l.ToOn >= date) }).ToListAsync();
        return people.Select(x => { var d = RecordService.Read(x.DataJson); return new { x.Id, name = d.GetValueOrDefault("name"), designation = d.GetValueOrDefault("role"), x.Shift, expected = x.OnLeave ? "On leave" : x.DaysOff.Split(',').Contains(date.DayOfWeek.ToString()) ? "Day off" : "Working", status = x.Mark?.Status ?? "", x.Mark?.InAt, x.Mark?.OutAt, note = x.Mark?.Note ?? "" }; });
    }

    public async Task Mark(AttendanceRequest input)
    {
        if (input.Date > Clock.Today || input.Date < Clock.Today.AddDays(-45)) throw ApiException.Invalid("Choose a date within the last 45 days.");
        if (input.People.Length is 0 or > 300 || input.People.Any(p => !Marks.Contains(p.Status)) || input.People.Select(p => p.StaffId).Distinct().Count() != input.People.Length) throw ApiException.Invalid("Choose present, half day, absent or leave for each person.");
        var ids = input.People.Select(p => p.StaffId).ToList();
        if (await db.Records.CountAsync(r => ids.Contains(r.Id) && r.Module == "staff" && r.Status == "Active") != ids.Count) throw ApiException.NotFound("Staff member not found.");
        var known = await db.StaffAttendance.Where(a => ids.Contains(a.StaffId) && a.Date == input.Date).ToDictionaryAsync(a => a.StaffId);
        foreach (var p in input.People)
        {
            if (!known.TryGetValue(p.StaffId, out var row)) db.StaffAttendance.Add(row = new StaffAttendance { StaffId = p.StaffId, Date = input.Date });
            (row.Status, row.Note, row.UserId) = (p.Status, RentRun.Short(p.Note?.Trim() ?? "", 200), tenant.UserId);
        }
        audit.Details = $"{input.People.Length} for {input.Date:yyyy-MM-dd}";
        await db.SaveChangesAsync();
    }

    // ---- Leave ----

    public async Task<object> Leaves(ListQuery query, CancellationToken cancellationToken)
    {
        var rows = from l in db.StaffLeaves.AsNoTracking() join r in db.Records on l.StaffId equals r.Id select new { l, r };
        if (query.PropertyId is { } property) rows = rows.Where(x => x.r.PropertyId == property);
        if (query.Status is { Length: > 0 } status) rows = rows.Where(x => x.l.Status == status);
        query.Page ??= 1;
        var page = await rows.OrderByDescending(x => x.l.Id).Select(x => new { x.l.Id, x.l.StaffId, x.r.DataJson, x.l.FromOn, x.l.ToOn, x.l.Reason, x.l.Status, x.l.Answer, Waiting = db.WorkItems.Count(w => w.CompletedAt == null && w.AssigneeUserId != null && w.AssigneeUserId == db.StaffProfiles.Where(p => p.RecordId == x.l.StaffId).Select(p => p.UserId).FirstOrDefault()) }).ToPage(query, cancellationToken);
        return new Paged<object>(page.Page, page.PageSize, page.Total, page.Items.Select(x => (object)new { x.Id, x.StaffId, name = RecordService.Read(x.DataJson).GetValueOrDefault("name"), x.FromOn, x.ToOn, days = x.ToOn.DayNumber - x.FromOn.DayNumber + 1, x.Reason, x.Status, x.Answer, openTasks = x.Waiting }).ToList());
    }

    public async Task DecideLeave(int id, Decision input)
    {
        var leave = await db.StaffLeaves.SingleOrDefaultAsync(l => l.Id == id) ?? throw ApiException.NotFound("Leave request not found.");
        if (leave.Status != "Requested") throw ApiException.Conflict($"This request is already {leave.Status.ToLowerInvariant()}.");
        if (await db.StaffProfiles.AnyAsync(p => p.RecordId == leave.StaffId && p.UserId == tenant.UserId)) throw ApiException.Forbidden("Somebody else has to decide about your own leave.");
        (leave.Status, leave.Answer, leave.DecidedByUserId, leave.DecidedAt) = (input.Approve ? "Approved" : "Rejected", input.Note?.Trim() ?? "", tenant.UserId, DateTimeOffset.UtcNow);
        if (await db.StaffProfiles.Where(p => p.RecordId == leave.StaffId).Select(p => p.UserId).SingleOrDefaultAsync() is { } user) notify.To(user, "staff", $"Your leave was {leave.Status.ToLowerInvariant()}", $"{leave.FromOn:d MMM} to {leave.ToOn:d MMM}. {leave.Answer}", "My tasks");
        audit.Details = leave.Status;
        await db.SaveChangesAsync();
    }

    // ---- Salary ----

    public async Task<object> Salaries(string month, int? propertyId)
    {
        var first = Month(month);
        var last = first.AddMonths(1).AddDays(-1);
        var people = await db.Records.AsNoTracking().Where(r => r.Module == "staff" && r.Status != "Archived" && (propertyId == null || r.PropertyId == propertyId)).OrderBy(r => r.Id).Select(r => new { r.Id, r.Status, r.DataJson }).ToListAsync();
        var ids = people.Select(p => p.Id).ToList();
        var marks = await db.StaffAttendance.Where(a => ids.Contains(a.StaffId) && a.Date >= first && a.Date <= last).GroupBy(a => new { a.StaffId, a.Status }).Select(g => new { g.Key.StaffId, g.Key.Status, Count = g.Count() }).ToListAsync();
        var paid = (await (from s in db.SalaryPayments join r in db.Records on s.ExpenseId equals r.Id where ids.Contains(s.StaffId) && s.Month == month && r.Status != "Cancelled" select new { s.StaffId, s.Id, s.Net, s.PaidOn, s.Additions, s.Deductions, s.Note, r.Status }).ToListAsync()).ToDictionary(s => s.StaffId);
        int Of(int staff, string status) => marks.Where(m => m.StaffId == staff && m.Status == status).Sum(m => m.Count);
        return people.Where(p => p.Status == "Active" || paid.ContainsKey(p.Id)).Select(p =>
        {
            var d = RecordService.Read(p.DataJson);
            var s = paid.GetValueOrDefault(p.Id);
            return new { p.Id, name = d.GetValueOrDefault("name"), designation = d.GetValueOrDefault("role"), salary = Salary(d), present = Of(p.Id, "Present"), halfDays = Of(p.Id, "Half day"), absent = Of(p.Id, "Absent"), leave = Of(p.Id, "Leave"), paid = s?.Net, s?.PaidOn, additions = s?.Additions ?? 0, deductions = s?.Deductions ?? 0, note = s?.Note, status = s == null ? "Not paid" : s.Status == "Recorded" ? "Paid" : s.Status };
        });
    }
    static DateOnly Month(string? text) => DateOnly.TryParseExact(text + "-01", "yyyy-MM-dd", out var m) ? m : throw ApiException.Invalid("Choose a month.");

    public async Task<object> Pay(int id, SalaryRequest input)
    {
        var record = await Find(id);
        var month = Month(input.Month);
        if (month > Clock.Today || month < Clock.Today.AddMonths(-12)) throw ApiException.Invalid("Choose one of the last 12 months.");
        if (!Money.Valid(input.Additions) || !Money.Valid(input.Deductions)) throw ApiException.Invalid("Enter amounts with up to two decimal places.");
        if (!ReceiptService.Methods.Contains(input.Method)) throw ApiException.Invalid("Choose UPI, Cash, Bank transfer or Card.");
        if (await (from s in db.SalaryPayments join r in db.Records on s.ExpenseId equals r.Id where s.StaffId == id && s.Month == input.Month && r.Status != "Cancelled" select s).AnyAsync()) throw ApiException.Conflict("This month is already paid. Cancel its expense first if it was wrong.");
        var data = RecordService.Read(record.DataJson);
        var salary = Salary(data);
        var net = salary + input.Additions - input.Deductions;
        if (net <= 0) throw ApiException.Invalid("There is nothing to pay.");
        var on = input.PaidOn ?? Clock.Today;
        var tries = await db.SalaryPayments.CountAsync(s => s.StaffId == id && s.Month == input.Month);
        var expense = await costs.Post("salary", id, $"salary:{id}:{input.Month}:{tries}", record.PropertyId, "Salaries", new($"Salary for {month:MMMM yyyy}, {data.GetValueOrDefault("name")}", net, input.Method, data.GetValueOrDefault("name"), on), input.Reference?.Trim() ?? "");
        db.SalaryPayments.Add(new SalaryPayment { StaffId = id, Month = input.Month, Salary = salary, Additions = input.Additions, Deductions = input.Deductions, Net = net, Note = input.Note?.Trim() ?? "", PaidOn = on, ExpenseId = expense.Id, UserId = tenant.UserId });
        await db.SaveChangesAsync();
        audit.EntityId = id;
        return new { net, expense };
    }
    public async Task<object> History(int id) { await Find(id); return await (from s in db.SalaryPayments.AsNoTracking() join r in db.Records on s.ExpenseId equals r.Id where s.StaffId == id orderby s.Id descending select new { s.Id, s.Month, s.Salary, s.Additions, s.Deductions, s.Net, s.Note, s.PaidOn, r.Status }).ToListAsync(); }

    // ---- The signed-in person ----

    // Their own rows only, whatever modules they may use, so these queries name the person instead of relying on the property filter.
    async Task<(OperationalRecord Record, StaffProfile Profile)?> Me()
    {
        var profile = await db.StaffProfiles.IgnoreQueryFilters().SingleOrDefaultAsync(p => p.TenantId == tenant.TenantId && p.UserId == tenant.UserId);
        return profile == null ? null : (await db.Records.IgnoreQueryFilters().SingleAsync(r => r.Id == profile.RecordId && r.TenantId == tenant.TenantId), profile);
    }
    async Task<(OperationalRecord Record, StaffProfile Profile)> MustBe() => await Me() is { Record.Status: "Active" } me ? me : throw ApiException.Conflict("Your account is not connected to a staff profile. Ask your manager to connect it.");

    public async Task<object> Mine()
    {
        var me = await Me();
        if (me is not { } who) return new { linked = false };
        var (today, staff) = (Clock.Today, who.Record.Id);
        var mark = await db.StaffAttendance.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(a => a.TenantId == tenant.TenantId && a.StaffId == staff && a.Date == today);
        return new
        {
            linked = true, name = RecordService.Read(who.Record.DataJson).GetValueOrDefault("name"), designation = RecordService.Read(who.Record.DataJson).GetValueOrDefault("role"), shift = await db.Shifts.Where(s => s.Id == who.Profile.ShiftId).Select(s => new { s.Name, s.StartsAt, s.EndsAt }).SingleOrDefaultAsync(), who.Profile.DaysOff,
            attendance = mark == null ? null : new { mark.Status, mark.InAt, mark.OutAt },
            leaves = await db.StaffLeaves.IgnoreQueryFilters().AsNoTracking().Where(l => l.TenantId == tenant.TenantId && l.StaffId == staff).OrderByDescending(l => l.Id).Take(20).Select(l => new { l.Id, l.FromOn, l.ToOn, l.Reason, l.Status, l.Answer }).ToListAsync()
        };
    }

    public async Task<object> CheckInOut(bool leaving)
    {
        var (record, _) = await MustBe();
        var (today, now) = (Clock.Today, DateTimeOffset.UtcNow);
        var row = await db.StaffAttendance.IgnoreQueryFilters().SingleOrDefaultAsync(a => a.TenantId == tenant.TenantId && a.StaffId == record.Id && a.Date == today);
        if (!leaving)
        {
            if (row?.InAt != null) throw ApiException.Conflict("You already checked in today.");
            if (row == null) db.StaffAttendance.Add(row = new StaffAttendance { StaffId = record.Id, Date = today });
            (row.Status, row.InAt, row.UserId) = ("Present", now, tenant.UserId);
        }
        else
        {
            // Somebody on a night shift leaves on the day after they came.
            if (row?.InAt == null) { var before = today.AddDays(-1); row = await db.StaffAttendance.IgnoreQueryFilters().SingleOrDefaultAsync(a => a.TenantId == tenant.TenantId && a.StaffId == record.Id && a.Date == before && a.InAt != null && a.OutAt == null); }
            if (row?.InAt == null) throw ApiException.Conflict("Check in first.");
            if (row.OutAt != null) throw ApiException.Conflict("You already checked out.");
            row.OutAt = now;
        }
        await db.SaveChangesAsync();
        return new { row.Status, row.InAt, row.OutAt };
    }

    public async Task<object> AskLeave(LeaveRequest input)
    {
        var (record, _) = await MustBe();
        if (input.FromOn < Clock.Today || input.ToOn < input.FromOn || input.ToOn.DayNumber - input.FromOn.DayNumber > 60 || input.FromOn > Clock.Today.AddDays(366)) throw ApiException.Invalid("Choose the first and last day, from today on.");
        if (await db.StaffLeaves.IgnoreQueryFilters().AnyAsync(l => l.TenantId == tenant.TenantId && l.StaffId == record.Id && (l.Status == "Requested" || l.Status == "Approved") && l.FromOn <= input.ToOn && l.ToOn >= input.FromOn)) throw ApiException.Conflict("You already asked for leave on some of these days.");
        var leave = new StaffLeave { StaffId = record.Id, FromOn = input.FromOn, ToOn = input.ToOn, Reason = input.Reason.Trim() };
        db.StaffLeaves.Add(leave);
        await notify.ToStaff(record.PropertyId, ["Manager"], "staff", "A leave request", $"{RecordService.Read(record.DataJson).GetValueOrDefault("name")}, {input.FromOn:d MMM} to {input.ToOn:d MMM}", "Staff");
        await db.SaveChangesAsync();
        return new { leave.Id, leave.Status };
    }
    public async Task CancelLeave(int id)
    {
        var (record, _) = await MustBe();
        var leave = await db.StaffLeaves.IgnoreQueryFilters().SingleOrDefaultAsync(l => l.Id == id && l.TenantId == tenant.TenantId && l.StaffId == record.Id) ?? throw ApiException.NotFound("Leave request not found.");
        if (leave.Status is not ("Requested" or "Approved") || leave.FromOn <= Clock.Today && leave.Status == "Approved") throw ApiException.Conflict("This leave cannot be cancelled any more.");
        leave.Status = "Cancelled";
        await db.SaveChangesAsync();
    }
}
public sealed record StaffRequest(int PropertyId, [Required, MaxLength(150)] string Name, [Required, MaxLength(100)] string Designation, [Required, MaxLength(30)] string Phone, decimal Salary, int? UserId = null, [EmailAddress, MaxLength(256)] string? Email = null, [MaxLength(150)] string? EmergencyContact = null, DateOnly? JoinedOn = null, DateOnly? LeftOn = null,
    int? ShiftId = null, string[]? DaysOff = null, string[]? Skills = null, bool IsActive = true);
public sealed record ShiftRequest([Required, MaxLength(60)] string Name, [Required] string StartsAt, [Required] string EndsAt);
public sealed record AttendanceMark(int StaffId, string Status, string? Note = null);
public sealed record AttendanceRequest(DateOnly Date, [Required] AttendanceMark[] People);
public sealed record LeaveRequest(DateOnly FromOn, DateOnly ToOn, [Required, MaxLength(300)] string Reason);
public sealed record SalaryRequest([Required] string Month, [Required, MaxLength(20)] string Method, decimal Additions = 0, decimal Deductions = 0, DateOnly? PaidOn = null, [MaxLength(200)] string? Reference = null, [MaxLength(300)] string? Note = null);
