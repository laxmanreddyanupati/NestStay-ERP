using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Modules.Saas;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Properties;

public sealed class PropertyService(NestStayDbContext db, AuditScope audit, EntitlementService entitlements)
{
    public IQueryable<PropertyRow> List(ListQuery query)
    {
        var source = db.Properties.AsNoTracking();
        source = query.Status == "Archived" ? source.Where(p => p.IsArchived) : source.Where(p => !p.IsArchived);
        if (query.PropertyId is { } id) source = source.Where(p => p.Id == id);
        if (query.Term is { } term) source = source.Where(p => p.Name.ToLower().Contains(term) || p.Location.ToLower().Contains(term));
        source = query.Sort switch
        {
            "location" => source.By(p => p.Location, query.Descending),
            "gender" => source.By(p => p.Gender, query.Descending),
            _ => source.By(p => p.Name, query.Descending)
        };
        return source.Select(p => new PropertyRow
        {
            Slug = p.Slug, IsPublished = p.IsPublished, City = p.City, NoticeDays = p.NoticeDays, Id = p.Id, Name = p.Name, Location = p.Location, Gender = p.Gender, IsArchived = p.IsArchived, Status = p.IsArchived ? "Archived" : "Active",
            Rooms = p.Rooms.Count(r => !r.IsArchived), Beds = p.Rooms.Where(r => !r.IsArchived).Sum(r => (int?)r.Capacity) ?? 0,
            Occupied = db.Residents.Count(x => x.Status == "Active" && x.Room!.PropertyId == p.Id)
        });
    }

    public async Task<Property> Create(PropertyRequest input)
    {
        Validate(input);
        var name = input.Name.Trim();
        if (await db.Properties.AnyAsync(p => p.Name.ToLower() == name.ToLower())) throw ApiException.Conflict("A property with this name already exists.");
        var property = new Property { Name = name, Location = input.Location.Trim(), Gender = input.Gender };
        await entitlements.Within(Limit.Properties, () => { db.Properties.Add(property); return db.SaveChangesAsync(); });
        audit.EntityId = property.Id;
        return property;
    }

    public async Task<Property> Update(int id, PropertyRequest input)
    {
        var property = await db.Properties.SingleOrDefaultAsync(x => x.Id == id && !x.IsArchived) ?? throw ApiException.NotFound("Property not found.");
        Validate(input);
        var name = input.Name.Trim();
        if (await db.Properties.AnyAsync(p => p.Id != id && p.Name.ToLower() == name.ToLower())) throw ApiException.Conflict("A property with this name already exists.");
        (property.Name, property.Location, property.Gender) = (name, input.Location.Trim(), input.Gender);
        await db.SaveChangesAsync();
        return property;
    }

    public async Task Archive(int id)
    {
        var property = await db.Properties.SingleOrDefaultAsync(x => x.Id == id) ?? throw ApiException.NotFound("Property not found.");
        if (await db.Rooms.AnyAsync(r => r.PropertyId == id && !r.IsArchived)) throw ApiException.Conflict("Archive rooms first");
        if (await db.Onboardings.AnyAsync(o => o.PropertyId == id && o.ExpiresAt > DateTimeOffset.UtcNow && (o.Status == "Invited" || o.Status == "Submitted" || o.Status == "Under review" || o.Status == "Changes requested" || o.Status == "Approved" || o.Status == "Bed allocated")))
            throw ApiException.Conflict("Finish or cancel this property's open registrations first.");
        (property.IsArchived, property.IsPublished) = (true, false);
        await db.SaveChangesAsync();
    }

    static void Validate(PropertyRequest input)
    {
        if (string.IsNullOrWhiteSpace(input.Name) || string.IsNullOrWhiteSpace(input.Location)) throw ApiException.Invalid("Name and location are required");
        if (input.Name.Trim().Length > 120 || input.Location.Trim().Length > 300) throw ApiException.Invalid("Use up to 120 characters for the name and 300 for the location.");
        if (input.Gender is not ("Men" or "Women" or "Co-living" or "Student")) throw ApiException.Invalid("Choose Men, Women, Co-living or Student.");
    }
}

public sealed class PropertyRow
{
    public int Id { get; init; }
    public string Name { get; init; } = "";
    public string Location { get; init; } = "";
    public string Gender { get; init; } = "";
    public string Status { get; init; } = "";
    public string? Slug { get; init; }
    public bool IsPublished { get; init; }
    public string City { get; init; } = "";
    public int NoticeDays { get; init; }
    public bool IsArchived { get; init; }
    public int Rooms { get; init; }
    public int Beds { get; init; }
    public int Occupied { get; init; }
}
public sealed record PropertyRequest(string Name, string Location, string Gender = "Co-living");
