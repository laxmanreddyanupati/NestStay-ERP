using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Modules.Billing;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Operations;

public sealed record CheckItem(string Text, bool Done = false);

// Housekeeping, laundry, servicing and other tasks: who does them, by when, and proof that they were done.
// Complaints appear in the same lists, and keep their own ticket.
public sealed class WorkService(NestStayDbContext db, ITenantContext tenant, Crew crew, Notifier notify, AuditScope audit, FinanceFiles files, CostService costs, StockService stock)
{
    public const string Waiting = "Awaiting approval";
    // Records that carry a WorkItem. The first three can need a checklist, a photo or an approval.
    public static readonly string[] Checked = ["housekeeping", "servicing", "tasks"], Kinds = [.. Checked, "laundry"], All = [.. Kinds, "complaints"];
    static readonly string[] Finished = ["Completed", "Cancelled", "Archived", "Delivered", "Resolved", "Closed"];
    public static readonly string[] Priorities = ["Emergency", "High", "Medium", "Low"];
    public static string Page(string module) => module switch { "housekeeping" => "Housekeeping", "laundry" => "Laundry", "complaints" => "Maintenance", "servicing" => "Servicing", _ => "Work" };

    bool IsManager => Access.Management.Split(',').Contains(tenant.Role);
    bool IsSupervisor => IsManager || tenant.Role == "Warden";

    public static List<CheckItem> Checklist(string json) { try { return JsonSerializer.Deserialize<List<CheckItem>>(json, JsonSerializerOptions.Web) ?? []; } catch (JsonException) { return []; } }
    public static string Checklist(IEnumerable<string>? steps)
    {
        var list = (steps ?? []).Select(s => s?.Trim() ?? "").Where(s => s != "").ToList();
        if (list.Count > 20 || list.Any(s => s.Length > 120)) throw ApiException.Invalid("Use up to 20 steps of up to 120 characters.");
        return JsonSerializer.Serialize(list.Select(s => new CheckItem(s)), JsonSerializerOptions.Web);
    }

    void Log(int recordId, string kind, string note, string from = "", string to = "") => db.RecordEvents.Add(new RecordEvent { RecordId = recordId, Kind = kind, FromStatus = from, ToStatus = to, Note = RentRun.Short(note, 500), UserId = tenant.UserId == 0 ? null : tenant.UserId });

    // ---- Following the record ----

    // Work recorded before this existed gets its row the first time it is used.
    public async Task<WorkItem> For(OperationalRecord record)
    {
        if (await db.WorkItems.SingleOrDefaultAsync(w => w.RecordId == record.Id) is { } known) return known;
        var data = RecordService.Read(record.DataJson);
        var name = data.GetValueOrDefault("assignee", "");
        var item = new WorkItem { RecordId = record.Id, DueAt = LocalTime.At(record.RecordDate, "18:00"), AssigneeName = name == "Unassigned" ? "" : name, Priority = Priorities.Contains(data.GetValueOrDefault("priority")) ? data["priority"] : "Medium" };
        if (record.ResidentId != null) item.RoomId = await db.Residents.Where(r => r.Id == record.ResidentId).Select(r => r.RoomId).SingleOrDefaultAsync();
        if (record.Status is "Completed" or "Delivered") item.CompletedAt = record.CreatedAt;
        db.WorkItems.Add(item);
        return item;
    }

    public async Task Opened(OperationalRecord record, bool assign = false)
    {
        var item = await For(record);
        Log(record.Id, "Created", "", "", record.Status);
        await db.SaveChangesAsync();
        // A job left for the property to hand out goes to whoever is free.
        if (assign && item.AssigneeName == "" && await crew.Pick(record.PropertyId, record.Module == "servicing" ? "MaintenanceStaff" : "HousekeepingStaff", "", record.RecordDate) is { } worker) await Give(record, item, worker, "Assigned automatically");
    }

    public async Task Edited(OperationalRecord record)
    {
        var item = await For(record);
        var data = RecordService.Read(record.DataJson);
        var name = data.GetValueOrDefault("assignee", "");
        if (record.Module == "housekeeping" && name != item.AssigneeName && !(name == "Unassigned" && item.AssigneeName == ""))
            (item.AssigneeName, item.AssigneeUserId, item.AssignedAt) = name == "Unassigned" ? ("", (int?)null, (DateTimeOffset?)null) : (name, (int?)null, (DateTimeOffset?)DateTimeOffset.UtcNow);
        if (Priorities.Contains(data.GetValueOrDefault("priority"))) item.Priority = data["priority"];
        if (LocalTime.DayOf(item.DueAt) != record.RecordDate) (item.DueAt, item.RemindedAt, item.MissedAt) = (LocalTime.At(record.RecordDate, "18:00"), null, null);
        await db.SaveChangesAsync();
    }

    // Called before a status changes. Returns the status it really gets, which is an approval step when one is needed.
    public async Task<string> Moving(OperationalRecord record, string to)
    {
        if (!Checked.Contains(record.Module) || to != "Completed") return to;
        var item = await For(record);
        if (record.Status == Waiting && !IsManager) throw ApiException.Forbidden("A manager has to approve this work.");
        if (Checklist(item.ChecklistJson).Any(c => !c.Done)) throw ApiException.Conflict("Tick off every step of the checklist first.");
        if (item.RequiresPhoto && !await db.Attachments.AnyAsync(a => a.OwnerType == FinanceFiles.Work && a.OwnerId == record.Id && a.Stage == "After")) throw ApiException.Conflict("Add a photo of the finished work first.");
        return item.RequiresApproval && !IsManager ? Waiting : to;
    }

