using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Modules.Billing;
using NestStay.Api.Modules.Bookings;
using NestStay.Api.Modules.Residents;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Operations;

public sealed class RecordService(NestStayDbContext db, ITenantContext tenant, MaintenanceService maintenance, BookingService bookings, MoveService moves, BookService books, WorkService work, LaundryService laundry, GateService gate, AuditScope audit)
{
    bool IsOwner => StaffPermissions.IsOwner(tenant.Role);

    void RequireRead(string module) { if (!StaffPermissions.CanReadModule(tenant.Role, module)) throw ApiException.Forbidden(); }
    void RequireManage(string module) { if (!StaffPermissions.CanManageModule(tenant.Role, module)) throw ApiException.Forbidden(); }

    public IReadOnlyDictionary<string, ModuleSpec> Catalog() =>
        RecordCatalog.Modules.Where(x => StaffPermissions.CanReadModule(tenant.Role, x.Key)).ToDictionary(x => x.Key, x => x.Value);

    IQueryable<OperationalRecord> Visible(string module)
    {
        var source = db.Records.AsNoTracking().Where(x => x.Module == module);
        if (module == "tasks") source = WorkService.Visible(db, tenant, source);
        // Staff who cannot manage notices see only published ones.
        return module == "notices" && !StaffPermissions.CanManageModule(tenant.Role, "notices") ? source.Where(x => x.Status == "Published") : source;
    }

    public async Task<IActionResult> List(string module, ListQuery query, CancellationToken cancellationToken)
    {
        RequireRead(module);
        var source = Visible(module);
        if (query.PropertyId is { } property) source = source.Where(x => x.PropertyId == property);
        if (query.ResidentId is { } resident) source = source.Where(x => x.ResidentId == resident);
        if (query.Status is { Length: > 0 } status)
            source = status switch
            {
                // Every complaint still needing work.
                "Unresolved" => source.Where(x => !MaintenanceService.Done.Contains(x.Status)),
                "Escalated" => source.Where(x => !MaintenanceService.Done.Contains(x.Status) && db.MaintenanceTickets.Any(t => t.RecordId == x.Id && t.EscalatedAt != null)),
                _ => source.Where(x => x.Status == status)
            };
        else if (query.Page != null) source = source.Where(x => x.Status != "Archived");
        if (query.From is { } from) source = source.Where(x => x.RecordDate >= from);
        if (query.To is { } to) source = source.Where(x => x.RecordDate <= to);
        if (query.Term is { } term)
            source = source.Where(x => x.SearchText.Contains(term) || db.Residents.Any(r => r.Id == x.ResidentId && r.Name.ToLower().Contains(term)) || db.Properties.Any(p => p.Id == x.PropertyId && p.Name.ToLower().Contains(term)));
        var ordered = query.Sort switch
        {
            "status" => source.By(x => x.Status, query.Descending).ThenByDescending(x => x.Id),
            "date" or "recordDate" => source.By(x => x.RecordDate, query.Descending).ThenByDescending(x => x.Id),
            "property" => source.By(x => db.Properties.Where(p => p.Id == x.PropertyId).Select(p => p.Name).FirstOrDefault(), query.Descending).ThenByDescending(x => x.Id),
            "createdAt" => source.By(x => x.Id, query.Descending),
            _ => source.OrderByDescending(x => x.Id)
        };
        var rows = ordered.Select(x => new RecordSource
        {
            Id = x.Id, TenantId = x.TenantId, CreatedAt = x.CreatedAt, PropertyId = x.PropertyId, Module = x.Module, ResidentId = x.ResidentId, DataJson = x.DataJson, Status = x.Status, RecordDate = x.RecordDate,
            Resident = db.Residents.Where(r => r.Id == x.ResidentId).Select(r => r.Name).FirstOrDefault(), Property = db.Properties.Where(p => p.Id == x.PropertyId).Select(p => p.Name).FirstOrDefault()
        });
        var writable = StaffPermissions.CanManageModule(tenant.Role, module);
        if (string.Equals(query.Format, "csv", StringComparison.OrdinalIgnoreCase)) return Export(module, await rows.Take(Paging.ExportLimit).ToListAsync(cancellationToken));
        if (query.Page == null && query.PageSize == null)
            return new OkObjectResult((await rows.Take(Paging.UnpagedLimit).ToListAsync(cancellationToken)).Select(x => View(x, writable)));
        var page = await rows.ToPage(query, cancellationToken);
        var views = page.Items.Select(x => View(x, writable)).ToList();
        if (module == "transfers") views = await NameRooms(views, cancellationToken);
        return new OkObjectResult(new Paged<RecordView>(page.Page, page.PageSize, page.Total, views));
    }

