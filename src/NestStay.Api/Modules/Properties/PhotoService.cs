using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Files;
using NestStay.Api.Modules.Saas;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Properties;

// Photos residents see: the building, their own room, published menus and active amenities.
public sealed class PhotoService(NestStayDbContext db, ITenantContext tenant, FileStore files, EntitlementService entitlements)
{
    public const int MaxBytes = 512 * 1024;
    const int MaxPhotos = 200;

    IQueryable<PropertyPhoto> Visible()
    {
        var photos = db.PropertyPhotos.AsNoTracking();
        if (tenant.Role != "Resident") return photos;
        var stay = db.Users.Where(u => u.Id == tenant.UserId && !u.MustChangePassword).Join(db.Residents.Where(r => r.Status == "Active"), u => u.ResidentId, r => r.Id, (u, r) => r);
        return photos.Where(p => stay.Any(r => r.Room!.PropertyId == p.PropertyId && (p.Kind != "Room" || p.TargetId == r.RoomId))
            && (p.Kind != "Menu" || db.Records.Any(r => r.Id == p.TargetId && r.Module == "menu" && r.Status == "Published" && (r.PropertyId == null || r.PropertyId == p.PropertyId)))
            && (p.Kind != "Amenity" || db.Records.Any(r => r.Id == p.TargetId && r.Module == "amenities" && r.Status != "Archived" && r.Status != "Inactive" && (r.PropertyId == null || r.PropertyId == p.PropertyId))));
    }

    public IQueryable<PhotoRow> List(ListQuery query)
    {
        var photos = Visible();
        if (query.PropertyId is { } id) photos = photos.Where(p => p.PropertyId == id);
        if (query.Status is { Length: > 0 } kind) photos = photos.Where(p => p.Kind == kind);
        if (query.Term is { } term) photos = photos.Where(p => p.Caption.ToLower().Contains(term));
        return photos.OrderByDescending(x => x.Id).Select(x => new PhotoRow { Id = x.Id, PropertyId = x.PropertyId, Kind = x.Kind, TargetId = x.TargetId, Caption = x.Caption, IsPublic = x.IsPublic });
    }

    public async Task<byte[]> Read(int id, CancellationToken cancellationToken)
    {
        var photo = await Visible().Where(p => p.Id == id).Select(p => new { p.StorageKey, p.Jpeg }).SingleOrDefaultAsync(cancellationToken) ?? throw ApiException.NotFound("Photo not found.");
        return await files.Read(photo.StorageKey, photo.Jpeg, cancellationToken);
    }

    public async Task<int> Add(int propertyId, string kind, int? targetId, string? caption, IFormFile file, CancellationToken cancellationToken)
    {
        if (caption?.Trim().Length > 120 || file.Length is < 4 or > MaxBytes) throw ApiException.Invalid("Choose an optimized photo up to 512 KB.");
        if (!await db.Properties.AnyAsync(p => p.Id == propertyId && !p.IsArchived, cancellationToken)) throw ApiException.NotFound("Property not found.");
        var valid = kind switch
        {
            "Property" => targetId == null,
            "Room" => await db.Rooms.AnyAsync(r => r.PropertyId == propertyId && r.Id == targetId && !r.IsArchived, cancellationToken),
            "Menu" or "Amenity" => await db.Records.AnyAsync(r => r.Id == targetId && (r.PropertyId == null || r.PropertyId == propertyId)
                && r.Module == (kind == "Menu" ? "menu" : "amenities") && r.Status != "Archived", cancellationToken),
            _ => false
        };
        if (!valid) throw ApiException.Invalid("Choose an available item in this property.");
        using var stream = new MemoryStream();
        await file.CopyToAsync(stream, cancellationToken);
        var bytes = stream.ToArray();
        if (!FileRules.IsOptimizedJpeg(bytes)) throw ApiException.Invalid("Choose a valid JPEG with dimensions up to 1600 pixels.");

        var (key, inline) = await files.Save(tenant.TenantId, "photos", bytes, "image/jpeg", cancellationToken);
        await using var transaction = await db.BeginExclusive(tenant.TenantId, cancellationToken);
        if (await db.PropertyPhotos.CountAsync(cancellationToken) >= MaxPhotos) { await files.Discard(key); throw ApiException.Conflict("The gallery is full. Remove a photo to add another."); }
        try
        {
            await entitlements.RequireStorage(bytes.Length, ct: cancellationToken);
            var photo = new PropertyPhoto { SizeBytes = bytes.Length, PropertyId = propertyId, Kind = kind, TargetId = targetId, Caption = caption?.Trim() ?? "", Jpeg = inline, StorageKey = key };
            db.PropertyPhotos.Add(photo);
            db.AuditEntries.Add(new AuditEntry { UserId = tenant.UserId, Action = "Add photo", Entity = "photos", EntityId = propertyId, Details = kind });
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return photo.Id;
        }
        catch { await files.Discard(key); throw; }
    }

    public async Task SetPublic(int id, bool value)
    {
        var photo = await db.PropertyPhotos.SingleOrDefaultAsync(p => p.Id == id) ?? throw ApiException.NotFound("Photo not found.");
        photo.IsPublic = value;
        await db.SaveChangesAsync();
    }

    public async Task Remove(int id)
    {
        var photo = await db.PropertyPhotos.SingleOrDefaultAsync(p => p.Id == id) ?? throw ApiException.NotFound("Photo not found.");
        await db.Properties.Where(p => p.LogoPhotoId == id).ExecuteUpdateAsync(s => s.SetProperty(p => p.LogoPhotoId, (int?)null));
        db.PropertyPhotos.Remove(photo);
        db.AuditEntries.Add(new AuditEntry { UserId = tenant.UserId, Action = "Remove photo", Entity = "photos", EntityId = id });
        await db.SaveChangesAsync();
        await files.Discard(photo.StorageKey);
    }
}

public sealed class PhotoRow
{
    public int Id { get; init; }
    public int PropertyId { get; init; }
    public string Kind { get; init; } = "";
    public int? TargetId { get; init; }
    public string Caption { get; init; } = "";
    public bool IsPublic { get; init; }
}
public sealed record PhotoVisibility(bool IsPublic);