    public async Task Moved(OperationalRecord record, string from, string note)
    {
        var item = await For(record);
        var now = DateTimeOffset.UtcNow;
        Log(record.Id, "Status", note, from, record.Status);
        if (record.Status is "In progress" or "Accepted") { item.StartedAt ??= now; (item.CompletedAt, item.CompletedByUserId) = (null, null); }
        if (record.Status is Waiting or "Completed" or "Delivered" && item.CompletedAt == null) (item.CompletedAt, item.CompletedByUserId) = (now, tenant.UserId == 0 ? null : tenant.UserId);
        if (record.Status == "Cancelled") item.CompletedAt ??= now;
        if (record.Status == Waiting) await notify.ToStaff(record.PropertyId, ["Manager"], record.Module, "Work to approve", Subject(record), "Work");
        if (record.Status == "Completed")
        {
            if (from == Waiting) (item.ApprovedByUserId, item.ApprovedAt) = (tenant.UserId, now);
            if (item.ScheduleId is { } schedule) { var on = LocalTime.DayOf(item.CompletedAt!.Value); await db.WorkSchedules.IgnoreQueryFilters().Where(s => s.Id == schedule && s.TenantId == record.TenantId).ExecuteUpdateAsync(s => s.SetProperty(x => x.LastOn, on)); }
            if (item.AssetId is { } asset)
            {
                db.AssetEvents.Add(new AssetEvent { AssetId = asset, Kind = "Service", Note = RentRun.Short(Subject(record) + (note == "" ? "" : $": {note}"), 500), Cost = await costs.Total(record.Module, record.Id), RecordId = record.Id, UserId = tenant.UserId == 0 ? null : tenant.UserId });
            }
            await notify.ToResident(record.ResidentId, record.Module, "Your request is done", $"{Subject(record)}. Tell us how it went.", "Housekeeping");
        }
        await db.SaveChangesAsync();
    }

    public static string Subject(OperationalRecord r) { var d = RecordService.Read(r.DataJson); return d.GetValueOrDefault("subject", "") is { Length: > 0 } s ? s + (d.GetValueOrDefault("room", "") is { Length: > 0 } room && r.Module == "housekeeping" ? $", room {room}" : "") : $"{r.Module} {r.Id}"; }

    // ---- The task center ----

    public sealed class Row
    {
        public int Id { get; init; }
        public string Module { get; init; } = "";
        public string Status { get; init; } = "";
        public int? PropertyId { get; init; }
        public string? Property { get; init; }
        public string? Resident { get; init; }
        public string? Room { get; init; }
        public string DataJson { get; init; } = "{}";
        public DateOnly RecordDate { get; init; }
        public DateTimeOffset? DueAt { get; init; }
        public int? AssigneeUserId { get; init; }
        public string? AssigneeName { get; init; }
        public string? Priority { get; init; }
        public int Order { get; init; }
        public bool Late { get; init; }
        public int? AssetId { get; init; }
        public string? ChecklistJson { get; init; }
        public bool RequiresPhoto { get; init; }
        public bool RequiresApproval { get; init; }
    }

    public string[] Mine => All.Where(m => StaffPermissions.CanManageModule(tenant.Role, m)).ToArray();

    // General tasks are private to the person who has them, except for supervisors.
    public static IQueryable<OperationalRecord> Visible(NestStayDbContext db, ITenantContext tenant, IQueryable<OperationalRecord> source) =>
        Access.Management.Split(',').Contains(tenant.Role) || tenant.Role is "Warden" or "" ? source : source.Where(r => r.Module != "tasks" || db.WorkItems.Any(w => w.RecordId == r.Id && w.AssigneeUserId == tenant.UserId));

    public IQueryable<Row> Rows(WorkQuery query)
    {
        var modules = Mine;
        if (query.Module is { Length: > 0 } module) modules = modules.Contains(module) ? [module] : throw ApiException.Forbidden("You do not have access to this work.");
        var now = DateTimeOffset.UtcNow;
        var (start, end, today) = (Clock.StartOf(Clock.Today), Clock.StartOf(Clock.Today.AddDays(1)), Clock.Today);
        var source = Visible(db, tenant, db.Records.AsNoTracking().Where(r => modules.Contains(r.Module) && r.Status != "Archived"));
        if (query.PropertyId is { } property) source = source.Where(r => r.PropertyId == property);
        if (query.Term is { } term) source = source.Where(r => r.SearchText.Contains(term) || db.Residents.Any(p => p.Id == r.ResidentId && p.Name.ToLower().Contains(term)));
        var rows = from r in source
                   join w in db.WorkItems on r.Id equals w.RecordId into works from w in works.DefaultIfEmpty()
                   join t in db.MaintenanceTickets on r.Id equals t.RecordId into tickets from t in tickets.DefaultIfEmpty()
                   select new Row
                   {
                       Id = r.Id, Module = r.Module, Status = r.Status, PropertyId = r.PropertyId, DataJson = r.DataJson, RecordDate = r.RecordDate, DueAt = t != null ? t.DueAt : w != null ? w.DueAt : null,
                       Property = db.Properties.Where(p => p.Id == r.PropertyId).Select(p => p.Name).FirstOrDefault(), Resident = db.Residents.Where(p => p.Id == r.ResidentId).Select(p => p.Name).FirstOrDefault(),
                       Room = db.Rooms.Where(x => x.Id == (t != null ? t.RoomId : w != null ? w.RoomId : null)).Select(x => x.Number).FirstOrDefault(),
                       AssigneeUserId = t != null ? t.AssigneeUserId : w != null ? w.AssigneeUserId : null, AssigneeName = t != null ? t.AssigneeName : w != null ? w.AssigneeName : "",
                       Priority = r.Module == "complaints" ? (r.DataJson.Contains("\"priority\":\"Emergency\"") ? "Emergency" : r.DataJson.Contains("\"priority\":\"High\"") ? "High" : r.DataJson.Contains("\"priority\":\"Low\"") ? "Low" : "Medium") : w != null ? w.Priority : "Medium",
                       AssetId = t != null ? t.AssetId : w != null ? w.AssetId : null, ChecklistJson = w != null ? w.ChecklistJson : null, RequiresPhoto = w != null && w.RequiresPhoto, RequiresApproval = w != null && w.RequiresApproval
                   };
        bool open = query.View is not "done";
        rows = open ? rows.Where(r => !Finished.Contains(r.Status)) : rows.Where(r => Finished.Contains(r.Status));
        rows = query.View switch
        {
            "today" => rows.Where(r => r.Status != Waiting && (r.DueAt != null ? r.DueAt >= start && r.DueAt < end : r.RecordDate == today)),
            "upcoming" => rows.Where(r => r.Status != Waiting && (r.DueAt != null ? r.DueAt >= end : r.RecordDate > today)),
            "overdue" => rows.Where(r => r.Status != Waiting && (r.DueAt != null ? r.DueAt < now : r.RecordDate < today)),
            "approval" => rows.Where(r => r.Status == Waiting),
            _ => rows
        };
        if (query.Status is { Length: > 0 } status) rows = rows.Where(r => r.Status == status);
        if (query.Priority is { Length: > 0 } priority) rows = rows.Where(r => r.Priority == priority);
        var me = tenant.UserId;
        rows = query.Assignee switch { null or "" => rows, "me" => rows.Where(r => r.AssigneeUserId == me), "none" => rows.Where(r => r.AssigneeName == "" || r.AssigneeName == null), var id => int.TryParse(id, out var user) ? rows.Where(r => r.AssigneeUserId == user) : throw ApiException.Invalid("Choose a person.") };
        return query.View == "done" ? rows.OrderByDescending(r => r.Id)
            : query.Sort == "priority" ? rows.OrderBy(r => r.Priority == "Emergency" ? 0 : r.Priority == "High" ? 1 : r.Priority == "Medium" ? 2 : 3).ThenBy(r => r.DueAt).ThenBy(r => r.Id)
            : rows.OrderBy(r => r.DueAt == null).ThenBy(r => r.DueAt).ThenBy(r => r.Id);
    }

