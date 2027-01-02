using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Files;
using NestStay.Api.Modules.Saas;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Operations;

public sealed record MaintenanceTargets(int High = 4, int Medium = 24, int Low = 72, int Emergency = 1)
{
    public int Hours(string priority) => priority switch { "Emergency" => Emergency, "High" => High, "Low" => Low, _ => Medium };
    public bool Valid => High is >= 1 and <= 720 && Medium is >= 1 and <= 720 && Low is >= 1 and <= 720 && Emergency is >= 1 and <= 720;
}

// Assignment, response targets, escalation and resolution for maintenance complaints.
public sealed class MaintenanceService(NestStayDbContext db, ITenantContext tenant, IConfiguration config, FileStore files, AuditScope audit, Crew crew, Notifier notify, CostService costs, EntitlementService entitlements)
{
    public const string AssignKey = "maintenance-assignment", EscalateKey = "maintenance-escalation";
    const int MaxPhotos = 5;
    // After this many days without an answer, a resolved request is closed.
    public const int CloseAfterDays = 7;
    public static readonly string[] Done = ["Resolved", "Closed", "Archived", "Completed"];
    public static readonly IReadOnlyDictionary<string, string[]> Categories = new Dictionary<string, string[]>
    {
        ["Electrical"] = ["Light", "Fan", "Switch or socket", "Power cut", "Other"], ["Plumbing"] = ["Leak", "Blocked drain", "Tap or shower", "Toilet", "No water", "Other"], ["Cooling"] = ["AC not cooling", "AC leaking", "Cooler", "Other"],
        ["Appliance"] = ["Geyser", "Water purifier", "Refrigerator", "Washing machine", "Other"], ["Furniture"] = ["Bed", "Mattress", "Cupboard", "Table or chair", "Door or lock", "Other"], ["Internet"] = ["No connection", "Slow", "Other"],
        ["Cleaning"] = ["Room", "Bathroom", "Common area", "Pests", "Other"], ["Safety"] = ["Fire safety", "Lift", "Security", "Other"], ["Other"] = ["Other"]
    };
    public const int MaxPhotoBytes = 5 * 1024 * 1024;

    void Log(int recordId, string kind, string note, bool isInternal = false) => db.MaintenanceEvents.Add(new MaintenanceEvent { IsInternal = isInternal, RecordId = recordId, Kind = kind, Note = note.Length > 500 ? note[..500] : note, UserId = tenant.UserId == 0 ? null : tenant.UserId });

    static string Priority(OperationalRecord record) => RecordService.Read(record.DataJson).GetValueOrDefault("priority", "Medium");

    async Task<MaintenanceTargets> Targets()
    {
        var json = await db.AutomationSettings.Where(x => x.Key == EscalateKey).Select(x => x.OptionsJson).FirstOrDefaultAsync();
        return ReadTargets(json);
    }

    public static MaintenanceTargets ReadTargets(string? json)
    {
        try { return json == null ? new() : JsonSerializer.Deserialize<MaintenanceTargets>(json, JsonSerializerOptions.Web) ?? new(); }
        catch (JsonException) { return new(); }
    }

    // Complaints raised before tickets existed get one the first time they are worked on.
    async Task<MaintenanceTicket> Ticket(OperationalRecord record)
    {
        var ticket = await db.MaintenanceTickets.SingleOrDefaultAsync(t => t.RecordId == record.Id);
        if (ticket != null) return ticket;
        ticket = new MaintenanceTicket { TenantId = record.TenantId, RecordId = record.Id, AssigneeName = RecordService.Read(record.DataJson).GetValueOrDefault("assignee", ""), DueAt = record.CreatedAt.AddHours((await Targets()).Hours(Priority(record))) };
        if (record.Status is "Resolved" or "Closed") ticket.ResolvedAt = record.CreatedAt;
        await Place(record, ticket);
        db.MaintenanceTickets.Add(ticket);
        return ticket;
    }