    // A transfer stores the room's id. People need its name.
    async Task<List<RecordView>> NameRooms(List<RecordView> views, CancellationToken cancellationToken)
    {
        static int Room(RecordView v) => int.TryParse(v.Data.GetValueOrDefault("roomId"), out var id) ? id : 0;
        var ids = views.Select(Room).Distinct().ToList();
        var names = await db.Rooms.Where(r => ids.Contains(r.Id)).Select(r => new { r.Id, Name = r.Property!.Name + " · " + r.Number }).ToDictionaryAsync(r => r.Id, r => r.Name, cancellationToken);
        return views.Select(v => v with { Data = new Dictionary<string, string>(v.Data) { ["room"] = names.GetValueOrDefault(Room(v), "Unknown room") } }).ToList();
    }

    static FileContentResult Export(string module, List<RecordSource> rows)
    {
        var fields = RecordCatalog.Modules.TryGetValue(module, out var spec) ? spec.Fields : [];
        return Csv.File(module, ["Id", "Property", "Resident", .. fields.Select(f => char.ToUpperInvariant(f[0]) + f[1..]), "Status", "RecordDate"], rows.Select(x =>
        {
            var data = Read(x.DataJson);
            return new object?[] { x.Id, x.Property, x.Resident }.Concat(fields.Select(f => (object?)data.GetValueOrDefault(f))).Concat([x.Status, x.RecordDate]);
        }));
    }

    public async Task<object> Get(string module, int id)
    {
        RequireRead(module);
        var record = await Visible(module).SingleOrDefaultAsync(x => x.Id == id) ?? throw ApiException.NotFound("Record not found.");
        return View(await Describe(record), StaffPermissions.CanManageModule(tenant.Role, module));
    }

    async Task<RecordSource> Describe(OperationalRecord x) => new()
    {
        Id = x.Id, TenantId = x.TenantId, CreatedAt = x.CreatedAt, PropertyId = x.PropertyId, Module = x.Module, ResidentId = x.ResidentId, DataJson = x.DataJson, Status = x.Status, RecordDate = x.RecordDate,
        Resident = await db.Residents.Where(r => r.Id == x.ResidentId).Select(r => r.Name).FirstOrDefaultAsync(), Property = await db.Properties.Where(p => p.Id == x.PropertyId).Select(p => p.Name).FirstOrDefaultAsync()
    };

    RecordView View(RecordSource x, bool writable)
    {
        var data = Read(x.DataJson);
        // Photos sent before file storage existed are embedded in the record. They are large, so lists leave them out.
        var embedded = data.Remove("attachment");
        data.Remove("attachmentType");
        data.Remove("attachmentName");
        return new RecordView(x.Id, x.TenantId, x.CreatedAt, x.PropertyId, x.Property, x.Module, x.ResidentId, x.Resident, embedded ? JsonSerializer.Serialize(data) : x.DataJson, data, x.Status, x.RecordDate,
            writable ? RecordCatalog.Next(x.Module, x.Status).Where(s => (x.Module != "complaints" || s != "Assigned" || data.ContainsKey("assignee")) && (x.Module != "expenses" || s != "Recorded" || IsOwner)).ToArray() : [],
            writable && RecordCatalog.CanEdit(x.Module, x.Status), writable && RecordCatalog.CanArchive(x.Module, x.Status), embedded);
    }

