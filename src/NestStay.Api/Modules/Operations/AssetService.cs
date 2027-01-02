using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Modules.Billing;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Operations;

public sealed record InspectionItem([Required, MaxLength(100)] string Item, [Required, MaxLength(12)] string Condition, [MaxLength(200)] string? Note = null, decimal Charge = 0, int? AssetId = null);

// What the property owns, where it is, and everything that happened to it. Assets are retired, never deleted.
public sealed class AssetService(NestStayDbContext db, ITenantContext tenant, CostService costs, FinanceFiles files, AuditScope audit)
{
    public static readonly string[] Categories = ["Air conditioner", "Water purifier", "Geyser", "Refrigerator", "Washing machine", "Electrical equipment", "Plumbing", "Lift", "Fire safety", "Furniture", "Appliance", "Other"];
    public static readonly string[] Conditions = ["New", "Good", "Fair", "Poor", "Damaged"];
    public const int WarningDays = 30;
    int? User => tenant.UserId == 0 ? null : tenant.UserId;

    void Log(int asset, string kind, string note, decimal cost = 0, int? record = null) => db.AssetEvents.Add(new AssetEvent { AssetId = asset, Kind = kind, Note = RentRun.Short(note, 500), Cost = cost, RecordId = record, UserId = User });
    async Task<Asset> Find(int id) => await db.Assets.SingleOrDefaultAsync(a => a.Id == id) ?? throw ApiException.NotFound("Asset not found.");
    async Task<Asset> Active(int id) { var a = await Find(id); return a.Status == "Retired" ? throw ApiException.Conflict("This asset is retired. Its history is kept as it is.") : a; }

    public IQueryable<AssetRow> Rows(ListQuery query, string? category, int? roomId)
    {
        var limit = Clock.Today.AddDays(WarningDays);
        var rows = db.Assets.AsNoTracking();
        if (query.PropertyId is { } property) rows = rows.Where(a => a.PropertyId == property);
        if (roomId is { } room) rows = rows.Where(a => a.RoomId == room);
        if (!string.IsNullOrEmpty(category)) rows = rows.Where(a => a.Category == category);
        rows = query.Status switch
        {
            null or "" => rows.Where(a => a.Status != "Retired"), "All" => rows, "Needs attention" => rows.Where(a => a.Status != "Retired" && (a.Condition == "Poor" || a.Condition == "Damaged" || a.Status == "Under repair")),
            "Ending" => rows.Where(a => a.Status != "Retired" && (a.WarrantyUntil <= limit && a.WarrantyUntil >= Clock.Today || a.AmcUntil <= limit && a.AmcUntil >= Clock.Today)), "Warranty ending" => rows.Where(a => a.Status != "Retired" && a.WarrantyUntil <= limit && a.WarrantyUntil >= Clock.Today), "AMC ending" => rows.Where(a => a.Status != "Retired" && a.AmcUntil <= limit), var status => rows.Where(a => a.Status == status)
        };
        if (query.Term is { } term) rows = rows.Where(a => a.Name.ToLower().Contains(term) || a.Code.ToLower().Contains(term) || a.SerialNumber.ToLower().Contains(term));
        var view = rows.Select(a => new AssetRow
        {
            Id = a.Id, Code = a.Code, Name = a.Name, Category = a.Category, PropertyId = a.PropertyId, Property = db.Properties.Where(p => p.Id == a.PropertyId).Select(p => p.Name).FirstOrDefault(), RoomId = a.RoomId, Room = db.Rooms.Where(r => r.Id == a.RoomId).Select(r => r.Number).FirstOrDefault(), Condition = a.Condition, Status = a.Status, SerialNumber = a.SerialNumber, Supplier = a.Supplier, PurchasedOn = a.PurchasedOn, Cost = a.Cost,
            WarrantyUntil = a.WarrantyUntil, AmcUntil = a.AmcUntil, AmcVendorId = a.AmcVendorId, Notes = a.Notes, OpenRequests = db.MaintenanceTickets.Count(t => t.AssetId == a.Id && t.ResolvedAt == null), NextService = db.WorkSchedules.Where(s => s.AssetId == a.Id && s.IsActive).Min(s => (DateOnly?)s.NextOn), PhotoId = db.Attachments.Where(f => f.OwnerType == "asset" && f.OwnerId == a.Id && f.ContentType != "application/pdf").Min(f => (int?)f.Id)
        });
        return query.Sort switch { "name" => view.By(a => a.Name, query.Descending).ThenBy(a => a.Id), "category" => view.By(a => a.Category, query.Descending).ThenBy(a => a.Id), "cost" => view.By(a => a.Cost, query.Descending).ThenBy(a => a.Id), "warrantyUntil" => view.By(a => a.WarrantyUntil, query.Descending).ThenBy(a => a.Id), _ => view.OrderByDescending(a => a.Id) };
    }

