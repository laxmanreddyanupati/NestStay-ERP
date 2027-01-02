using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Modules.Insights;
using NestStay.Api.Modules.Saas;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Properties;

// Everything about a property beyond its name: contact details, policies, its manager and its public page.
public sealed partial class PropertySetupService(NestStayDbContext db, ITenantContext tenant, AuditScope audit, EntitlementService entitlements)
{
    public static readonly string[] FoodOptions = ["", "Not available", "Breakfast only", "Breakfast and dinner", "All meals"];
    // Names that would read as part of the product rather than a property.
    static readonly string[] ReservedSlugs = ["admin", "api", "neststay", "platform", "login", "support", "public"];

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")] private static partial Regex SlugShape();

    async Task<Property> Find(int id) => await db.Properties.SingleOrDefaultAsync(p => p.Id == id && !p.IsArchived) ?? throw ApiException.NotFound("Property not found.");

    public async Task<object> Get(int id)
    {
        var p = await Find(id);
        var rooms = await db.Rooms.CountAsync(r => r.PropertyId == id && !r.IsArchived);
        var photos = await db.PropertyPhotos.CountAsync(x => x.PropertyId == id && x.Kind == "Property");
        var manager = await db.Users.Where(u => u.Id == p.ManagerUserId && u.TenantId == p.TenantId).Select(u => u.Name).FirstOrDefaultAsync();
        // What the setup wizard shows as done. It is worked out from the data, so it is never out of step.
        var steps = new (string Name, bool Done)[]
        {
            ("Basics", p.Description != ""), ("Contact", p.Phone != "" && p.Address != "" && p.City != ""), ("Policies", p.CheckInTime != "" && p.CheckOutTime != "" && p.DepositPolicy != ""),
            ("Amenities", p.Amenities != "" && p.Food != ""), ("Rooms", rooms > 0), ("Photos", photos > 0), ("Public page", p.IsPublished)
        };
        return new
        {
            p.Id, p.Name, p.Location, p.Gender, p.Slug, p.IsPublished, p.Description, p.Phone, p.Email, p.WhatsApp, p.Address, p.City, p.State, p.Pincode, p.MapUrl, p.Amenities, p.CheckInTime, p.CheckOutTime, p.NoticeDays,
            p.DepositPolicy, p.DepositMonths, p.RentDueDay, p.ProrateFirstMonth, p.VisitorPolicy, p.HouseRules, p.Food, faqs = Faqs(p.FaqJson), p.ManagerUserId, manager, p.LogoPhotoId, suggestedSlug = p.Slug ?? Suggest(p),
            rooms, steps = steps.Select(s => new { name = s.Name, done = s.Done }), progress = steps.Count(s => s.Done) * 100 / steps.Length
        };
    }

