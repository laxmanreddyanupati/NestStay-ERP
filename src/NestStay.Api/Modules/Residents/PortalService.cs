using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Modules.Operations;
using NestStay.Api.Modules.Properties;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Residents;

// Everything a signed-in resident can see or ask for. Each query names the resident, because the tenant
// filter alone would show other residents of the same property.
public sealed class PortalService(NestStayDbContext db, ITenantContext tenant, MaintenanceService maintenance, WorkService work, LaundryService laundry, GateService gate, RulesService rules)
{
    static readonly Dictionary<string, (string[] Fields, string Status)> Requests = new()
    {
        ["complaints"] = (["subject", "priority", "details"], "Open"), ["laundry"] = (["subject", "date", "details"], "Requested"), ["housekeeping"] = (["subject", "date", "details"], "Scheduled"),
        ["vacating"] = (["date", "details"], "Requested"), ["visitors"] = (["name", "phone", "date"], "Requested")
    };

    public async Task<Resident> Current()
    {
        var residentId = await db.Users.Where(u => u.Id == tenant.UserId && u.TenantId == tenant.TenantId && !u.MustChangePassword).Select(u => u.ResidentId).SingleOrDefaultAsync();
        return await db.Residents.Include(x => x.Room).ThenInclude(x => x!.Property).SingleOrDefaultAsync(x => x.Id == residentId && x.Status == "Active") ?? throw ApiException.NotFound("No active stay is linked to this account.");
    }