    public async Task<object> Get(int id)
    {
        var asset = await Rows(new ListQuery { Status = "All" }, null, null).SingleOrDefaultAsync(a => a.Id == id) ?? throw ApiException.NotFound("Asset not found.");
        var events = await db.AssetEvents.AsNoTracking().Where(e => e.AssetId == id).OrderByDescending(e => e.Id).Take(200).Select(e => new { e.Id, e.Kind, e.Note, e.Cost, e.RecordId, e.CreatedAt, By = db.Users.Where(u => u.Id == e.UserId && u.TenantId == e.TenantId).Select(u => u.Name).FirstOrDefault() }).ToListAsync();
        var requests = (await (from t in db.MaintenanceTickets join r in db.Records on t.RecordId equals r.Id where t.AssetId == id orderby r.Id descending select new { r.Id, r.Status, r.DataJson, r.CreatedAt, t.ResolvedAt }).Take(50).ToListAsync()).Select(r => new { r.Id, r.Status, subject = RecordService.Read(r.DataJson).GetValueOrDefault("subject"), r.CreatedAt, r.ResolvedAt });
        return new
        {
            asset, events, requests, files = await files.List(FinanceFiles.Asset, id, default), schedules = await db.WorkSchedules.Where(s => s.AssetId == id).OrderBy(s => s.NextOn).Select(s => new { s.Id, s.Title, s.Frequency, s.NextOn, s.LastOn, s.IsActive, s.ProfessionalOnly }).ToListAsync(),
            spent = await Spent(id)
        };
    }

    // Repairs and services of this asset that became expenses.
    async Task<decimal> Spent(int id)
    {
        var work = db.MaintenanceTickets.Where(t => t.AssetId == id).Select(t => t.RecordId).Union(db.WorkItems.Where(w => w.AssetId == id).Select(w => w.RecordId));
        var bills = db.VendorBills.Where(b => db.WorkOrders.Any(w => w.Id == b.WorkOrderId && w.AssetId == id)).Select(b => b.Id);
        return await db.BookEntries.Where(b => db.Records.Any(r => r.Id == b.RecordId && r.Status == "Recorded") && ((b.Source == "complaints" || b.Source == "servicing") && work.Contains(b.SourceId!.Value) || b.Source == "vendorbill" && bills.Contains(b.SourceId!.Value) || b.Source == "asset" && b.SourceId == id)).SumAsync(b => (decimal?)b.Amount) ?? 0m;
    }

    public async Task<object> ByCode(string code)
    {
        var wanted = code.Trim().ToUpperInvariant();
        return await db.Assets.Where(a => a.Code == wanted).Select(a => new { a.Id, a.Code, a.Name }).SingleOrDefaultAsync() ?? throw ApiException.NotFound("No asset has this label.");
    }

    // "Air conditioner" becomes AC-0001, and "Lift" LIF-0001.
    async Task<string> NextCode(string category)
    {
        var words = category.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var prefix = (words.Length > 1 ? string.Concat(words.Select(w => w[0])) : category[..Math.Min(3, category.Length)]).ToUpperInvariant() + "-";
        var used = await db.Assets.IgnoreQueryFilters().Where(a => a.TenantId == tenant.TenantId && a.Code.StartsWith(prefix)).Select(a => a.Code).ToListAsync();
        return prefix + (used.Select(c => int.TryParse(c[prefix.Length..], out var n) ? n : 0).DefaultIfEmpty().Max() + 1).ToString("0000");
    }