    public object View(Row r)
    {
        var d = RecordService.Read(r.DataJson);
        var steps = Checklist(r.ChecklistJson ?? "[]");
        return new
        {
            r.Id, r.Module, r.Status, r.PropertyId, r.Property, r.Resident, room = r.Room ?? d.GetValueOrDefault("room"), title = d.GetValueOrDefault("subject", $"{r.Module} {r.Id}"), category = d.GetValueOrDefault("category"), details = d.GetValueOrDefault("details"), r.DueAt, r.RecordDate,
            late = !Finished.Contains(r.Status) && r.Status != Waiting && (r.DueAt is { } due ? due < DateTimeOffset.UtcNow : r.RecordDate < Clock.Today), r.AssigneeUserId, r.AssigneeName, r.Priority, r.AssetId, steps = steps.Count, stepsDone = steps.Count(s => s.Done), r.RequiresPhoto, r.RequiresApproval,
            allowedStatuses = Steps(r.Module, r.Status)
        };
    }
    string[] Steps(string module, string status) => RecordCatalog.Next(module, status).Where(s => (status != Waiting || IsManager) && (module != "complaints" || s != "Assigned")).ToArray();

    public async Task<object> Summary(int? propertyId, CancellationToken cancellationToken)
    {
        async Task<int> Count(string view, string? assignee = null) => await Rows(new WorkQuery { View = view, PropertyId = propertyId, Assignee = assignee }).CountAsync(cancellationToken);
        var open = await Rows(new WorkQuery { View = "open", PropertyId = propertyId }).GroupBy(r => r.Module).Select(g => new { module = g.Key, count = g.Count() }).ToListAsync(cancellationToken);
        bool Can(string module) => StaffPermissions.CanManageModule(tenant.Role, module);
        return new
        {
            today = await Count("today"), upcoming = await Count("upcoming"), overdue = await Count("overdue"), approval = await Count("approval"), unassigned = await Count("open", "none"), mine = await Count("open", "me"), byModule = open,
            visitors = Can("visitors") ? await db.Records.CountAsync(r => r.Module == "visitors" && r.Status == "Requested" && (propertyId == null || r.PropertyId == propertyId), cancellationToken) : (int?)null,
            lowStock = Can("inventory") ? (await stock.Low(propertyId, cancellationToken)).Count : (int?)null,
            supervisor = IsSupervisor, manager = IsManager
        };
    }

    async Task<OperationalRecord> Find(int id, bool complaints = false)
    {
        var record = await Visible(db, tenant, db.Records).SingleOrDefaultAsync(r => r.Id == id && (Kinds.Contains(r.Module) || complaints && r.Module == "complaints")) ?? throw ApiException.NotFound("Task not found.");
        if (!StaffPermissions.CanManageModule(tenant.Role, record.Module)) throw ApiException.Forbidden();
        return record;
    }