    // What the problem is about and where. A resident's request is about their own room unless it says otherwise.
    async Task Place(OperationalRecord record, MaintenanceTicket ticket)
    {
        var data = RecordService.Read(record.DataJson);
        (ticket.Category, ticket.Subcategory) = (Short(data.GetValueOrDefault("category", "")), Short(data.GetValueOrDefault("subcategory", "")));
        if (data.TryGetValue("roomId", out var given))
        {
            var room = int.TryParse(given, out var id) ? id : 0;
            if (!await db.Rooms.AnyAsync(r => r.Id == room && r.PropertyId == record.PropertyId)) throw ApiException.Invalid("Choose a room of this property.");
            (ticket.RoomId, ticket.Bed) = (room, null);
        }
        else if (record.ResidentId is { } resident && ticket.RoomId == null)
        {
            var home = await db.Residents.Where(r => r.Id == resident).Select(r => new { r.RoomId, r.Bed }).SingleOrDefaultAsync();
            (ticket.RoomId, ticket.Bed) = (home?.RoomId, home?.Bed);
        }
        if (data.TryGetValue("assetId", out var thing))
        {
            var asset = int.TryParse(thing, out var id) ? id : 0;
            if (!await db.Assets.AnyAsync(a => a.Id == asset && a.PropertyId == record.PropertyId && (a.Status != "Retired" || a.Id == ticket.AssetId))) throw ApiException.Invalid("Choose an asset of this property.");
            ticket.AssetId = asset;
        }
        else ticket.AssetId = null;
    }
    static string Short(string text) => text.Length > 60 ? text[..60] : text;

    public async Task Opened(OperationalRecord record)
    {
        var ticket = await Ticket(record);
        Log(record.Id, "Opened", $"{Priority(record)} priority");
        if (Priority(record) == "Emergency") await notify.ToStaff(record.PropertyId, ["Manager", "Warden", "MaintenanceStaff"], "maintenance", "Emergency", Title(record), "Maintenance");
        await db.SaveChangesAsync();
        if (await db.AutomationSettings.AnyAsync(x => x.Key == AssignKey && x.Enabled)) await AutoAssign(record, ticket);
    }

    public async Task Edited(OperationalRecord record)
    {
        var ticket = await Ticket(record);
        var name = RecordService.Read(record.DataJson).GetValueOrDefault("assignee", "");
        if (name != ticket.AssigneeName)
        {
            // Typed by hand, so it no longer refers to a staff account.
            (ticket.AssigneeName, ticket.AssigneeUserId, ticket.AssignedAt) = (name, null, name == "" ? null : DateTimeOffset.UtcNow);
            Log(record.Id, name == "" ? "Unassigned" : "Assigned", name);
        }
        await Place(record, ticket);
        if (ticket.ResolvedAt == null && ticket.EscalatedAt == null) ticket.DueAt = record.CreatedAt.AddHours((await Targets()).Hours(Priority(record)));
        await db.SaveChangesAsync();
    }

    static string Title(OperationalRecord record) => RecordService.Read(record.DataJson).GetValueOrDefault("subject", $"Request {record.Id}");

    public async Task StatusChanged(OperationalRecord record, string? note)
    {
        if (note?.Length > 500) throw ApiException.Invalid("Use up to 500 characters for the note.");
        var ticket = await Ticket(record);
        if (record.Status == "Resolved")
        {
            (ticket.ResolvedAt, ticket.ResolvedByUserId, ticket.ResolutionNote) = (DateTimeOffset.UtcNow, tenant.UserId == 0 ? null : tenant.UserId, note?.Trim() ?? "");
            await notify.ToResident(record.ResidentId, "maintenance", "Is your problem solved?", $"{Title(record)} was marked as resolved. Confirm it, or ask us to look again.", "Complaints");
            if (ticket.AssetId is { } asset) db.AssetEvents.Add(new AssetEvent { AssetId = asset, Kind = "Repair", Note = Title(record) + (ticket.ResolutionNote == "" ? "" : $": {ticket.ResolutionNote}"), Cost = await costs.Total("complaints", record.Id), RecordId = record.Id, UserId = ticket.ResolvedByUserId });
        }
        else if (record.Status == "Closed") { ticket.ClosedAt = DateTimeOffset.UtcNow; ticket.ResolvedAt ??= ticket.ClosedAt; }
        else if (record.Status == "Reopened")
        {
            // A reopened problem gets a fresh response target.
            (ticket.ResolvedAt, ticket.ResolvedByUserId, ticket.EscalatedAt, ticket.ClosedAt) = (null, null, null, null);
            ticket.ReopenedCount++;
            ticket.DueAt = DateTimeOffset.UtcNow.AddHours((await Targets()).Hours(Priority(record)));
        }
        if (record.Status == "Reopened" && ticket.AssigneeUserId is { } again) notify.To(again, "maintenance", "A request was reopened", Title(record), "My tasks");
        Log(record.Id, record.Status, note?.Trim() ?? "");
        await db.SaveChangesAsync();
    }

