using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Modules.Bookings;
using NestStay.Api.Modules.Saas;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Operations;

// The only data visible without signing in. There is no tenant context here, so every query names the workspace itself.
public sealed class PublicService(NestStayDbContext db, Throttle throttle)
{
    async Task<Tenant> Workspace(string slug)
    {
        var found = await db.Tenants.AsNoTracking().SingleOrDefaultAsync(x => x.Slug == slug && x.Slug != "platform");
        // Enquiries are taken only by a business that can answer them.
        var open = found != null && EntitlementService.Describe(await db.TenantProfiles.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(p => p.TenantId == found.Id), await db.Subscriptions.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(s => s.TenantId == found.Id)).Mode == AccessMode.Open;
        return open ? found! : throw ApiException.NotFound("Property page not found.");
    }

    public async Task<object> Listing(string slug)
    {
        var tenant = await Workspace(slug);
        var properties = await db.Properties.IgnoreQueryFilters().AsNoTracking().Where(x => x.TenantId == tenant.Id && !x.IsArchived).OrderBy(x => x.Name).Select(x => new
        {
            x.Id, x.Name, x.Location, x.Gender, site = x.IsPublished ? x.Slug : null,
            rooms = x.Rooms.Where(r => !r.IsArchived).OrderBy(r => r.Number).Select(r => new
            {
                r.Capacity, r.Rent, r.IsAc,
                // Reserved and blocked beds are not on offer.
                available = r.Capacity - r.Residents.Count(y => y.Status == "Active") - db.BedHolds.Count(h => h.TenantId == tenant.Id && h.RoomId == r.Id && (h.ExpiresAt == null || h.ExpiresAt > DateTimeOffset.UtcNow))
            }).ToList()
        }).ToListAsync();
        return new { tenant = tenant.Name, slug = tenant.Slug, properties };
    }

    public async Task<object> Enquire(string slug, PublicEnquiry input, string address)
    {
        var tenant = await Workspace(slug);
        // The same rules as on a property's own page. People never see the first field, so only a form filler writes in it.
        if (!string.IsNullOrEmpty(input.Website)) return new { reference = BookingService.Reference(Random.Shared.Next(100_000, 999_999)), message = "Your enquiry has been received." };
        if (input.Seconds < 2) throw ApiException.Invalid("Please check your details and send the form again.");
        if (string.IsNullOrWhiteSpace(input.Name) || string.IsNullOrWhiteSpace(input.Phone)) throw ApiException.Invalid("Name and phone are required.");
        if (input.ExpectedJoiningDate < Clock.Today) throw ApiException.Invalid("Choose a joining date from today onwards.");
        var property = await db.Properties.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.Id == input.PropertyId && x.TenantId == tenant.Id && !x.IsArchived) ?? throw ApiException.Invalid("Select an available property.");
        var phone = BookingService.PhoneKey(input.Phone);
        if (!throttle.TryTake($"site-address:{address}", 20, TimeSpan.FromHours(1)) || !throttle.TryTake($"site-phone:{property.Id}:{phone}", 5, TimeSpan.FromDays(1))) throw ApiException.TooMany("You have sent several requests already. The property will contact you soon.");
        var data = new Dictionary<string, string> { ["name"] = input.Name.Trim(), ["phone"] = input.Phone.Trim(), ["property"] = property.Name };
        if (!string.IsNullOrWhiteSpace(input.Email)) data["email"] = input.Email.Trim();
        if (!string.IsNullOrWhiteSpace(input.Sharing)) data["sharing"] = input.Sharing.Trim();
        if (input.ExpectedJoiningDate is { } date) data["date"] = date.ToString("yyyy-MM-dd");
        var record = new OperationalRecord { TenantId = tenant.Id, PropertyId = property.Id, Module = "bookings", Status = "New", RecordDate = input.ExpectedJoiningDate ?? Clock.Today, DataJson = JsonSerializer.Serialize(data) };
        db.Records.Add(record);
        await db.SaveAcrossWorkspaces();
        db.Bookings.Add(new BookingDetail { TenantId = tenant.Id, RecordId = record.Id, PhoneKey = BookingService.PhoneKey(input.Phone), EmailKey = input.Email?.Trim().ToLowerInvariant() ?? "", Source = "Website" });
        db.RecordEvents.Add(new RecordEvent { TenantId = tenant.Id, RecordId = record.Id, Kind = "Stage", ToStatus = "New", Note = "Website enquiry" });
        await db.SaveAcrossWorkspaces();
        return new { reference = $"ENQ-{record.Id:D6}", message = "Your enquiry has been received." };
    }
}