    public async Task<object> Get(int id)
    {
        var record = await Find(id);
        var w = await db.WorkItems.AsNoTracking().SingleOrDefaultAsync(x => x.RecordId == id) ?? new WorkItem { DueAt = LocalTime.At(record.RecordDate, "18:00"), AssigneeName = RecordService.Read(record.DataJson).GetValueOrDefault("assignee", "") };
        var events = await (from e in db.RecordEvents join u in db.Users on new { e.TenantId, Id = e.UserId } equals new { u.TenantId, Id = (int?)u.Id } into people from u in people.DefaultIfEmpty() where e.RecordId == id orderby e.Id
                            select new { e.Id, e.Kind, e.FromStatus, e.ToStatus, e.Note, e.CreatedAt, author = u == null ? "Automation" : u.Name }).ToListAsync();
        return new
        {
            record.Id, record.Module, record.Status, record.PropertyId, property = await db.Properties.Where(p => p.Id == record.PropertyId).Select(p => p.Name).SingleOrDefaultAsync(), resident = await db.Residents.Where(r => r.Id == record.ResidentId).Select(r => r.Name).SingleOrDefaultAsync(),
            room = await db.Rooms.Where(r => r.Id == w.RoomId).Select(r => r.Number).SingleOrDefaultAsync(), data = RecordService.Read(record.DataJson), record.RecordDate, w.DueAt, w.Priority, w.AssigneeUserId, w.AssigneeName, w.AssignedAt, w.Area, checklist = Checklist(w.ChecklistJson), w.RequiresPhoto, w.RequiresApproval, w.EstimatedCost,
            w.StartedAt, w.CompletedAt, w.ApprovedAt, w.Rating, w.Feedback, asset = await db.Assets.Where(a => a.Id == w.AssetId).Select(a => new { a.Id, a.Code, a.Name }).SingleOrDefaultAsync(), schedule = await db.WorkSchedules.Where(s => s.Id == w.ScheduleId).Select(s => new { s.Id, s.Title, s.Frequency, s.NextOn, s.ProfessionalOnly }).SingleOrDefaultAsync(),
            vendor = await db.Records.IgnoreQueryFilters().Where(v => v.Id == w.VendorId && v.TenantId == record.TenantId).Select(v => v.DataJson).SingleOrDefaultAsync() is { } vendor ? RecordService.Read(vendor).GetValueOrDefault("name") : null,
            events, files = await files.List(FinanceFiles.Work, id, default), costs = await costs.List(record.Module, id), supplies = await stock.Used("work", id), allowedStatuses = Steps(record.Module, record.Status), manager = IsManager, supervisor = IsSupervisor
        };
    }

    // ---- Changing the work ----

    async Task Give(OperationalRecord record, WorkItem item, AppUser? worker, string kind)
    {
        (item.AssigneeUserId, item.AssigneeName, item.AssignedAt, item.RemindedAt) = (worker?.Id, worker?.Name ?? "", worker == null ? null : DateTimeOffset.UtcNow, null);
        if (record.Module == "housekeeping") { var data = RecordService.Read(record.DataJson); data["assignee"] = worker?.Name ?? "Unassigned"; record.DataJson = JsonSerializer.Serialize(data); }
        Log(record.Id, worker == null ? "Unassigned" : kind, worker?.Name ?? "");
        if (worker != null) notify.To(worker.Id, record.Module, "New task for you", $"{Subject(record)}, due {item.DueAt.ToOffset(TimeSpan.FromMinutes(330)):dd MMM HH:mm}", "My tasks");
        await db.SaveChangesAsync();
    }

    public async Task<object> Assign(WorkAssignment input, MaintenanceService maintenance)
    {
        var ids = input.Ids.Distinct().ToList();
        if (ids.Count is 0 or > 100) throw ApiException.Invalid("Choose from 1 to 100 tasks.");
        var records = await db.Records.Where(r => ids.Contains(r.Id) && All.Contains(r.Module)).OrderBy(r => r.Id).ToListAsync();
        if (records.Count != ids.Count) throw ApiException.NotFound("One of these tasks was not found.");
        foreach (var record in records)
        {
            if (!StaffPermissions.CanManageModule(tenant.Role, record.Module)) throw ApiException.Forbidden();
            if (Finished.Contains(record.Status) || record.Status == Waiting) throw ApiException.Conflict($"{Subject(record)} is {record.Status.ToLowerInvariant()}, so it cannot be given to somebody else.");
            var worker = input.UserId is { } id ? await crew.At(record.PropertyId, Crew.Roles[record.Module]).SingleOrDefaultAsync(u => u.Id == id) ?? throw ApiException.Invalid($"Choose somebody who does this work at the property of {Subject(record)}.") : null;
            if (record.Module == "complaints") await maintenance.Hand(record, worker); else await Give(record, await For(record), worker, "Assigned");
        }
        audit.Details = $"{ids.Count} to {(input.UserId is { } to ? $"user {to}" : "nobody")}";
        return new { assigned = records.Count };
    }

    public async Task<object> Plan(int id, WorkPlan input)
    {
        var record = await Find(id);
        if (Finished.Contains(record.Status)) throw ApiException.Conflict("This work is already finished.");
        var item = await For(record);
        if (!Priorities.Contains(input.Priority)) throw ApiException.Invalid("Choose Emergency, High, Medium or Low.");
        if (!Money.Valid(input.EstimatedCost)) throw ApiException.Invalid("Enter an amount with up to two decimal places.");
        if (input.DueOn.DayNumber < record.RecordDate.DayNumber - 366 || input.DueHour is < 0 or > 23) throw ApiException.Invalid("Choose the day and hour.");
        var done = Checklist(item.ChecklistJson).Where(c => c.Done).Select(c => c.Text).ToHashSet();
        item.ChecklistJson = JsonSerializer.Serialize(Checklist(Checklist(input.Checklist)).Select(c => c with { Done = done.Contains(c.Text) }), JsonSerializerOptions.Web);
        (item.Priority, item.RequiresPhoto, item.RequiresApproval, item.EstimatedCost, item.DueAt) = (input.Priority, input.RequiresPhoto, input.RequiresApproval, input.EstimatedCost, LocalTime.At(input.DueOn, $"{input.DueHour:00}:00"));
        (item.RemindedAt, item.MissedAt) = (null, null);
        Log(id, "Planned", $"{item.Priority} priority, due {input.DueOn:dd MMM} {input.DueHour:00}:00");
        await db.SaveChangesAsync();
        return await Get(id);
    }

    public async Task<object> Tick(int id, CheckTick input)
    {
        var record = await Find(id);
        if (Finished.Contains(record.Status) || record.Status == Waiting) throw ApiException.Conflict("This work is already finished.");
        var item = await For(record);
        var list = Checklist(item.ChecklistJson);
        if (input.Index < 0 || input.Index >= list.Count) throw ApiException.Invalid("Choose a step of the checklist.");
        list[input.Index] = list[input.Index] with { Done = input.Done };
        item.ChecklistJson = JsonSerializer.Serialize(list, JsonSerializerOptions.Web);
        await db.SaveChangesAsync();
        return new { checklist = list };
    }