    // ---- The resident's answer ----

    public async Task Confirm(int recordId, int residentId, ServiceRating input)
    {
        var record = await Own(recordId, residentId);
        if (record.Status != "Resolved") throw ApiException.Conflict(record.Status == "Closed" ? "This request is already closed." : "This request is not resolved yet.");
        var ticket = await Ticket(record);
        (ticket.Rating, ticket.Feedback) = (input.Stars, input.Comment?.Trim() ?? "");
        record.Status = "Closed";
        await StatusChanged(record, NestStay.Api.Modules.Billing.RentRun.Short($"Confirmed by the resident, {input.Stars} of 5{(ticket.Feedback == "" ? "" : $". {ticket.Feedback}")}", 500));
    }

    public async Task Reopen(int recordId, int residentId, string reason)
    {
        var record = await Own(recordId, residentId);
        var closed = await db.MaintenanceTickets.Where(t => t.RecordId == recordId).Select(t => t.ClosedAt).SingleOrDefaultAsync();
        if (record.Status != "Resolved" && !(record.Status == "Closed" && closed > DateTimeOffset.UtcNow.AddDays(-CloseAfterDays))) throw ApiException.Conflict("Report this as a new problem.");
        record.Status = "Reopened";
        await StatusChanged(record, reason);
    }

    // Nobody objected, so the work counts as accepted. There is no rating.
    public async Task<int> CloseSilent(CancellationToken cancellationToken)
    {
        var before = DateTimeOffset.UtcNow.AddDays(-CloseAfterDays);
        var waiting = await (from r in db.Records join t in db.MaintenanceTickets on r.Id equals t.RecordId where r.Module == "complaints" && r.Status == "Resolved" && t.ResolvedAt < before orderby r.Id select r).Take(500).ToListAsync(cancellationToken);
        foreach (var record in waiting) { record.Status = "Closed"; await StatusChanged(record, $"No answer for {CloseAfterDays} days"); }
        return waiting.Count;
    }

    public async Task<object> Note(int recordId, MaintenanceNote input)
    {
        await Find(recordId, manage: true);
        Log(recordId, "Note", input.Text.Trim(), !input.ShowResident);
        await db.SaveChangesAsync();
        return await Detail(recordId);
    }

    // What the resident may see of their own request.
    public async Task<object> ForResident(int recordId, int residentId)
    {
        var record = await Own(recordId, residentId);
        var t = await db.MaintenanceTickets.AsNoTracking().SingleOrDefaultAsync(x => x.RecordId == recordId);
        return new
        {
            record.Id, record.Status, t?.AssigneeName, t?.DueAt, t?.ResolvedAt, t?.ResolutionNote, t?.Rating, photos = await Photos(recordId), canReopen = record.Status == "Resolved" || record.Status == "Closed" && t?.ClosedAt > DateTimeOffset.UtcNow.AddDays(-CloseAfterDays),
            events = await db.MaintenanceEvents.AsNoTracking().Where(e => e.RecordId == recordId && !e.IsInternal).OrderBy(e => e.Id).Select(e => new { e.Id, e.Kind, e.Note, e.CreatedAt }).ToListAsync()
        };
    }

    // ---- Who does it ----

    IQueryable<AppUser> Workers(int? propertyId) => crew.At(propertyId, Crew.Roles["complaints"]);

    // Used by the task center, which has already checked who is asking and who can be chosen.
    public async Task Hand(OperationalRecord record, AppUser? worker)
    {
        if (worker != null) { await Apply(record, await Ticket(record), worker, "Assigned"); return; }
        var ticket = await Ticket(record);
        (ticket.AssigneeUserId, ticket.AssigneeName, ticket.AssignedAt) = (null, "", null);
        var data = RecordService.Read(record.DataJson);
        data.Remove("assignee");
        record.DataJson = JsonSerializer.Serialize(data);
        if (record.Status == "Assigned") record.Status = "Open";
        Log(record.Id, "Unassigned", "");
        await db.SaveChangesAsync();
    }