    public async Task<object> Save(string module, RecordRequest input, int? id)
    {
        RequireManage(module);
        if (!RecordCatalog.Modules.TryGetValue(module, out var spec)) throw ApiException.NotFound("Unknown module.");
        var data = input.Data ?? throw ApiException.Invalid("Check required fields");
        var propertyId = input.PropertyId;
        var record = id == null ? null : await db.Records.SingleOrDefaultAsync(a => a.Module == module && a.Id == id) ?? throw ApiException.NotFound("Record not found.");
        // A record about someone who has since moved or left stays where it was.
        if (input.ResidentId != null && input.ResidentId == record?.ResidentId && propertyId == null) propertyId = record.PropertyId;
        else if (input.ResidentId is { } residentId)
        {
            var linked = await db.Residents.Where(x => x.Id == residentId && x.Status == "Active").Select(x => new { x.Room!.PropertyId }).SingleOrDefaultAsync();
            if (linked == null || propertyId.HasValue && propertyId != linked.PropertyId) throw ApiException.Invalid("Resident must belong to the selected property.");
            propertyId = linked.PropertyId;
        }
        else if (module == "vacating") throw ApiException.Invalid("Select active resident");
        if (propertyId is { } property && !await db.Properties.AnyAsync(p => p.Id == property && !p.IsArchived)) throw ApiException.Invalid("Choose an assigned active property.");
        if (propertyId == null && !IsOwner) throw ApiException.Invalid("Choose a property.");
        if (propertyId is { } chosen) await db.RequireModule(tenant, chosen, module);
        var date = Validate(module, spec, data);

        if (record != null)
        {
            if (!RecordCatalog.CanEdit(module, record.Status)) throw ApiException.Conflict("Historical record locked");
            // Editing the text of a legacy request must not discard its embedded attachment.
            var previous = Read(record.DataJson);
            foreach (var key in new[] { "attachment", "attachmentType", "attachmentName" })
                if (!data.ContainsKey(key) && previous.TryGetValue(key, out var value)) data[key] = value;
        }
        else db.Records.Add(record = new OperationalRecord { Module = module, Status = module == "visitors" ? "Checked in" : spec.Statuses[0] });
        (record.PropertyId, record.ResidentId, record.RecordDate, record.DataJson) = (propertyId, input.ResidentId, date, JsonSerializer.Serialize(data));
        await db.SaveChangesAsync();
        if (module == "complaints") await (id == null ? maintenance.Opened(record) : maintenance.Edited(record));
        if (module == "bookings") await bookings.Saved(record, id == null);
        if (BookService.Modules.Contains(module)) await books.Saved(record, data);
        if (WorkService.Kinds.Contains(module)) await (id == null ? work.Opened(record) : work.Edited(record));
        if (module == "visitors" && id == null) await gate.Arrived(record);
        audit.EntityId = record.Id;
        return View(await Describe(record), true);
    }

    static DateOnly Validate(string module, ModuleSpec spec, Dictionary<string, string> data)
    {
        // Blank optional fields mean "not given".
        foreach (var key in data.Where(p => string.IsNullOrWhiteSpace(p.Value) && RecordCatalog.IsOptional(module, p.Key)).Select(p => p.Key).ToList()) data.Remove(key);
        if (spec.Fields.FirstOrDefault(f => !data.TryGetValue(f, out var v) || string.IsNullOrWhiteSpace(v)) is { } missing) throw ApiException.Invalid($"Check required fields: {missing} is missing.");
        foreach (var (key, value) in data)
        {
            if (!spec.Fields.Contains(key) && !RecordCatalog.IsOptional(module, key)) throw ApiException.Invalid($"Check required fields: {key} is not used here.");
            if (value.Length > 500) throw ApiException.Invalid($"Use up to 500 characters for {key}.");
            if (key.EndsWith("Time") && !TimeOnly.TryParseExact(value, "HH:mm", out _)) throw ApiException.Invalid("Enter times as HH:mm.");
        }
        if (module is "complaints" or "servicing" or "tasks" && !WorkService.Priorities.Contains(data["priority"])) throw ApiException.Invalid("Choose Low, Medium, High or Emergency priority.");
        var date = Clock.Today;
        if (data.TryGetValue("date", out var rawDate) && !DateOnly.TryParseExact(rawDate, "yyyy-MM-dd", out date)) throw ApiException.Invalid("Invalid date");
        foreach (var key in new[] { "previous", "current", "rate", "quantity", "salary" }.Concat(module == "electricity" ? [] : ["amount"]))
            if (data.TryGetValue(key, out var raw) && (!Number(raw, out var n) || !Money.Valid(n) || key == "quantity" && (n < 1 || n % 1 != 0) || key == "amount" && n == 0)) throw ApiException.Invalid("Invalid " + key);
        if (module == "electricity")
        {
            Number(data["previous"], out var previous);
            Number(data["current"], out var current);
            Number(data["rate"], out var rate);
            if (current < previous) throw ApiException.Invalid("Meter reading decreased");
            // Always calculated here, whatever the client sent.
            data["units"] = (current - previous).ToString(CultureInfo.InvariantCulture);
            data["amount"] = decimal.Round((current - previous) * rate, 2).ToString(CultureInfo.InvariantCulture);
        }
        return date;
    }