    public async Task<object> Cost(int id, CostEntry input, string? key)
    {
        var record = await Find(id, complaints: true);
        var posted = await costs.Post(record.Module, id, CostService.Key(record.Module, id, key), record.PropertyId, record.Module switch { "complaints" => "Maintenance", "servicing" => "Preventive maintenance", "housekeeping" => "Housekeeping", "laundry" => "Laundry", _ => "Operations" }, input);
        audit.EntityId = id;
        return posted;
    }
    public async Task<object> Costs(int id) { var record = await Find(id, complaints: true); return new { items = await costs.List(record.Module, id), total = await costs.Total(record.Module, id), supplies = await stock.Used("work", id) }; }

    // Supplies leave the stock of the property where the work is.
    public async Task<object> Supplies(int id, StockUse input, string? key)
    {
        var record = await Find(id, complaints: true);
        if (record.PropertyId is not { } property) throw ApiException.Invalid("This work has no property.");
        await stock.Use(property, input, "work", id, key == null ? null : $"work:{id}:{Tokens.Hash(key)[..32]}");
        audit.EntityId = id;
        return await stock.Used("work", id);
    }
    public async Task Check(int id) => await Find(id);

    // ---- Schedules ----

    static readonly string[] Frequencies = ["Daily", "Weekly", "Monthly", "Quarterly", "Half-yearly", "Yearly"];
    public static DateOnly After(WorkSchedule s, DateOnly on) => s.Frequency switch
    {
        "Daily" => on.AddDays(s.Interval), "Weekly" => on.AddDays(7 * s.Interval), "Quarterly" => on.AddMonths(3 * s.Interval), "Half-yearly" => on.AddMonths(6 * s.Interval), "Yearly" => on.AddYears(s.Interval), _ => on.AddMonths(s.Interval)
    };
    string[] ScheduleModules => Checked.Where(m => StaffPermissions.CanManageModule(tenant.Role, m)).ToArray();

    public IQueryable<ScheduleRow> Schedules(ListQuery query, string? module)
    {
        var modules = ScheduleModules.Where(m => string.IsNullOrEmpty(module) || m == module).ToArray();
        var rows = db.WorkSchedules.AsNoTracking().Where(s => modules.Contains(s.Module));
        if (query.PropertyId is { } property) rows = rows.Where(s => s.PropertyId == property);
        if (query.Status == "Paused") rows = rows.Where(s => !s.IsActive); else if (query.Status == "Active") rows = rows.Where(s => s.IsActive);
        if (query.Term is { } term) rows = rows.Where(s => s.Title.ToLower().Contains(term) || s.Category.ToLower().Contains(term));
        rows = query.Sort switch { "title" => rows.By(s => s.Title, query.Descending).ThenBy(s => s.Id), _ => rows.OrderByDescending(s => s.IsActive).ThenBy(s => s.NextOn).ThenBy(s => s.Id) };
        return rows.Select(s => new ScheduleRow
        {
            Id = s.Id, PropertyId = s.PropertyId, Property = db.Properties.Where(p => p.Id == s.PropertyId).Select(p => p.Name).FirstOrDefault(), Module = s.Module, Title = s.Title, Category = s.Category, Area = s.Area, AssetId = s.AssetId, Asset = db.Assets.Where(a => a.Id == s.AssetId).Select(a => a.Code + " " + a.Name).FirstOrDefault(),
            RoomId = s.RoomId, Room = db.Rooms.Where(r => r.Id == s.RoomId).Select(r => r.Number).FirstOrDefault(), EveryRoom = s.EveryRoom, Frequency = s.Frequency, Interval = s.Interval, NextOn = s.NextOn, LastOn = s.LastOn, EndsOn = s.EndsOn, LeadDays = s.LeadDays, DueHour = s.DueHour, Priority = s.Priority, AssigneeUserId = s.AssigneeUserId,
            Assignee = db.Users.Where(u => u.Id == s.AssigneeUserId && u.TenantId == s.TenantId).Select(u => u.Name).FirstOrDefault(), VendorId = s.VendorId, ChecklistJson = s.ChecklistJson, EstimatedCost = s.EstimatedCost, RequiresPhoto = s.RequiresPhoto, RequiresApproval = s.RequiresApproval, ProfessionalOnly = s.ProfessionalOnly, IsActive = s.IsActive
        });
    }

