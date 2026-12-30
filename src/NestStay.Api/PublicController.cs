using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api;

[ApiController, Route("api/public"), AllowAnonymous]
public sealed class PublicController(NestStayDbContext db) : ControllerBase
{
    [HttpGet("properties/{slug}")]
    public async Task<IActionResult> Property(string slug)
    {
        var tenant = await db.Tenants.AsNoTracking().SingleOrDefaultAsync(x => x.Slug == slug);
        if (tenant is null) return NotFound();
        var properties = await db.Properties.IgnoreQueryFilters().Where(x => x.TenantId == tenant.Id && !x.IsArchived).Select(x => new
        {
            x.Id, x.Name, x.Location, x.Gender,
            rooms = x.Rooms.Where(r => !r.IsArchived).Select(r => new { r.Number, r.Floor, r.Capacity, r.Rent, r.IsAc, available = r.Capacity - r.Residents.Count(y => y.Status == "Active") }).ToList()
        }).ToListAsync();
        return Ok(new { tenant = tenant.Name, slug = tenant.Slug, properties });
    }

    [HttpPost("properties/{slug}/enquiries")]
    public async Task<IActionResult> Enquiry(string slug, PublicEnquiry input)
    {
        var tenant = await db.Tenants.AsNoTracking().SingleOrDefaultAsync(x => x.Slug == slug);
        if (tenant is null) return NotFound();
        if (!ModelState.IsValid || string.IsNullOrWhiteSpace(input.Name) || string.IsNullOrWhiteSpace(input.Phone)) return BadRequest("Name and phone are required.");
        var property = await db.Properties.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.Id == input.PropertyId && x.TenantId == tenant.Id && !x.IsArchived);
        if (property is null) return BadRequest("Select an available property.");
        var record = new OperationalRecord { TenantId = tenant.Id, PropertyId = property.Id, Module = "bookings", Status = "New", RecordDate = DateOnly.FromDateTime(DateTime.UtcNow), DataJson = JsonSerializer.Serialize(new { name = input.Name.Trim(), phone = input.Phone.Trim(), email = input.Email?.Trim(), property = property.Name, sharing = input.Sharing, date = input.ExpectedJoiningDate }) };
        db.Records.Add(record); await db.SaveChangesAsync();
        return Accepted(new { reference = $"ENQ-{record.Id:D6}", message = "Your enquiry has been received." });
    }
}

public sealed record PublicEnquiry([Required, MaxLength(100)] string Name, [Required, MaxLength(30)] string Phone, [EmailAddress, MaxLength(256)] string? Email, int PropertyId, string? Sharing, DateOnly? ExpectedJoiningDate);