    static bool Number(string text, out decimal value) => decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out value);

    public async Task<object> SetStatus(string module, int id, RecordUpdate input)
    {
        RequireManage(module);
        var record = await (module == "tasks" ? WorkService.Visible(db, tenant, db.Records) : db.Records).SingleOrDefaultAsync(a => a.Module == module && a.Id == id) ?? throw ApiException.NotFound("Record not found.");
        if (module == "transfers" && record.Status != "Requested") throw ApiException.Conflict("Transfer already reviewed or invalid decision");
        var next = RecordCatalog.Next(module, record.Status);
        if (!next.Contains(input.Status)) throw ApiException.Invalid(next.Length == 0 ? $"This record is {record.Status.ToLowerInvariant()} and cannot change." : $"Choose one of: {string.Join(", ", next)}.");
        if (module == "complaints" && input.Status == "Assigned" && !Read(record.DataJson).ContainsKey("assignee")) throw ApiException.Invalid("Edit and assign staff first");
        if (module == "transfers" && input.Status == "Approved") await moves.ApproveNow(record);
        else if (module == "transfers") await moves.EndTransfer(id, "Rejected", input.Note ?? "Not approved");
        if (BookService.Modules.Contains(module)) await books.Moving(record, input.Status);
        var from = record.Status;
        var to = WorkService.Kinds.Contains(module) ? await work.Moving(record, input.Status) : input.Status;
        if (module == "laundry") await laundry.Moving(record, to);
        if (module == "visitors") await gate.Moving(record, to);
        audit.Details = to;
        record.Status = to;
        await db.SaveChangesAsync();
        if (module == "bookings") await bookings.Moved(record, from, input.Note ?? "");
        if (module == "vacating") await moves.NoticeDecided(record, from, input.Note ?? "");
        if (module == "complaints") await maintenance.StatusChanged(record, input.Note);
        if (WorkService.Kinds.Contains(module)) await work.Moved(record, from, input.Note?.Trim() ?? "");
        if (module == "laundry") await laundry.Moved(record);
        if (module == "visitors") await gate.Moved(record, from, input.Note?.Trim() ?? "");
        return View(await Describe(record), true);
    }

    public async Task Archive(string module, int id)
    {
        RequireManage(module);
        var record = await db.Records.SingleOrDefaultAsync(x => x.Module == module && x.Id == id) ?? throw ApiException.NotFound("Record not found.");
        if (!RecordCatalog.CanArchive(module, record.Status)) throw ApiException.Conflict("Historical transaction retained");
        var from = record.Status;
        record.Status = "Archived";
        await db.SaveChangesAsync();
        if (module == "bookings") await bookings.Moved(record, from, "Archived");
        if (module == "vacating") await moves.NoticeDecided(record, from, "Archived");
    }

    public static Dictionary<string, string> Read(string json)
    {
        try
        {
            return JsonNode.Parse(json) is JsonObject data ? data.Where(p => p.Value != null).ToDictionary(p => p.Key, p => p.Value!.ToString()) : [];
        }
        catch (JsonException) { return []; }
    }
}

public sealed class RecordSource
{
    public int Id { get; init; }
    public int TenantId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public int? PropertyId { get; init; }
    public string? Property { get; init; }
    public string Module { get; init; } = "";
    public int? ResidentId { get; init; }
    public string? Resident { get; init; }
    public string DataJson { get; init; } = "{}";
    public string Status { get; init; } = "";
    public DateOnly RecordDate { get; init; }
}
public sealed record RecordView(int Id, int TenantId, DateTimeOffset CreatedAt, int? PropertyId, string? Property, string Module, int? ResidentId, string? Resident, string DataJson,
    IReadOnlyDictionary<string, string> Data, string Status, DateOnly RecordDate, string[] AllowedStatuses, bool Editable, bool Archivable, bool HasEmbeddedAttachment);
public sealed record RecordRequest(Dictionary<string, string>? Data, int? ResidentId, string? Status, DateOnly? RecordDate, int? PropertyId = null);
public sealed record RecordUpdate(string Status, string? Note = null);