    public async Task<object> SaveSchedule(ScheduleRequest input, int? id)
    {
        if (!ScheduleModules.Contains(input.Module)) throw ApiException.Invalid("Choose servicing, housekeeping or tasks.");
        if (!await db.Properties.AnyAsync(p => p.Id == input.PropertyId && !p.IsArchived)) throw ApiException.Invalid("Choose an assigned active property.");
        if (!Frequencies.Contains(input.Frequency)) throw ApiException.Invalid("Choose how often this repeats.");
        if (!Priorities.Contains(input.Priority)) throw ApiException.Invalid("Choose Emergency, High, Medium or Low.");
        if (!Money.Valid(input.EstimatedCost)) throw ApiException.Invalid("Enter an amount with up to two decimal places.");
        if (id == null && input.NextOn < Clock.Today || input.EndsOn < input.NextOn) throw ApiException.Invalid("Start today or later, and end after the start.");
        if (input.RoomId is { } room && !await db.Rooms.AnyAsync(r => r.Id == room && r.PropertyId == input.PropertyId && !r.IsArchived)) throw ApiException.Invalid("Choose a room of this property.");
        if (input.AssetId is { } asset && !await db.Assets.AnyAsync(a => a.Id == asset && a.PropertyId == input.PropertyId && a.Status != "Retired")) throw ApiException.Invalid("Choose an asset of this property.");
        if (input.AssigneeUserId is { } user && !await crew.At(input.PropertyId, Crew.Roles[input.Module]).AnyAsync(u => u.Id == user)) throw ApiException.Invalid("Choose a staff member who works at this property.");
        if (input.VendorId is { } vendor && !await db.Records.IgnoreQueryFilters().AnyAsync(v => v.Id == vendor && v.TenantId == tenant.TenantId && v.Module == "vendors" && v.Status == "Active")) throw ApiException.Invalid("Choose an active vendor.");
        WorkSchedule s;
        if (id is { } existing) s = await db.WorkSchedules.SingleOrDefaultAsync(x => x.Id == existing && x.Module == input.Module) ?? throw ApiException.NotFound("Schedule not found.");
        else db.WorkSchedules.Add(s = new WorkSchedule { Module = input.Module });
        (s.PropertyId, s.Title, s.Category, s.Area, s.AssetId, s.RoomId, s.EveryRoom) = (input.PropertyId, input.Title.Trim(), input.Category?.Trim() ?? "", input.Area?.Trim() ?? "", input.AssetId, input.RoomId, input.EveryRoom && input.RoomId == null && input.AssetId == null);
        (s.Frequency, s.Interval, s.NextOn, s.EndsOn, s.LeadDays, s.DueHour, s.Priority) = (input.Frequency, input.Interval, input.NextOn, input.EndsOn, input.LeadDays, input.DueHour, input.Priority);
        (s.AssigneeUserId, s.VendorId, s.ChecklistJson, s.EstimatedCost, s.RequiresPhoto, s.RequiresApproval, s.ProfessionalOnly) = (input.AssigneeUserId, input.VendorId, Checklist(input.Checklist), input.EstimatedCost, input.RequiresPhoto, input.RequiresApproval, input.ProfessionalOnly);
        await db.SaveChangesAsync();
        (audit.EntityId, audit.Details) = (s.Id, $"{s.Title}, {s.Frequency.ToLowerInvariant()} from {s.NextOn:yyyy-MM-dd}");
        return new { s.Id };
    }

    public async Task Pause(int id, bool active)
    {
        var s = await db.WorkSchedules.SingleOrDefaultAsync(x => x.Id == id && Checked.Contains(x.Module)) ?? throw ApiException.NotFound("Schedule not found.");
        if (!StaffPermissions.CanManageModule(tenant.Role, s.Module)) throw ApiException.Forbidden();
        // Starting again does not make up for the time it was paused.
        if (active) while (s.NextOn < Clock.Today) s.NextOn = After(s, s.NextOn);
        s.IsActive = active;
        audit.Details = active ? "Started" : "Paused";
        await db.SaveChangesAsync();
    }