    public async Task<object> Assignees(int recordId)
    {
        var record = await Find(recordId, manage: false);
        return await Workers(record.PropertyId).OrderBy(u => u.Name).Select(u => new { u.Id, u.Name, u.Role }).ToListAsync();
    }

    public async Task<object> Assign(int recordId, int userId)
    {
        var record = await Find(recordId, manage: true);
        if (Done.Contains(record.Status)) throw ApiException.Conflict("Reopen this request before assigning it.");
        var worker = await Workers(record.PropertyId).SingleOrDefaultAsync(u => u.Id == userId) ?? throw ApiException.Invalid("Choose a staff member who works at this property.");
        await Apply(record, await Ticket(record), worker, "Assigned");
        audit.Details = $"Assigned to user {userId}";
        return await Detail(recordId);
    }

    async Task Apply(OperationalRecord record, MaintenanceTicket ticket, AppUser worker, string kind)
    {
        (ticket.AssigneeUserId, ticket.AssigneeName, ticket.AssignedAt) = (worker.Id, worker.Name, DateTimeOffset.UtcNow);
        var data = RecordService.Read(record.DataJson);
        data["assignee"] = worker.Name;
        record.DataJson = JsonSerializer.Serialize(data);
        if (record.Status is "Open" or "Reopened") record.Status = "Assigned";
        Log(record.Id, kind, worker.Name);
        if (worker.Id != tenant.UserId) notify.To(worker.Id, "maintenance", $"{Priority(record)} priority request", $"{Title(record)}, due {ticket.DueAt.ToOffset(TimeSpan.FromMinutes(330)):dd MMM HH:mm}", "My tasks");
        await db.SaveChangesAsync();
    }

    // Gives the request to somebody at the property who is working today, knows this kind of problem and has the least to do.
    async Task<bool> AutoAssign(OperationalRecord record, MaintenanceTicket ticket)
    {
        if (record.PropertyId == null || ticket.AssigneeName != "" || record.Status is not ("Open" or "Reopened")) return false;
        var worker = await crew.Pick(record.PropertyId, "MaintenanceStaff", ticket.Category, Clock.Today);
        if (worker == null) return false;
        await Apply(record, ticket, worker, "Assigned automatically");
        return true;
    }

    public async Task<int> AssignWaiting(CancellationToken cancellationToken)
    {
        var assigned = 0;
        foreach (var record in await db.Records.Where(r => r.Module == "complaints" && (r.Status == "Open" || r.Status == "Reopened")).OrderBy(r => r.Id).Take(200).ToListAsync(cancellationToken))
            if (await AutoAssign(record, await Ticket(record))) assigned++;
        return assigned;
    }

    // Marks each late request once. Returns their titles for the owner's notification.
    public async Task<List<string>> EscalateLate(CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var open = await db.Records.Where(r => r.Module == "complaints" && !Done.Contains(r.Status)).OrderBy(r => r.Id).ToListAsync(cancellationToken);
        var late = new List<string>();
        foreach (var record in open)
        {
            var ticket = await Ticket(record);
            if (ticket.EscalatedAt != null || ticket.DueAt > now) continue;
            ticket.EscalatedAt = now;
            Log(record.Id, "Escalated", ticket.AssigneeName == "" ? "Unassigned past its target time" : $"{ticket.AssigneeName} is past the target time");
            late.Add(Title(record));
            await notify.ToStaff(record.PropertyId, ["Manager"], "maintenance", "Maintenance is running late", $"{Title(record)}, {(ticket.AssigneeName == "" ? "not assigned" : $"with {ticket.AssigneeName}")}", "Maintenance");
        }
        await db.SaveChangesAsync(cancellationToken);
        return late;
    }

    async Task<OperationalRecord> Find(int recordId, bool manage)
    {
        if (!(manage ? StaffPermissions.CanManageModule(tenant.Role, "complaints") : StaffPermissions.CanReadModule(tenant.Role, "complaints"))) throw ApiException.Forbidden();
        return await db.Records.SingleOrDefaultAsync(r => r.Id == recordId && r.Module == "complaints") ?? throw ApiException.NotFound("Maintenance request not found.");
    }