    static string Suggest(Property p)
    {
        var words = Regex.Replace($"{p.Name} {p.City}".ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        return words.Length < 3 ? $"property-{p.Id}" : words[..Math.Min(60, words.Length)].Trim('-');
    }

    public static List<Faq> Faqs(string json)
    {
        try { return JsonSerializer.Deserialize<List<Faq>>(json, JsonSerializerOptions.Web) ?? []; }
        catch (JsonException) { return []; }
    }

    // Each wizard step sends only its own fields. A missing field is left as it is.
    public async Task<object> Save(int id, PropertyProfile input)
    {
        var p = await Find(id);
        static bool Time(string? t) => string.IsNullOrEmpty(t) || TimeOnly.TryParseExact(t, "HH:mm", out _);
        if (!Time(input.CheckInTime) || !Time(input.CheckOutTime)) throw ApiException.Invalid("Enter times as HH:mm.");
        if (input.Food != null && !FoodOptions.Contains(input.Food)) throw ApiException.Invalid("Choose one of the food options.");
        if (!string.IsNullOrWhiteSpace(input.MapUrl) && !BedInventory.ValidPhoto(input.MapUrl.Trim())) throw ApiException.Invalid("Use an https link for the map.");
        foreach (var number in new[] { input.Phone, input.WhatsApp })
            if (!string.IsNullOrWhiteSpace(number) && number.Count(char.IsAsciiDigit) is < 10 or > 15) throw ApiException.Invalid("Enter phone numbers with 10 to 15 digits.");
        if (input.Faqs is { } faqs && (faqs.Count > 12 || faqs.Any(f => string.IsNullOrWhiteSpace(f.Question) || string.IsNullOrWhiteSpace(f.Answer) || f.Question.Length > 160 || f.Answer.Length > 400)))
            throw ApiException.Invalid("Add up to 12 questions of 160 characters, each with an answer of up to 400.");

        string Keep(string? value, string current) => value == null ? current : value.Trim();
        (p.Description, p.Phone, p.Email, p.WhatsApp) = (Keep(input.Description, p.Description), Keep(input.Phone, p.Phone), Keep(input.Email, p.Email), Keep(input.WhatsApp, p.WhatsApp));
        (p.Address, p.City, p.State, p.Pincode, p.MapUrl) = (Keep(input.Address, p.Address), Keep(input.City, p.City), Keep(input.State, p.State), Keep(input.Pincode, p.Pincode), Keep(input.MapUrl, p.MapUrl));
        (p.Amenities, p.CheckInTime, p.CheckOutTime, p.Food) = (input.Amenities == null ? p.Amenities : BulkService.CleanList(input.Amenities), Keep(input.CheckInTime, p.CheckInTime), Keep(input.CheckOutTime, p.CheckOutTime), Keep(input.Food, p.Food));
        (p.DepositPolicy, p.VisitorPolicy, p.HouseRules) = (Keep(input.DepositPolicy, p.DepositPolicy), Keep(input.VisitorPolicy, p.VisitorPolicy), Keep(input.HouseRules, p.HouseRules));
        (p.NoticeDays, p.DepositMonths, p.ProrateFirstMonth) = (input.NoticeDays ?? p.NoticeDays, input.DepositMonths ?? p.DepositMonths, input.ProrateFirstMonth ?? p.ProrateFirstMonth);
        if (input.RentDueDay is { } day) p.RentDueDay = day == 0 ? null : day;
        if (input.Faqs != null) p.FaqJson = JsonSerializer.Serialize(input.Faqs.Select(f => new Faq(f.Question.Trim(), f.Answer.Trim())), JsonSerializerOptions.Web);
        if (input.LogoPhotoId is { } logo)
        {
            if (logo != 0 && !await db.PropertyPhotos.AnyAsync(x => x.Id == logo && x.PropertyId == id)) throw ApiException.Invalid("Choose a photo of this property for the logo.");
            p.LogoPhotoId = logo == 0 ? null : logo;
        }
        if (input.ManagerUserId is { } manager) await SetManager(p, manager);
        if (input.Slug != null || input.IsPublished != null) await SetPublic(p, input);
        audit.Details = p.IsPublished ? "Public page on" : "";
        await db.SaveChangesAsync();
        return await Get(id);
    }

    async Task SetManager(Property p, int userId)
    {
        if (!StaffPermissions.IsOwner(tenant.Role)) throw ApiException.Forbidden("Only the owner can choose a property's manager.");
        if (userId == 0) { p.ManagerUserId = null; return; }
        if (!await db.Users.AnyAsync(u => u.Id == userId && u.TenantId == tenant.TenantId && u.Role == "Manager")) throw ApiException.Invalid("Choose a property manager from your staff.");
        p.ManagerUserId = userId;
        // A manager must be able to open the property they manage.
        if (!await db.PropertyMemberships.AnyAsync(m => m.UserId == userId && m.PropertyId == p.Id)) db.PropertyMemberships.Add(new PropertyMembership { UserId = userId, PropertyId = p.Id });
    }

    async Task SetPublic(Property p, PropertyProfile input)
    {
        if (!StaffPermissions.IsOwner(tenant.Role)) throw ApiException.Forbidden("Only the owner can change the public page.");
        if (input.Slug is { } raw)
        {
            var slug = raw.Trim().ToLowerInvariant();
            if (slug.Length is < 3 or > 60 || !SlugShape().IsMatch(slug) || ReservedSlugs.Contains(slug)) throw ApiException.Invalid("Use 3 to 60 lower-case letters, numbers and single hyphens for the web address.");
            // Addresses are shared by every workspace, so this check looks beyond the caller's own.
            if (await db.Properties.IgnoreQueryFilters().AnyAsync(x => x.Slug == slug && x.Id != p.Id)) throw ApiException.Conflict("That web address is already taken.");
            p.Slug = slug;
        }
        if (input.IsPublished is not { } publish) return;
        if (publish && (p.Slug == null || p.Description == "" || p.Phone == "" || p.City == "")) throw ApiException.Invalid("Add a web address, description, phone number and city before publishing.");
        if (publish && !p.IsPublished) await entitlements.Require("website");
        p.IsPublished = publish;
    }

    public async Task<object> Summary(int id)
    {
        await Find(id);
        var today = Clock.Today;
        var month = new DateOnly(today.Year, today.Month, 1);
        var rooms = db.Rooms.Where(r => r.PropertyId == id && !r.IsArchived);
        var active = db.Residents.Where(r => r.Status == "Active" && r.Room!.PropertyId == id);
        var dues = db.Invoices.Where(i => i.Resident!.Room!.PropertyId == id).Select(i => new { i.DueDate, Balance = i.Amount - (i.Payments.Sum(p => (decimal?)p.Amount) ?? 0m) }).Where(x => x.Balance > 0);
        int beds = await rooms.SumAsync(r => (int?)r.Capacity) ?? 0, occupied = await active.CountAsync();
        var holds = await db.BedHolds.Where(h => rooms.Any(r => r.Id == h.RoomId)).GroupBy(h => h.Status).Select(g => new { g.Key, Count = g.Count() }).ToListAsync();
        int Held(Func<string, bool> status) => holds.Where(h => status(h.Key)).Sum(h => h.Count);
        return new
        {
            rooms = await rooms.CountAsync(), beds, occupied, reserved = Held(s => s == "Reserved"), blocked = Held(s => s != "Reserved"), available = Math.Max(0, beds - occupied - holds.Sum(h => h.Count)),
            underNotice = await active.CountAsync(r => db.Records.Any(v => v.Module == "vacating" && v.Status == "Approved" && v.ResidentId == r.Id)),
            occupancy = beds == 0 ? 0 : Math.Round(occupied * 100m / beds, 1), monthlyRent = await active.SumAsync(r => (decimal?)r.Rent) ?? 0m, depositsHeld = await active.SumAsync(r => (decimal?)r.Deposit) ?? 0m,
            collectedThisMonth = await Collected.From(db).Where(r => r.On >= month && r.On <= today && r.PropertyId == id).SumAsync(r => (decimal?)r.Amount) ?? 0m,
            outstanding = await dues.SumAsync(x => (decimal?)x.Balance) ?? 0m, overdue = await dues.CountAsync(x => x.DueDate < today)
        };
    }

    // ---- Floors ----

    public static string DefaultFloorName(int level) => level == 0 ? "Ground floor" : $"Floor {level}";

    public async Task<List<FloorRow>> Floors(int propertyId, bool archived)
    {
        if (!await db.Properties.AnyAsync(p => p.Id == propertyId)) throw ApiException.NotFound("Property not found.");
        var named = await db.Floors.AsNoTracking().Where(f => f.PropertyId == propertyId).ToListAsync();
        var levels = await db.Rooms.AsNoTracking().Where(r => r.PropertyId == propertyId && !r.IsArchived).Select(r => new
        {
            r.Floor, r.Capacity, Occupied = r.Residents.Count(x => x.Status == "Active"), Held = db.BedHolds.Count(h => h.RoomId == r.Id)
        }).ToListAsync();
        return levels.Select(l => l.Floor).Concat(named.Select(f => f.Level)).Distinct().Order().Select(level =>
        {
            var row = named.FirstOrDefault(f => f.Level == level);
            var own = levels.Where(l => l.Floor == level).ToList();
            int beds = own.Sum(r => r.Capacity), occupied = own.Sum(r => r.Occupied);
            return new FloorRow(level, level, string.IsNullOrEmpty(row?.Name) ? DefaultFloorName(level) : row.Name, row?.IsArchived == true ? "Archived" : "Active", own.Count, beds, occupied, Math.Max(0, beds - occupied - own.Sum(r => r.Held)), beds == 0 ? 0 : Math.Round(occupied * 100m / beds, 1));
        }).Where(f => archived || f.Status == "Active").ToList();
    }

    public async Task SaveFloor(int propertyId, int level, FloorInput input)
    {
        await Find(propertyId);
        var name = input.Name?.Trim() ?? "";
        if (level is < 0 or > 100 || name.Length > 60) throw ApiException.Invalid("Use a level from 0 to 100 and up to 60 characters for the name.");
        if (name != "" && (await Floors(propertyId, true)).Any(f => f.Level != level && string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase))) throw ApiException.Conflict("Another floor already has that name.");
        var floor = await db.Floors.SingleOrDefaultAsync(f => f.PropertyId == propertyId && f.Level == level);
        if (floor == null) db.Floors.Add(floor = new Floor { PropertyId = propertyId, Level = level });
        // Saving an archived floor brings it back.
        (floor.Name, floor.IsArchived) = (name, false);
        audit.Details = $"Level {level}: {name}";
        await db.SaveChangesAsync();
    }