    async Task Place(int propertyId, int? roomId)
    {
        if (!await db.Properties.AnyAsync(p => p.Id == propertyId && !p.IsArchived)) throw ApiException.Invalid("Choose an assigned active property.");
        if (roomId is { } room && !await db.Rooms.AnyAsync(r => r.Id == room && r.PropertyId == propertyId && !r.IsArchived)) throw ApiException.Invalid("Choose a room of this property.");
    }

    public async Task<object> Save(AssetRequest input, int? id)
    {
        if (!Conditions.Contains(input.Condition)) throw ApiException.Invalid("Choose New, Good, Fair, Poor or Damaged.");
        if (!Money.Valid(input.Cost)) throw ApiException.Invalid("Enter an amount with up to two decimal places.");
        if (input.PurchasedOn > Clock.Today || input.WarrantyUntil < input.PurchasedOn) throw ApiException.Invalid("Check the purchase and warranty dates.");
        if (input.AmcVendorId is { } vendor && !await db.Records.IgnoreQueryFilters().AnyAsync(r => r.Id == vendor && r.TenantId == tenant.TenantId && r.Module == "vendors")) throw ApiException.Invalid("Choose a vendor.");
        Asset asset;
        if (id is { } existing)
        {
            asset = await Active(existing);
            if (asset.PropertyId != input.PropertyId || asset.RoomId != input.RoomId) throw ApiException.Invalid("Use Move to change where an asset is.");
            if (asset.Condition != input.Condition) Log(asset.Id, "Condition", $"{asset.Condition} to {input.Condition}");
        }
        else
        {
            await Place(input.PropertyId, input.RoomId);
            if (input.SourceRecordId is { } source)
            {
                var old = await db.Records.SingleOrDefaultAsync(r => r.Id == source && r.Module == "inventory" && r.PropertyId == input.PropertyId) ?? throw ApiException.NotFound("Register entry not found.");
                if (await db.Assets.AnyAsync(a => a.SourceRecordId == source)) throw ApiException.Conflict("This entry already has an asset.");
                old.Status = "Archived";
            }
            db.Assets.Add(asset = new Asset { PropertyId = input.PropertyId, RoomId = input.RoomId, Code = await NextCode(input.Category.Trim()), SourceRecordId = input.SourceRecordId });
        }
        (asset.Name, asset.Category, asset.SerialNumber, asset.Supplier, asset.PurchasedOn, asset.Cost, asset.Condition) = (input.Name.Trim(), input.Category.Trim(), input.SerialNumber?.Trim() ?? "", input.Supplier?.Trim() ?? "", input.PurchasedOn, input.Cost, input.Condition);
        (asset.WarrantyUntil, asset.AmcUntil, asset.AmcVendorId, asset.Notes) = (input.WarrantyUntil, input.AmcUntil, input.AmcVendorId, input.Notes?.Trim() ?? "");
        await db.SaveChangesAsync();
        Log(asset.Id, id == null ? "Added" : "Edited", id == null ? asset.Name : "Details updated");
        await db.SaveChangesAsync();
        (audit.EntityId, audit.Details) = (asset.Id, $"{asset.Code} {asset.Name}");
        return new { asset.Id, asset.Code };
    }