    public async Task<object> Dashboard()
    {
        var r = await Current();
        var room = r.Room!;
        var invoices = await db.Invoices.AsNoTracking().Where(x => x.ResidentId == r.Id).OrderByDescending(x => x.Month).Select(x => new
        {
            x.Id, x.Month, x.DueDate, x.Amount, paid = x.Payments.Sum(p => p.Amount), balance = x.Amount - x.Payments.Sum(p => p.Amount),
            payments = x.Payments.OrderByDescending(p => p.PaidOn).Select(p => new { p.Id, p.Amount, p.Method, p.PaidOn, Reference = p.Reference.StartsWith("__neststay_idem:") ? "" : p.Reference })
        }).ToListAsync();
        var own = await db.Records.AsNoTracking().Where(x => x.ResidentId == r.Id && x.Module != "expenses" && x.Module != "activation").OrderByDescending(x => x.Id).Take(500).ToListAsync();
        var shared = await db.Records.AsNoTracking().Where(x => (x.PropertyId == null || x.PropertyId == room.PropertyId)
                && (x.Module == "amenities" && x.Status != "Inactive" && x.Status != "Archived" || (x.Module == "notices" || x.Module == "menu") && x.Status == "Published"))
            .OrderByDescending(x => x.RecordDate).ThenByDescending(x => x.Id).Take(300).ToListAsync();
        var photos = await db.Attachments.AsNoTracking().Where(a => a.OwnerType == "maintenance" && db.Records.Any(x => x.Id == a.OwnerId && x.ResidentId == r.Id)).Select(a => new { a.Id, a.OwnerId, a.FileName, a.Stage }).ToListAsync();
        var ids = own.Select(x => x.Id).ToList();
        var (clothes, visits) = (await laundry.Details(ids), await gate.Details(ids));
        var tickets = await db.MaintenanceTickets.AsNoTracking().Where(t => ids.Contains(t.RecordId)).ToDictionaryAsync(t => t.RecordId, t => (object)new { t.AssigneeName, t.DueAt, t.ResolutionNote, t.Rating });
        var jobs = await db.WorkItems.AsNoTracking().Where(w => ids.Contains(w.RecordId)).ToDictionaryAsync(w => w.RecordId, w => (object)new { w.AssigneeName, w.DueAt, w.Rating });
        object[] Own(string module) => own.Where(x => x.Module == module).Select(x =>
        {
            var data = RecordService.Read(x.DataJson);
            var embedded = data.Remove("attachment");
            data.Remove("attachmentType");
            data.Remove("attachmentName");
            return (object)new { x.Id, x.Module, x.Status, x.RecordDate, dataJson = JsonSerializer.Serialize(data), hasEmbeddedAttachment = embedded, photos = photos.Where(p => p.OwnerId == x.Id).Select(p => new { p.Id, p.FileName, p.Stage }), laundry = clothes.GetValueOrDefault(x.Id), visit = visits.GetValueOrDefault(x.Id), ticket = tickets.GetValueOrDefault(x.Id) ?? jobs.GetValueOrDefault(x.Id) };
        }).ToArray();
        object[] Shared(string module) => shared.Where(x => x.Module == module).Select(x => (object)new { x.Id, x.Status, x.RecordDate, x.DataJson }).ToArray();
        return new
        {
            profile = new { id = r.Id, r.Name, r.Email, r.Phone, r.Organization, r.EmergencyContact, r.PhotoUrl, r.JoinedOn, r.Status },
            room = new
            {
                id = r.RoomId, number = room.Number, property = room.Property!.Name, location = room.Property.Location, room.PropertyId, room.Capacity, room.IsAc, bed = r.Bed, rent = r.Rent, r.RentPlan,
                facilities = room.Amenities.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries),
                occupiedBeds = await db.Residents.Where(a => a.RoomId == r.RoomId && a.Status == "Active").Select(a => a.Bed).ToListAsync()
            },
            invoices,
            deposit = new
            {
                collected = r.Deposit, deductions = r.Damage, rentApplied = r.ApplyRent, refund = r.Refund,
                ledger = await db.Ledger.Where(x => x.ResidentId == r.Id).OrderBy(x => x.Id).Select(x => new { x.Kind, x.Amount, x.CreatedAt }).ToListAsync()
            },
            ratings = Own("foodRatings"), housekeeping = Own("housekeeping"), parcels = Own("parcels"), electricity = Own("electricity"), complaints = Own("complaints"), laundry = Own("laundry"),
            vacating = Own("vacating"), visitors = Own("visitors"), transfers = Own("transfers"), amenities = Shared("amenities"), announcements = Shared("notices"), menu = Shared("menu").Reverse().ToArray()
        };
    }

    public async Task<object> Rate(MealRating input)
    {
        var r = await Current();
        if (input.Stars is < 1 or > 5 || !Meals.Names.Contains(input.Meal)) throw ApiException.Invalid("Choose a meal and 1 to 5 stars.");
        if (!await db.Records.AnyAsync(x => x.Id == input.MenuId && x.Module == "menu" && x.Status == "Published" && (x.PropertyId == null || x.PropertyId == r.Room!.PropertyId))) throw ApiException.NotFound("Menu not found.");
        var date = Clock.Today;
        var data = new Dictionary<string, string> { ["menuId"] = input.MenuId.ToString(), ["meal"] = input.Meal, ["rating"] = input.Stars.ToString(), ["date"] = date.ToString("yyyy-MM-dd") };
        if (input.Comment?.Length > 500) throw ApiException.Invalid("Use up to 500 characters.");
        if (!string.IsNullOrWhiteSpace(input.Comment)) data["comment"] = input.Comment.Trim();
        var existing = await db.Records.Where(x => x.ResidentId == r.Id && x.Module == "foodRatings" && x.Status == "Submitted").ToListAsync();
        var prior = existing.FirstOrDefault(x => RecordService.Read(x.DataJson).GetValueOrDefault("menuId") == input.MenuId.ToString() && RecordService.Read(x.DataJson).GetValueOrDefault("meal") == input.Meal);
        if (prior == null) Add(r, "foodRatings", "Submitted", data);
        else prior.DataJson = JsonSerializer.Serialize(data);
        await db.SaveChangesAsync();
        return new { stars = input.Stars };
    }

    public async Task<object> Receipt(int id)
    {
        var r = await Current();
        return await db.Payments.AsNoTracking().Where(x => x.Id == id && x.Invoice!.ResidentId == r.Id)
            .Select(p => new { id = p.Id, p.Amount, p.Method, p.PaidOn, p.Reference, invoice = p.Invoice!.Month, resident = r.Name }).SingleOrDefaultAsync() ?? throw ApiException.NotFound("Receipt not found.");
    }

    public async Task<object> TransferRooms()
    {
        await Current();
        return await db.Rooms.AsNoTracking().Where(x => !x.IsArchived).OrderBy(x => x.Property!.Name).ThenBy(x => x.Number).Select(x => new
        {
            id = x.Id, property = x.Property!.Name, number = x.Number, rent = x.Rent, capacity = x.Capacity,
            available = x.Capacity - x.Residents.Count(a => a.Status == "Active") - db.BedHolds.Count(h => h.RoomId == x.Id)
        }).ToListAsync();
    }

    public async Task<object> FreeBeds(int roomId, RoomService rooms)
    {
        await Current();
        return await rooms.FreeBeds(roomId);
    }

    public async Task<object> RequestTransfer(ResidentTransferRequest input)
    {
        await using var transaction = await db.BeginExclusive(tenant.TenantId);
        var r = await Current();
        if (string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Length > 500) throw ApiException.Invalid("Give a reason of up to 500 characters.");
        if (!await db.Rooms.AnyAsync(x => x.Id == input.RoomId && !x.IsArchived && input.Bed > 0 && input.Bed <= x.Capacity)) throw ApiException.Invalid("Choose a valid room and bed.");
        if (await db.Unavailable(input.RoomId, input.Bed)) throw ApiException.Conflict("That bed is unavailable.");
        if (await db.Records.AnyAsync(x => x.ResidentId == r.Id && x.Module == "transfers" && x.Status == "Requested")) throw ApiException.Conflict("You already have a transfer request waiting for review.");
        var request = Add(r, "transfers", "Requested", new() { ["roomId"] = input.RoomId.ToString(), ["bed"] = input.Bed.ToString(), ["reason"] = input.Reason.Trim() });
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return new { id = request.Id, status = request.Status };
    }

    public async Task<object> Create(string module, Dictionary<string, string>? data, CancellationToken cancellationToken)
    {
        await using var transaction = await db.BeginExclusive(tenant.TenantId, cancellationToken);
        var r = await Current();
        if (!Requests.TryGetValue(module, out var spec)) throw ApiException.NotFound("Unknown request.");
        bool Extra(string key) => module switch { "complaints" => key is "category" or "subcategory" or "assetId" or "attachment" or "attachmentType" or "attachmentName", "visitors" => key == "purpose", _ => false };
        if (data is null || spec.Fields.Any(k => !data.TryGetValue(k, out var v) || string.IsNullOrWhiteSpace(v) || v.Length > 500) || data.Keys.Any(k => !spec.Fields.Contains(k) && !Extra(k)))
            throw ApiException.Invalid("Complete all required fields.");
        if (data.TryGetValue("date", out var date) && (!DateOnly.TryParseExact(date, "yyyy-MM-dd", out var day) || day < Clock.Today)) throw ApiException.Invalid("Choose a current or future date.");
        if (module == "laundry" && await db.Records.CountAsync(x => x.ResidentId == r.Id && x.Module == module && x.RecordDate == Clock.Today, cancellationToken) >= 30)
            throw ApiException.TooMany("You can submit up to 30 laundry requests per day.");
        if (module == "vacating" && await db.Records.AnyAsync(x => x.ResidentId == r.Id && x.Module == "vacating" && (x.Status == "Requested" || x.Status == "Approved"), cancellationToken))
            throw ApiException.Conflict("You already have a checkout request.");
        (string Name, string Type, byte[] Bytes)? attachment = null;
        if (module == "complaints")
        {
            if (!WorkService.Priorities.Contains(data["priority"])) throw ApiException.Invalid("Choose Low, Medium, High or Emergency priority.");
            if (data.GetValueOrDefault("category")?.Length > 60 || data.GetValueOrDefault("subcategory")?.Length > 60) throw ApiException.Invalid("Invalid complaint details.");
            if (data.TryGetValue("assetId", out var thing) && !(int.TryParse(thing, out var asset) && await db.Assets.AnyAsync(a => a.Id == asset && a.RoomId == r.RoomId, cancellationToken))) throw ApiException.Invalid("Choose something in your room.");
            attachment = Embedded(data);
        }
        if (module == "housekeeping") (data["room"], data["assignee"]) = (r.Room!.Number, "Unassigned");
        if (module == "visitors")
        {
            data["resident"] = r.Name;
            if (data.GetValueOrDefault("purpose")?.Length > 100) throw ApiException.Invalid("Use up to 100 characters for the purpose.");
            if (await db.Records.CountAsync(x => x.ResidentId == r.Id && x.Module == module && (x.Status == "Requested" || x.Status == "Approved"), cancellationToken) >= 20) throw ApiException.TooMany("You already have 20 visits planned.");
        }

        var record = Add(r, module, spec.Status, data);
        await db.SaveChangesAsync(cancellationToken);
        if (module == "complaints")
        {
            await maintenance.Opened(record);
            if (attachment is { } file) await maintenance.Attach(record, file.Name, file.Type, file.Bytes, pdfAllowed: true, cancellationToken, "Before");
        }
        if (module is "housekeeping" or "laundry") await work.Opened(record, assign: true);
        if (module == "laundry") { await laundry.For(record); await db.SaveChangesAsync(cancellationToken); }
        if (module == "visitors") await gate.Announced(record);
        await transaction.CommitAsync(cancellationToken);
        return new { id = record.Id, module, status = record.Status };
    }

    public async Task<object> Laundry(LaundryRequest input)
    {
        var r = await Current();
        if (input.PickupOn < Clock.Today || input.PickupOn > Clock.Today.AddDays(60)) throw ApiException.Invalid("Choose a current or future date.");
        if (input.Items.Length == 0) throw ApiException.Invalid("Count the clothes you want washed.");
        if (await db.Records.CountAsync(x => x.ResidentId == r.Id && x.Module == "laundry" && (x.Status == "Requested" || x.Status == "Accepted")) >= 10) throw ApiException.TooMany("You already have 10 laundry requests waiting.");
        var details = LaundryService.Describe(input.Items) + (string.IsNullOrWhiteSpace(input.Note) ? "" : $". {input.Note.Trim()}");
        var record = Add(r, "laundry", "Requested", new() { ["subject"] = "Laundry", ["date"] = input.PickupOn.ToString("yyyy-MM-dd"), ["details"] = details.Length > 500 ? details[..500] : details });
        await db.SaveChangesAsync();
        await work.Opened(record, assign: true);
        await laundry.Requested(record, input.Items);
        return new { id = record.Id, module = "laundry", status = record.Status };
    }

    // What the forms offer: the kinds of problem, what is in the room, the clothes that are counted and the rules of the house.
    public async Task<object> Services()
    {
        var r = await Current();
        var own = await rules.For(r.Room!.PropertyId);
        return new
        {
            complaints = MaintenanceService.Categories, priorities = WorkService.Priorities, assets = await db.Assets.AsNoTracking().Where(a => a.RoomId == r.RoomId && a.Status != "Retired").OrderBy(a => a.Name).Select(a => new { a.Id, a.Name, a.Code }).ToListAsync(),
            laundry = new { categories = LaundryService.Categories, own.Laundry.Charged, own.Laundry.FreePieces, prices = own.Laundry.Charged ? LaundryService.Categories.ToDictionary(c => c, own.Laundry.Price) : null, own.Laundry.DeliveryDays },
            visits = own.Visits, guestPrice = own.Meals.GuestPrice
        };
    }

    // The request may carry one file inline. It is checked here and then stored like any other file, never in the record.
    static (string, string, byte[])? Embedded(Dictionary<string, string> data)
    {
        if (!data.Keys.Any(k => k.StartsWith("attachment"))) return null;
        if (!data.Remove("attachment", out var encoded) || encoded.Length > 1_398_104 || !data.Remove("attachmentType", out var type) || !data.Remove("attachmentName", out var name) || string.IsNullOrWhiteSpace(name) || name.Length > 240)
            throw ApiException.Invalid("Choose a JPG, PNG or PDF up to 1 MB.");
        try { return (name, type, Convert.FromBase64String(encoded)); }
        catch (FormatException) { throw ApiException.Invalid("Invalid attachment."); }
    }

    OperationalRecord Add(Resident r, string module, string status, Dictionary<string, string> data)
    {
        var record = new OperationalRecord { ResidentId = r.Id, PropertyId = r.Room!.PropertyId, Module = module, Status = status, RecordDate = DateOnly.TryParseExact(data.GetValueOrDefault("date"), "yyyy-MM-dd", out var day) ? day : Clock.Today, DataJson = JsonSerializer.Serialize(data) };
        db.Records.Add(record);
        return record;
    }
}
public sealed record SelfServiceRequest(Dictionary<string, string>? Data);
public sealed record ResidentTransferRequest(int RoomId, int Bed, string Reason);
public sealed record MealRating(int MenuId, string Meal, int Stars, string? Comment = null);