    public async Task ArchiveFloor(int propertyId, int level)
    {
        await Find(propertyId);
        if (await db.Rooms.AnyAsync(r => r.PropertyId == propertyId && r.Floor == level && !r.IsArchived)) throw ApiException.Conflict("Archive or move this floor's rooms first.");
        var floor = await db.Floors.SingleOrDefaultAsync(f => f.PropertyId == propertyId && f.Level == level) ?? throw ApiException.NotFound("Floor not found.");
        floor.IsArchived = true;
        audit.Details = $"Level {level}";
        await db.SaveChangesAsync();
    }
}

public sealed record Faq(string Question, string Answer);
public sealed record FloorInput(string? Name);
public sealed record FloorRow(int Id, int Level, string Name, string Status, int Rooms, int Beds, int Occupied, int Available, decimal Percent);
public sealed record PropertyProfile
{
    [MaxLength(60)] public string? Slug { get; init; }
    public bool? IsPublished { get; init; }
    [MaxLength(3000)] public string? Description { get; init; }
    [MaxLength(30)] public string? Phone { get; init; }
    [MaxLength(256), RegularExpression(@"^$|^[^@\s]+@[^@\s]+$", ErrorMessage = "Enter a valid email address.")] public string? Email { get; init; }
    [MaxLength(30)] public string? WhatsApp { get; init; }
    [MaxLength(300)] public string? Address { get; init; }
    [MaxLength(80)] public string? City { get; init; }
    [MaxLength(80)] public string? State { get; init; }
    [MaxLength(12)] public string? Pincode { get; init; }
    [MaxLength(500)] public string? MapUrl { get; init; }
    [MaxLength(1000)] public string? Amenities { get; init; }
    public string? CheckInTime { get; init; }
    public string? CheckOutTime { get; init; }
    [Range(0, 180)] public int? NoticeDays { get; init; }
    [MaxLength(1000)] public string? DepositPolicy { get; init; }
    [Range(0, 12)] public int? DepositMonths { get; init; }
    [Range(0, 28)] public int? RentDueDay { get; init; }
    public bool? ProrateFirstMonth { get; init; }
    [MaxLength(1000)] public string? VisitorPolicy { get; init; }
    [MaxLength(3000)] public string? HouseRules { get; init; }
    public string? Food { get; init; }
    public List<Faq>? Faqs { get; init; }
    public int? ManagerUserId { get; init; }
    public int? LogoPhotoId { get; init; }
}
