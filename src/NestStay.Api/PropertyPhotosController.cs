using System.Buffers.Binary;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api;

[ApiController, Route("api/property-photos"), Authorize(Roles = "Owner,SuperAdmin,Resident")]
public sealed class PropertyPhotosController(NestStayDbContext db) : ControllerBase
{
    const int MaxBytes = 512 * 1024;
    IQueryable<PropertyPhoto> Visible()
    {
        var photos = db.PropertyPhotos.AsNoTracking();
        if (!User.IsInRole("Resident")) return photos;
        var uid = int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var stay = db.Users.Where(u => u.Id == uid && !u.MustChangePassword)
            .Join(db.Residents.Where(r => r.Status == "Active"), u => u.ResidentId, r => r.Id, (u,r) => r);
        return photos.Where(p => stay.Any(r => r.Room!.PropertyId == p.PropertyId && (p.Kind != "Room" || p.TargetId == r.RoomId))
            && (p.Kind != "Menu" || db.Records.Any(r => r.Id == p.TargetId && r.Module == "menu" && r.Status == "Published" && (r.PropertyId == null || r.PropertyId == p.PropertyId)))
            && (p.Kind != "Amenity" || db.Records.Any(r => r.Id == p.TargetId && r.Module == "amenities" && r.Status != "Archived" && r.Status != "Inactive" && (r.PropertyId == null || r.PropertyId == p.PropertyId))));
    }

    [HttpGet]
    public async Task<IActionResult> List() => Ok(await Visible().OrderByDescending(x => x.Id)
        .Select(x => new { x.Id, x.PropertyId, x.Kind, x.TargetId, x.Caption }).ToListAsync());

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Read(int id)
    {
        var bytes = await Visible().Where(p => p.Id == id).Select(p => p.Jpeg).SingleOrDefaultAsync();
        if (bytes == null) return NotFound();
        Response.Headers.CacheControl = "private, no-store";
        Response.Headers.XContentTypeOptions = "nosniff";
        return File(bytes, "image/jpeg");
    }

    [HttpPost, Authorize(Roles = "Owner,SuperAdmin"), RequestSizeLimit(MaxBytes + 32 * 1024)]
    public async Task<IActionResult> Upload([FromForm] int propertyId, [FromForm] string kind, [FromForm] int? targetId,
        [FromForm] string caption, [FromForm] IFormFile file)
    {
        if (string.IsNullOrWhiteSpace(caption) || caption.Trim().Length > 120 || file.Length is < 4 or > MaxBytes)
            return BadRequest("A caption and an optimized photo up to 512 KB are required.");
        if (!await db.Properties.AnyAsync(p => p.Id == propertyId && !p.IsArchived)) return NotFound();
        bool valid = kind switch
        {
            "Property" => targetId == null,
            "Room" => await db.Rooms.AnyAsync(r => r.PropertyId == propertyId && r.Id == targetId && !r.IsArchived),
            "Menu" or "Amenity" => await db.Records.AnyAsync(r => r.Id == targetId && (r.PropertyId == null || r.PropertyId == propertyId)
                && r.Module == (kind == "Menu" ? "menu" : "amenities") && r.Status != "Archived"),
            _ => false
        };
        if (!valid) return BadRequest("Choose an available item in this property.");
        await using var stream = new MemoryStream();
        await file.CopyToAsync(stream);
        var bytes = stream.ToArray();
        if (!IsOptimizedJpeg(bytes)) return BadRequest("Choose a valid JPEG with dimensions up to 1600 pixels.");
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        if (await db.PropertyPhotos.CountAsync() >= 200) return Conflict("The gallery is full. Remove a photo to add another.");
        var photo = new PropertyPhoto { PropertyId = propertyId, Kind = kind, TargetId = targetId, Caption = caption.Trim(), Jpeg = bytes };
        db.PropertyPhotos.Add(photo);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return Created($"/api/property-photos/{photo.Id}", new { photo.Id });
    }

    static bool IsOptimizedJpeg(byte[] data)
    {
        if (data[0] != 255 || data[1] != 216 || data[^2] != 255 || data[^1] != 217) return false;
        for (int i = 2; i + 8 < data.Length && data[i] == 255;)
        {
            int marker = data[i + 1], size = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(i + 2));
            if (size < 2 || i + 2 + size > data.Length) return false;
            if (marker is 192 or 193 or 194)
            {
                if (size < 8) return false;
                int height = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(i + 5)), width = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(i + 7));
                return width is > 0 and <= 1600 && height is > 0 and <= 1600;
            }
            i += 2 + size;
        }
        return false;
    }

    [HttpDelete("{id:int}"), Authorize(Roles = "Owner,SuperAdmin")]
    public async Task<IActionResult> Delete(int id)
    {
        var photo = await db.PropertyPhotos.SingleOrDefaultAsync(p => p.Id == id);
        if (photo == null) return NotFound();
        db.PropertyPhotos.Remove(photo);
        await db.SaveChangesAsync();
        return NoContent();
    }
}