    // The usual cleaning plan for a property, taken from its rooms and floors. Running it again adds only what is missing.
    // Work whose hour has passed today starts tomorrow, so a new plan does not begin with missed tasks.
    public async Task<object> CleaningPlan(int propertyId)
    {
        if (!await db.Properties.AnyAsync(p => p.Id == propertyId && !p.IsArchived)) throw ApiException.NotFound("Property not found.");
        var floors = await db.Rooms.Where(r => r.PropertyId == propertyId && !r.IsArchived).Select(r => r.Floor).Distinct().OrderBy(f => f).ToListAsync();
        if (floors.Count == 0) throw ApiException.Conflict("Add rooms to this property first.");
        var names = await db.Floors.Where(f => f.PropertyId == propertyId).ToDictionaryAsync(f => f.Level, f => f.Name);
        var known = (await db.WorkSchedules.Where(s => s.PropertyId == propertyId && s.Module == "housekeeping").Select(s => s.Title).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = 0;
        void Add(string title, string area, bool rooms, string frequency, int interval, int hour, params string[] steps)
        {
            if (!known.Add(title)) return;
            db.WorkSchedules.Add(new WorkSchedule { PropertyId = propertyId, Module = "housekeeping", Title = title, Area = area, EveryRoom = rooms, Frequency = frequency, Interval = interval, NextOn = Clock.IndiaNow.Hour < hour ? Clock.Today : Clock.Today.AddDays(1), DueHour = hour, ChecklistJson = Checklist(steps) });
            added++;
        }
        Add("Room cleaning", "Room", true, "Daily", 1, 14, "Sweep and mop the floor", "Empty the bin", "Wipe surfaces");
        Add("Bathroom cleaning", "Bathroom", true, "Daily", 2, 14, "Clean the toilet and basin", "Mop the floor", "Check soap and water");
        foreach (var floor in floors) Add($"Corridor cleaning, {(names.GetValueOrDefault(floor) is { Length: > 0 } name ? name : $"floor {floor}")}", "Corridor", false, "Daily", 1, 11, "Sweep and mop", "Check the lights");
        Add("Common areas", "Common area", false, "Daily", 1, 11, "Clean the entrance and stairs", "Clean shared rooms", "Empty the bins");
        Add("Deep cleaning", "Common area", false, "Weekly", 1, 17, "Clean windows and fans", "Clean behind furniture");
        await db.SaveChangesAsync();
        (audit.EntityId, audit.Details) = (propertyId, $"{added} schedules");
        return new { added };
    }

    // Creates the tasks that have come due. Runs inside the automation's transaction, and the key keeps each one single.
    public async Task<int> Generate(string[] modules, CancellationToken cancellationToken, int? propertyId = null)
    {
        var (today, made) = (Clock.Today, 0);
        var due = await db.WorkSchedules.Where(s => modules.Contains(s.Module) && s.IsActive && (propertyId == null || s.PropertyId == propertyId) && db.Properties.Any(p => p.Id == s.PropertyId && !p.IsArchived)).OrderBy(s => s.Id).ToListAsync(cancellationToken);
        foreach (var s in due.Where(s => s.NextOn.AddDays(-s.LeadDays) <= today))
        {
            if (s.EndsOn < s.NextOn) { s.IsActive = false; continue; }
            // Servicing that is still open is not asked for again. Cleaning that was missed stays missed: only today's is created.
            if (s.Module == "servicing" && await db.WorkItems.AnyAsync(w => w.ScheduleId == s.Id && w.CompletedAt == null, cancellationToken)) continue;
            var on = s.NextOn;
            if (s.Module == "housekeeping") while (After(s, on) <= today) on = After(s, on);
            if (s.EndsOn < on) { s.IsActive = false; continue; }
            List<(int? Id, string Number)> places = s.EveryRoom ? (await db.Rooms.Where(r => r.PropertyId == s.PropertyId && !r.IsArchived).OrderBy(r => r.Number).Select(r => new { r.Id, r.Number }).ToListAsync(cancellationToken)).Select(r => ((int?)r.Id, r.Number)).ToList()
                : [(s.RoomId, await db.Rooms.Where(r => r.Id == s.RoomId).Select(r => r.Number).SingleOrDefaultAsync(cancellationToken) ?? "")];
            var keys = (await db.WorkItems.Where(w => w.ScheduleId == s.Id && w.ScheduleKey != null).Select(w => w.ScheduleKey!).ToListAsync(cancellationToken)).ToHashSet();
            var role = s.Module switch { "servicing" => "MaintenanceStaff", "housekeeping" => "HousekeepingStaff", _ => "" };
            foreach (var (roomId, number) in places)
            {
                var key = $"sch:{s.Id}:{on:yyyy-MM-dd}{(roomId == null ? "" : $":{roomId}")}";
                if (!keys.Add(key)) continue;
                var worker = s.AssigneeUserId is { } user && !(await crew.Away([user], on)).ContainsKey(user) ? await crew.At(s.PropertyId, Crew.Roles[s.Module]).SingleOrDefaultAsync(u => u.Id == user, cancellationToken) : null;
                if (worker == null && role != "" && s.VendorId == null) worker = await crew.Pick(s.PropertyId, role, s.Category, on);
                var data = new Dictionary<string, string> { ["subject"] = s.Title, ["date"] = on.ToString("yyyy-MM-dd") };
                if (s.Module == "housekeeping") (data["room"], data["assignee"]) = (number != "" ? number : s.Area == "" ? "Property" : s.Area, worker?.Name ?? "Unassigned");
                else { data["priority"] = s.Priority; if (s.Category != "") data["category"] = s.Category; }
                var record = new OperationalRecord { Module = s.Module, PropertyId = s.PropertyId, Status = "Scheduled", RecordDate = on, DataJson = JsonSerializer.Serialize(data) };
                db.Records.Add(record);
                await db.SaveChangesAsync(cancellationToken);
                db.WorkItems.Add(new WorkItem
                {
                    RecordId = record.Id, Priority = s.Priority, DueAt = LocalTime.At(on, $"{s.DueHour:00}:00"), AssigneeUserId = worker?.Id, AssigneeName = worker?.Name ?? "", AssignedAt = worker == null ? null : DateTimeOffset.UtcNow, RoomId = roomId, AssetId = s.AssetId, VendorId = s.VendorId, Area = s.Area,
                    ChecklistJson = s.ChecklistJson, EstimatedCost = s.EstimatedCost, RequiresPhoto = s.RequiresPhoto, RequiresApproval = s.RequiresApproval, ScheduleId = s.Id, ScheduleKey = key
                });
                Log(record.Id, "Created", "From a schedule", "", "Scheduled");
                await db.SaveChangesAsync(cancellationToken);
                made++;
                if (worker != null && s.Module == "servicing") notify.To(worker.Id, s.Module, "New task for you", $"{s.Title}, due {on:dd MMM}", "My tasks");
            }
            s.NextOn = After(s, on);
        }
        await db.SaveChangesAsync(cancellationToken);
        return made;
    }

    // Real tasks, and the ones each schedule will create.
    public async Task<object> Calendar(string module, int? propertyId, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        if (!Checked.Contains(module) || !StaffPermissions.CanManageModule(tenant.Role, module)) throw ApiException.Forbidden();
        if (from > to || to.DayNumber - from.DayNumber > 42) throw ApiException.Invalid("Choose up to six weeks.");
        var records = await (from r in db.Records.AsNoTracking() join w in db.WorkItems on r.Id equals w.RecordId into works from w in works.DefaultIfEmpty() where r.Module == module && r.Status != "Archived" && r.Status != "Cancelled" && r.RecordDate >= @from && r.RecordDate <= to && (propertyId == null || r.PropertyId == propertyId)
                             orderby r.RecordDate, r.Id select new { r.Id, r.RecordDate, r.Status, r.DataJson, Late = w != null && w.CompletedAt == null && w.DueAt < DateTimeOffset.UtcNow, Assignee = w != null ? w.AssigneeName : "" }).Take(3000).ToListAsync(cancellationToken);
        var plans = await db.WorkSchedules.AsNoTracking().Where(s => s.Module == module && s.IsActive && s.NextOn <= to && (propertyId == null || s.PropertyId == propertyId)).ToListAsync(cancellationToken);
        var planned = plans.SelectMany(s => { var days = new List<(DateOnly, string)>(); for (var on = s.NextOn; on <= to && !(s.EndsOn < on); on = After(s, on)) if (on >= from) days.Add((on, s.Title + (s.EveryRoom ? ", every room" : ""))); return days; }).ToList();
        return Enumerable.Range(0, to.DayNumber - from.DayNumber + 1).Select(from.AddDays).Select(day => new
        {
            date = day, tasks = records.Where(r => r.RecordDate == day).Select(r => { var d = RecordService.Read(r.DataJson); return new { r.Id, r.Status, title = d.GetValueOrDefault("subject", ""), room = d.GetValueOrDefault("room"), r.Assignee, r.Late }; }), planned = planned.Where(p => p.Item1 == day).Select(p => p.Item2)
        });
    }

    // ---- Automation ----

    // Work past its time. Each is reported once.
    public async Task<List<string>> Missed(string module, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var late = await (from w in db.WorkItems join r in db.Records on w.RecordId equals r.Id where r.Module == module && w.CompletedAt == null && w.MissedAt == null && w.DueAt < now && !Finished.Contains(r.Status) orderby w.DueAt select new { w, r }).Take(500).ToListAsync(cancellationToken);
        foreach (var x in late) x.w.MissedAt = now;
        foreach (var g in late.GroupBy(x => x.r.PropertyId)) await notify.ToStaff(g.Key, ["Manager"], module, module == "housekeeping" ? "Cleaning was missed" : "Work is overdue", string.Join(", ", g.Take(8).Select(x => Subject(x.r))) + (g.Count() > 8 ? $" and {g.Count() - 8} more" : ""), "Work");
        await db.SaveChangesAsync(cancellationToken);
        return late.Select(x => Subject(x.r)).ToList();
    }

    // One reminder to each person about what is due today or late.
    public async Task<int> Remind(CancellationToken cancellationToken)
    {
        var end = Clock.StartOf(Clock.Today.AddDays(1));
        var work = await (from w in db.WorkItems join r in db.Records on w.RecordId equals r.Id where w.AssigneeUserId != null && w.CompletedAt == null && w.DueAt < end && !Finished.Contains(r.Status) select new { User = w.AssigneeUserId!.Value, r, w.DueAt }).ToListAsync(cancellationToken);
        var tickets = await (from t in db.MaintenanceTickets join r in db.Records on t.RecordId equals r.Id where t.AssigneeUserId != null && t.ResolvedAt == null && t.DueAt < end && !Finished.Contains(r.Status) select new { User = t.AssigneeUserId!.Value, r, t.DueAt }).ToListAsync(cancellationToken);
        var people = work.Concat(tickets).GroupBy(x => x.User).ToList();
        foreach (var p in people) notify.To(p.Key, "tasks", $"{p.Count()} task{(p.Count() == 1 ? "" : "s")} for today", string.Join(", ", p.OrderBy(x => x.DueAt).Take(8).Select(x => Subject(x.r))) + (p.Count() > 8 ? $" and {p.Count() - 8} more" : "") + ".", "My tasks");
        await db.SaveChangesAsync(cancellationToken);
        return people.Count;
    }

    // ---- Residents ----

    public async Task Rate(int id, int residentId, ServiceRating input)
    {
        var record = await db.Records.SingleOrDefaultAsync(r => r.Id == id && r.ResidentId == residentId && Kinds.Contains(r.Module)) ?? throw ApiException.NotFound("Request not found.");
        if (record.Status is not ("Completed" or "Delivered")) throw ApiException.Conflict("You can rate this once it is finished.");
        var item = await For(record);
        (item.Rating, item.Feedback) = (input.Stars, input.Comment?.Trim() ?? "");
        Log(id, "Rated", $"{input.Stars} of 5{(item.Feedback == "" ? "" : $": {item.Feedback}")}");
        await db.SaveChangesAsync();
    }
}

public sealed class WorkQuery : ListQuery { public string? View { get; set; } public string? Module { get; set; } public string? Priority { get; set; } public string? Assignee { get; set; } }
public sealed class ScheduleRow
{
    public int Id { get; init; }
    public int PropertyId { get; init; }
    public string? Property { get; init; }
    public string Module { get; init; } = "";
    public string Title { get; init; } = "";
    public string Category { get; init; } = "";
    public string Area { get; init; } = "";
    public int? AssetId { get; init; }
    public string? Asset { get; init; }
    public int? RoomId { get; init; }
    public string? Room { get; init; }
    public bool EveryRoom { get; init; }
    public string Frequency { get; init; } = "";
    public int Interval { get; init; }
    public DateOnly NextOn { get; init; }
    public DateOnly? LastOn { get; init; }
    public DateOnly? EndsOn { get; init; }
    public int LeadDays { get; init; }
    public int DueHour { get; init; }
    public string Priority { get; init; } = "";
    public int? AssigneeUserId { get; init; }
    public string? Assignee { get; init; }
    public int? VendorId { get; init; }
    public string ChecklistJson { get; init; } = "[]";
    public decimal EstimatedCost { get; init; }
    public bool RequiresPhoto { get; init; }
    public bool RequiresApproval { get; init; }
    public bool ProfessionalOnly { get; init; }
    public bool IsActive { get; init; }
}
public sealed record WorkAssignment([Required] int[] Ids, int? UserId);
public sealed record WorkPlan([Required] string Priority, DateOnly DueOn, int DueHour = 18, string[]? Checklist = null, bool RequiresPhoto = false, bool RequiresApproval = false, decimal EstimatedCost = 0);
public sealed record CheckTick(int Index, bool Done = true);
public sealed record ScheduleRequest([Required] string Module, int PropertyId, [Required, MaxLength(150)] string Title, DateOnly NextOn, [Required] string Frequency, [Range(1, 12)] int Interval = 1, [MaxLength(60)] string? Category = null, [MaxLength(30)] string? Area = null, int? AssetId = null, int? RoomId = null, bool EveryRoom = false,
    DateOnly? EndsOn = null, [Range(0, 60)] int LeadDays = 0, [Range(0, 23)] int DueHour = 18, string Priority = "Medium", int? AssigneeUserId = null, int? VendorId = null, string[]? Checklist = null, decimal EstimatedCost = 0, bool RequiresPhoto = false, bool RequiresApproval = false, bool ProfessionalOnly = false);
public sealed record ServiceRating([Range(1, 5)] int Stars, [MaxLength(500)] string? Comment = null);