    public async Task Move(int id, AssetMove input)
    {
        var asset = await Active(id);
        await Place(input.PropertyId, input.RoomId);
        if (asset.PropertyId == input.PropertyId && asset.RoomId == input.RoomId) throw ApiException.Invalid("The asset is already there.");
        async Task<string> Where(int property, int? room) => await db.Properties.Where(p => p.Id == property).Select(p => p.Name).SingleAsync() + (room == null ? "" : ", room " + await db.Rooms.Where(r => r.Id == room).Select(r => r.Number).SingleAsync());
        var note = $"{await Where(asset.PropertyId, asset.RoomId)} to {await Where(input.PropertyId, input.RoomId)}{(string.IsNullOrWhiteSpace(input.Note) ? "" : $". {input.Note.Trim()}")}";
        if (asset.PropertyId != input.PropertyId) foreach (var s in await db.WorkSchedules.Where(s => s.AssetId == id).ToListAsync()) (s.PropertyId, s.RoomId, s.AssigneeUserId) = (input.PropertyId, null, null);
        (asset.PropertyId, asset.RoomId) = (input.PropertyId, input.RoomId);
        Log(id, "Moved", note);
        audit.Details = $"{asset.Code}: {note}";
        await db.SaveChangesAsync();
    }

    // Damage, a repair or a change of condition. What a repair cost becomes an expense.
    public async Task<object> Report(int id, AssetReport input, string? key)
    {
        var asset = await Active(id);
        if (input.Kind is not ("Damage" or "Repair" or "Condition")) throw ApiException.Invalid("Choose damage, repair or condition.");
        var condition = input.Condition ?? (input.Kind == "Damage" ? "Damaged" : asset.Condition);
        if (!Conditions.Contains(condition)) throw ApiException.Invalid("Choose New, Good, Fair, Poor or Damaged.");
        CostService.Posted? expense = null;
        if (input.Cost > 0)
        {
            if (input.Kind != "Repair") throw ApiException.Invalid("Only a repair has a cost.");
            expense = await costs.Post("asset", id, CostService.Key("asset", id, key), asset.PropertyId, "Maintenance", new($"Repair of {asset.Name} ({asset.Code})", input.Cost, input.Method, input.PaidTo));
        }
        (asset.Condition, asset.Status) = (condition, input.Kind == "Damage" && input.UnderRepair ? "Under repair" : input.Kind == "Repair" ? "In use" : asset.Status);
        Log(id, input.Kind, $"{input.Note.Trim()}. Condition: {condition}", input.Cost);
        await db.SaveChangesAsync();
        (audit.EntityId, audit.Details) = (id, $"{asset.Code}: {input.Kind}");
        return new { asset.Condition, asset.Status, expense };
    }

    public async Task Retire(int id, string reason)
    {
        var asset = await Active(id);
        if (await db.MaintenanceTickets.AnyAsync(t => t.AssetId == id && t.ResolvedAt == null)) throw ApiException.Conflict("This asset still has an open maintenance request.");
        (asset.Status, asset.RetiredOn) = ("Retired", Clock.Today);
        foreach (var s in await db.WorkSchedules.Where(s => s.AssetId == id && s.IsActive).ToListAsync()) s.IsActive = false;
        Log(id, "Retired", reason.Trim());
        audit.Details = $"{asset.Code}: {reason.Trim()}";
        await db.SaveChangesAsync();
    }

    // ---- Room inspections ----

    // The rooms of a property and who lives in them, for choosing where an asset is or which room was inspected.
    public async Task<object> Rooms(int propertyId) => await db.Rooms.AsNoTracking().Where(r => r.PropertyId == propertyId && !r.IsArchived).OrderBy(r => r.Floor).ThenBy(r => r.Number).Select(r => new { r.Id, r.Number, r.Floor, residents = r.Residents.Where(x => x.Status == "Active").OrderBy(x => x.Bed).Select(x => new { x.Id, x.Name, x.Bed }).ToList() }).ToListAsync();

    public static List<InspectionItem> Items(string json) { try { return JsonSerializer.Deserialize<List<InspectionItem>>(json, JsonSerializerOptions.Web) ?? []; } catch (JsonException) { return []; } }