    public async Task<object> Detail(int recordId)
    {
        var record = await Find(recordId, manage: false);
        var ticket = await db.MaintenanceTickets.AsNoTracking().SingleOrDefaultAsync(t => t.RecordId == recordId);
        var data = RecordService.Read(record.DataJson);
        var events = await (from e in db.MaintenanceEvents
                            join u in db.Users on new { e.TenantId, Id = e.UserId } equals new { u.TenantId, Id = (int?)u.Id } into people
                            from u in people.DefaultIfEmpty()
                            where e.RecordId == recordId
                            orderby e.Id
                            select new { e.Id, e.Kind, e.Note, e.IsInternal, e.CreatedAt, author = u == null ? "Automation" : u.Name }).ToListAsync();
        return new
        {
            recordId, record.Status, subject = data.GetValueOrDefault("subject"), priority = data.GetValueOrDefault("priority"), details = data.GetValueOrDefault("details"), category = data.GetValueOrDefault("category"),
            assignee = data.GetValueOrDefault("assignee"), ticket?.AssigneeUserId, ticket?.AssignedAt, ticket?.DueAt, ticket?.EscalatedAt, ticket?.ResolvedAt, ticket?.ResolutionNote, reopenedCount = ticket?.ReopenedCount ?? 0, subcategory = data.GetValueOrDefault("subcategory"), record.PropertyId, resident = await db.Residents.Where(r => r.Id == record.ResidentId).Select(r => r.Name).SingleOrDefaultAsync(), room = await db.Rooms.Where(r => r.Id == (ticket == null ? null : ticket.RoomId)).Select(r => r.Number).SingleOrDefaultAsync(), ticket?.Bed,
            asset = await db.Assets.Where(a => a.Id == (ticket == null ? null : ticket.AssetId)).Select(a => new { a.Id, a.Code, a.Name }).SingleOrDefaultAsync(), ticket?.ClosedAt, ticket?.Rating, ticket?.Feedback, costs = await costs.List("complaints", recordId),
            record.CreatedAt, events, photos = await Photos(recordId), hasEmbeddedAttachment = data.ContainsKey("attachment"), allowedStatuses = RecordCatalog.Next("complaints", record.Status)
        };
    }

    // ---- Photos. Every path below first resolves the request the photo belongs to. ----

    async Task<OperationalRecord> Own(int recordId, int residentId) =>
        await db.Records.SingleOrDefaultAsync(r => r.Id == recordId && r.Module == "complaints" && r.ResidentId == residentId) ?? throw ApiException.NotFound("Maintenance request not found.");

    // residentId is set when a resident is asking, and limits them to their own requests.
    Task<OperationalRecord> Owner(int recordId, int? residentId, bool manage) => residentId is { } id ? Own(recordId, id) : Find(recordId, manage);

    async Task<List<PhotoInfo>> Photos(int recordId) => await db.Attachments.AsNoTracking().Where(a => a.OwnerType == "maintenance" && a.OwnerId == recordId).OrderBy(a => a.Id)
        .Select(a => new PhotoInfo(a.Id, a.FileName, a.ContentType, a.SizeBytes, a.CreatedAt, a.Stage)).ToListAsync();

    public async Task<List<PhotoInfo>> ListPhotos(int recordId, int? residentId)
    {
        await Owner(recordId, residentId, manage: false);
        return await Photos(recordId);
    }

    public async Task<PhotoInfo> AddPhoto(int recordId, int? residentId, IFormFile? file, CancellationToken cancellationToken, string? stage = null)
    {
        if (stage is not (null or "" or "Before" or "After")) throw ApiException.Invalid("Choose before or after.");
        var record = await Owner(recordId, residentId, manage: true);
        if (record.Status is "Archived") throw ApiException.Conflict("This request is archived.");
        if (file == null || file.Length == 0 || file.Length > MaxPhotoBytes) throw ApiException.Invalid("Choose a JPG or PNG photo up to 5 MB.");
        using var stream = new MemoryStream();
        await file.CopyToAsync(stream, cancellationToken);
        return await Attach(record, file.FileName, file.ContentType, stream.ToArray(), pdfAllowed: false, cancellationToken, residentId != null ? "Before" : stage ?? "");
    }