    public IQueryable<RoomInspection> Filter(ListQuery query)
    {
        var rows = db.RoomInspections.AsNoTracking();
        if (query.PropertyId is { } property) rows = rows.Where(i => i.PropertyId == property);
        if (query.ResidentId is { } resident) rows = rows.Where(i => i.ResidentId == resident);
        rows = query.Status switch { null or "" => rows, "To approve" => rows.Where(i => i.Status == "Recorded" && i.Charge > 0), var status => rows.Where(i => i.Status == status) };
        if (query.Term is { } term) rows = rows.Where(i => db.Rooms.Any(r => r.Id == i.RoomId && r.Number.ToLower().Contains(term)) || db.Residents.Any(r => r.Id == i.ResidentId && r.Name.ToLower().Contains(term)));
        return rows.OrderByDescending(i => i.Id);
    }
    public async Task<object> Inspections(ListQuery query, CancellationToken cancellationToken)
    {
        query.Page ??= 1;
        var page = await Filter(query).Select(i => new { i.Id, i.PropertyId, i.RoomId, Room = db.Rooms.Where(r => r.Id == i.RoomId).Select(r => r.Number).FirstOrDefault(), Property = db.Properties.Where(p => p.Id == i.PropertyId).Select(p => p.Name).FirstOrDefault(), i.ResidentId, Resident = db.Residents.Where(r => r.Id == i.ResidentId).Select(r => r.Name).FirstOrDefault(), i.Kind, i.InspectedOn, i.ItemsJson, i.Notes, i.Charge, i.Status, i.SettlementId, Photos = db.Attachments.Count(a => a.OwnerType == "inspection" && a.OwnerId == i.Id) }).ToPage(query, cancellationToken);
        return new Paged<object>(page.Page, page.PageSize, page.Total, page.Items.Select(i => (object)new { i.Id, i.PropertyId, i.RoomId, i.Room, i.Property, i.ResidentId, i.Resident, i.Kind, i.InspectedOn, items = Items(i.ItemsJson), i.Notes, i.Charge, i.Status, i.SettlementId, i.Photos }).ToList());
    }

    public async Task<object> Inspect(InspectionRequest input)
    {
        if (input.Kind is not ("Check-in" or "Checkout" or "Routine")) throw ApiException.Invalid("Choose check-in, checkout or routine.");
        if (input.Items.Length is 0 or > 40) throw ApiException.Invalid("Add from 1 to 40 things you looked at.");
        if (input.InspectedOn > Clock.Today || input.InspectedOn < Clock.Today.AddDays(-60)) throw ApiException.Invalid("Choose a date within the last 60 days.");
        var room = await db.Rooms.Where(r => r.Id == input.RoomId && !r.IsArchived).Select(r => new { r.Id, r.PropertyId }).SingleOrDefaultAsync() ?? throw ApiException.Invalid("Choose a room.");
        if (input.ResidentId is { } resident && !await db.Residents.AnyAsync(r => r.Id == resident && r.RoomId == room.Id && r.Status == "Active")) throw ApiException.Invalid("Choose a resident of this room.");
        if (input.ResidentId == null && input.Kind != "Routine") throw ApiException.Invalid("Choose the resident this inspection is for.");
        foreach (var i in input.Items)
        {
            if (string.IsNullOrWhiteSpace(i.Item) || i.Item.Length > 100 || i.Note?.Length > 200 || !Conditions.Contains(i.Condition)) throw ApiException.Invalid("Name each thing and choose its condition.");
            if (!Money.Valid(i.Charge) || i.Charge > 0 && (input.Kind == "Check-in" || input.ResidentId == null)) throw ApiException.Invalid("Only damage by a resident can be charged, and not at check-in.");
            if (i.AssetId is { } a && !await db.Assets.AnyAsync(x => x.Id == a && x.PropertyId == room.PropertyId)) throw ApiException.Invalid("Choose an asset of this property.");
        }
        var inspection = new RoomInspection { PropertyId = room.PropertyId, RoomId = room.Id, ResidentId = input.ResidentId, Kind = input.Kind, InspectedOn = input.InspectedOn, ItemsJson = JsonSerializer.Serialize(input.Items, JsonSerializerOptions.Web), Notes = input.Notes?.Trim() ?? "", Charge = input.Items.Sum(i => i.Charge), UserId = User };
        if (inspection.Charge == 0) inspection.Status = "Approved";
        db.RoomInspections.Add(inspection);
        foreach (var i in input.Items.Where(i => i.AssetId != null))
        {
            var asset = await db.Assets.SingleAsync(a => a.Id == i.AssetId);
            if (asset.Status == "Retired" || asset.Condition == i.Condition) continue;
            Log(asset.Id, i.Condition == "Damaged" ? "Damage" : "Condition", $"{asset.Condition} to {i.Condition} at the {input.Kind.ToLowerInvariant()} inspection{(string.IsNullOrWhiteSpace(i.Note) ? "" : $". {i.Note}")}");
            asset.Condition = i.Condition;
        }
        await db.SaveChangesAsync();
        (audit.EntityId, audit.Details) = (inspection.Id, $"{input.Kind}, INR {inspection.Charge:0.00}");
        return new { inspection.Id, inspection.Status, inspection.Charge };
    }

    // Approved charges are added to the resident's final settlement. They are decided again only until then.
    public async Task Decide(int id, bool approve)
    {
        var i = await db.RoomInspections.SingleOrDefaultAsync(x => x.Id == id) ?? throw ApiException.NotFound("Inspection not found.");
        if (i.SettlementId != null) throw ApiException.Conflict("These charges are already in a completed settlement.");
        if (i.Charge == 0) throw ApiException.Conflict("There is nothing to charge.");
        (i.Status, i.DecidedByUserId, i.DecidedAt) = (approve ? "Approved" : "Rejected", tenant.UserId, DateTimeOffset.UtcNow);
        audit.Details = $"{i.Status}, INR {i.Charge:0.00}";
        await db.SaveChangesAsync();
    }

    // What a completed settlement still has to take from the resident.
    public static IQueryable<RoomInspection> Unsettled(NestStayDbContext db, int residentId) => db.RoomInspections.Where(i => i.ResidentId == residentId && i.Status == "Approved" && i.Charge > 0 && i.SettlementId == null);
}

public sealed class AssetRow
{
    public int Id { get; init; }
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public string Category { get; init; } = "";
    public int PropertyId { get; init; }
    public string? Property { get; init; }
    public int? RoomId { get; init; }
    public string? Room { get; init; }
    public string Condition { get; init; } = "";
    public string Status { get; init; } = "";
    public string SerialNumber { get; init; } = "";
    public string Supplier { get; init; } = "";
    public DateOnly? PurchasedOn { get; init; }
    public decimal Cost { get; init; }
    public DateOnly? WarrantyUntil { get; init; }
    public DateOnly? AmcUntil { get; init; }
    public int? AmcVendorId { get; init; }
    public string Notes { get; init; } = "";
    public int OpenRequests { get; init; }
    public DateOnly? NextService { get; init; }
    public int? PhotoId { get; init; }
}
public sealed record AssetRequest(int PropertyId, [Required, MaxLength(120)] string Name, [Required, MaxLength(60)] string Category, int? RoomId = null, string Condition = "Good", [MaxLength(80)] string? SerialNumber = null, [MaxLength(150)] string? Supplier = null, DateOnly? PurchasedOn = null, decimal Cost = 0,
    DateOnly? WarrantyUntil = null, DateOnly? AmcUntil = null, int? AmcVendorId = null, [MaxLength(500)] string? Notes = null, int? SourceRecordId = null);
public sealed record AssetMove(int PropertyId, int? RoomId, [MaxLength(200)] string? Note = null);
public sealed record AssetReport([Required] string Kind, [Required, MaxLength(300)] string Note, string? Condition = null, decimal Cost = 0, [MaxLength(20)] string? Method = null, [MaxLength(150)] string? PaidTo = null, bool UnderRepair = false);
public sealed record InspectionRequest(int RoomId, int? ResidentId, [Required] string Kind, DateOnly InspectedOn, [Required] InspectionItem[] Items, [MaxLength(500)] string? Notes = null);