    public async Task<PhotoInfo> Attach(OperationalRecord record, string name, string type, byte[] bytes, bool pdfAllowed, CancellationToken cancellationToken, string stage = "")
    {
        if (type is not ("image/jpeg" or "image/png") && !(pdfAllowed && type == "application/pdf") || !FileRules.Matches(type, bytes))
            throw ApiException.Invalid(pdfAllowed ? "Invalid attachment format or size." : "Choose a JPG or PNG photo up to 5 MB.");
        var (key, inline) = await files.Save(record.TenantId, "maintenance", bytes, type, cancellationToken);
        await using var transaction = db.Database.CurrentTransaction == null ? await db.BeginExclusive(record.TenantId, cancellationToken) : null;
        if (await db.Attachments.CountAsync(a => a.OwnerType == "maintenance" && a.OwnerId == record.Id && a.Stage == stage, cancellationToken) >= MaxPhotos) { await files.Discard(key); throw ApiException.Conflict($"A request can have up to {MaxPhotos} {(stage == "" ? "" : stage.ToLowerInvariant() + " ")}photos."); }
        var tenantUsage = await db.Attachments.Where(a => a.OwnerType == "maintenance").SumAsync(a => (long?)a.SizeBytes, cancellationToken) ?? 0;
        var residentUsage = tenant.Role == "Resident" && record.ResidentId is { } residentId
            ? await (from a in db.Attachments join r in db.Records on a.OwnerId equals r.Id where a.OwnerType == "maintenance" && r.ResidentId == residentId select (long?)a.SizeBytes).SumAsync(cancellationToken) ?? 0
            : 0;
        long ceiling;
        try { ceiling = await entitlements.RequireStorage(bytes.Length, config.GetValue<long?>("Maintenance:TenantQuotaBytes"), 500L * 1024 * 1024, cancellationToken); }
        catch { await files.Discard(key); throw; }
        if (tenantUsage + bytes.Length > ceiling) { await files.Discard(key); throw ApiException.Conflict("Maintenance photo storage quota exceeded."); }
        if (tenant.Role == "Resident" && residentUsage + bytes.Length > (config.GetValue<long?>("Maintenance:ResidentQuotaBytes") ?? 50L * 1024 * 1024)) { await files.Discard(key); throw ApiException.Conflict("Resident maintenance photo quota exceeded."); }
        var attachment = new Attachment
        {
            OwnerType = "maintenance", OwnerId = record.Id, FileName = FileRules.SafeName(name, type), ContentType = type, SizeBytes = bytes.Length, StorageKey = key, Content = inline, UploadedByUserId = tenant.UserId, Stage = stage
        };
        db.Attachments.Add(attachment);
        Log(record.Id, "Photo added", attachment.FileName);
        try { await db.SaveChangesAsync(cancellationToken); if (transaction != null) await transaction.CommitAsync(cancellationToken); }
        catch { await files.Discard(key); throw; }
        return new PhotoInfo(attachment.Id, attachment.FileName, attachment.ContentType, attachment.SizeBytes, attachment.CreatedAt, attachment.Stage);
    }

    public async Task<(byte[] Content, string Type, string Name)> ReadPhoto(int recordId, int photoId, int? residentId, CancellationToken cancellationToken)
    {
        await Owner(recordId, residentId, manage: false);
        var photo = await db.Attachments.AsNoTracking().SingleOrDefaultAsync(a => a.Id == photoId && a.OwnerType == "maintenance" && a.OwnerId == recordId, cancellationToken) ?? throw ApiException.NotFound("Photo not found.");
        return (await files.Read(photo.StorageKey, photo.Content, cancellationToken), photo.ContentType, photo.FileName);
    }

    // Files embedded in older records. The type is checked again because it came from the client.
    public async Task<(byte[] Content, string Type, string Name)> ReadEmbedded(int recordId, int? residentId)
    {
        var data = RecordService.Read((await Owner(recordId, residentId, manage: false)).DataJson);
        var type = data.GetValueOrDefault("attachmentType", "");
        byte[] bytes;
        try { bytes = Convert.FromBase64String(data.GetValueOrDefault("attachment", "")); }
        catch (FormatException) { throw ApiException.NotFound("Attachment not found."); }
        if (!FileRules.Matches(type, bytes)) throw ApiException.NotFound("Attachment not found.");
        return (bytes, type, FileRules.SafeName(data.GetValueOrDefault("attachmentName", "attachment"), type));
    }
}
public sealed record PhotoInfo(int Id, string FileName, string ContentType, long SizeBytes, DateTimeOffset CreatedAt, string Stage = "");
public sealed record MaintenanceNote([System.ComponentModel.DataAnnotations.Required, System.ComponentModel.DataAnnotations.MaxLength(500)] string Text, bool ShowResident = false);
