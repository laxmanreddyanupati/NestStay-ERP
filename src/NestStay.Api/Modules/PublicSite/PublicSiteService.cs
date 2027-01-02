using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Files;
using NestStay.Api.Modules.Bookings;
using NestStay.Api.Modules.Onboarding;
using NestStay.Api.Modules.Properties;
using NestStay.Api.Modules.Residents;
using NestStay.Api.Modules.Saas;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.PublicSite;

// A property's own website. Only a published property is found, and only the fields named here ever leave: no resident,
// no room number, no invoice, and no photo the owner has not approved.
public sealed class PublicSiteService(NestStayDbContext lookup, WorkspaceScopes scopes, Throttle throttle)
{
    async Task<(int Tenant, int Id)> Published(string slug)
    {
        var found = await lookup.Properties.IgnoreQueryFilters().AsNoTracking().Where(p => p.Slug == slug && p.IsPublished && !p.IsArchived).Select(p => new { p.TenantId, p.Id }).SingleOrDefaultAsync();
        if (found == null) throw ApiException.NotFound("This page is not available.");
        // A page nobody can answer enquiries from is not shown. It comes back with the plan; nothing about it is removed.
        await using var scope = scopes.For(found.TenantId);
        var plan = await scope.ServiceProvider.GetRequiredService<EntitlementService>().Current();
        return plan.Mode == AccessMode.Open && plan.Has("website") ? (found.TenantId, found.Id) : throw ApiException.NotFound("This page is not available.");
    }

    static string[] Parts(string list) => list.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    public async Task<object> Get(string slug, CancellationToken cancellationToken)
    {
        var (tenant, id) = await Published(slug);
        await using var scope = scopes.For(tenant);
        var db = scope.ServiceProvider.GetRequiredService<NestStayDbContext>();
        var p = await db.Properties.AsNoTracking().SingleAsync(x => x.Id == id, cancellationToken);
        var rooms = await db.Rooms.AsNoTracking().Where(r => r.PropertyId == id && !r.IsArchived).Select(r => new { r.Capacity, r.IsAc, r.Rent, r.Deposit, r.Amenities, Free = r.Capacity - r.Residents.Count(x => x.Status == "Active") - db.BedHolds.Count(h => h.RoomId == r.Id) }).ToListAsync(cancellationToken);
        var soon = (await scope.ServiceProvider.GetRequiredService<MoveService>().Vacancies(id, 30, cancellationToken)).Where(v => v.Confirmed && v.Date >= Clock.Today).GroupBy(v => (v.Sharing, v.IsAc)).ToDictionary(g => g.Key, g => (Count: g.Count(), First: g.Min(v => v.Date)));
        var phone = new string((p.WhatsApp == "" ? p.Phone : p.WhatsApp).Where(char.IsAsciiDigit).ToArray());
        return new
        {
            brand = await scope.ServiceProvider.GetRequiredService<BrandingService>().Public(cancellationToken), p.Name, type = p.Gender, p.Description, p.Phone, p.Email, whatsApp = phone.Length == 0 ? null : $"https://wa.me/{(phone.Length == 10 ? "91" + phone : phone)}", p.Address, p.City, p.State, p.Pincode, p.MapUrl, amenities = Parts(p.Amenities), p.Food, p.CheckInTime, p.CheckOutTime, p.NoticeDays,
            p.DepositPolicy, p.VisitorPolicy, p.HouseRules, faqs = PropertySetupService.Faqs(p.FaqJson), logo = await db.PropertyPhotos.Where(x => x.Id == p.LogoPhotoId && x.IsPublic).Select(x => (int?)x.Id).SingleOrDefaultAsync(cancellationToken),
            photos = await db.PropertyPhotos.AsNoTracking().Where(x => x.PropertyId == id && x.IsPublic && x.Id != p.LogoPhotoId).OrderByDescending(x => x.Kind == "Property").ThenBy(x => x.Id).Take(24).Select(x => new { x.Id, x.Kind, x.Caption }).ToListAsync(cancellationToken),
            categories = rooms.GroupBy(r => (r.Capacity, r.IsAc)).OrderBy(g => g.Key.Capacity).ThenBy(g => g.Key.IsAc).Select(g => new
            {
                name = RegistrationService.Category(g.Key.Capacity, g.Key.IsAc), sharing = g.Key.Capacity, g.Key.IsAc, rentFrom = g.Min(r => r.Rent), rentTo = g.Max(r => r.Rent), deposit = g.Any(r => r.Deposit > 0) ? g.Where(r => r.Deposit > 0).Min(r => r.Deposit) : g.Min(r => r.Rent) * p.DepositMonths,
                available = g.Sum(r => Math.Max(0, r.Free)), opening = soon.GetValueOrDefault((g.Key.Capacity, g.Key.IsAc)).Count, openingFrom = soon.TryGetValue((g.Key.Capacity, g.Key.IsAc), out var s) ? s.First : (DateOnly?)null,
                amenities = g.SelectMany(r => Parts(r.Amenities)).GroupBy(a => a, StringComparer.OrdinalIgnoreCase).OrderByDescending(a => a.Count()).Take(6).Select(a => a.Key)
            })
        };
    }

    public async Task<byte[]> Photo(string slug, int photoId, CancellationToken cancellationToken)
    {
        var (tenant, id) = await Published(slug);
        await using var scope = scopes.For(tenant);
        var photo = await scope.ServiceProvider.GetRequiredService<NestStayDbContext>().PropertyPhotos.AsNoTracking().Where(x => x.Id == photoId && x.PropertyId == id && x.IsPublic).Select(x => new { x.StorageKey, x.Jpeg }).SingleOrDefaultAsync(cancellationToken) ?? throw ApiException.NotFound("Photo not found.");
        return await scope.ServiceProvider.GetRequiredService<FileStore>().Read(photo.StorageKey, photo.Jpeg, cancellationToken);
    }

    public async Task<object> Request(string slug, SiteRequest input, string address, CancellationToken cancellationToken)
    {
        var (tenant, id) = await Published(slug);
        // People never see this field, so only an automated form filler writes in it. It is told nothing.
        if (!string.IsNullOrEmpty(input.Website)) return new { reference = BookingService.Reference(Random.Shared.Next(100_000, 999_999)), message = "Thank you. The property will contact you soon." };
        if (input.Seconds < 2) throw ApiException.Invalid("Please check your details and send the form again.");
        var phone = BookingService.PhoneKey(input.Phone);
        if (phone.Length != 10) throw ApiException.Invalid("Enter a 10 digit mobile number.");
        if (input.Date < Clock.Today || input.Date > Clock.Today.AddDays(365)) throw ApiException.Invalid("Choose a joining date within the next year.");
        if (input.Kind is not ("Enquiry" or "Visit" or "Booking")) throw ApiException.Invalid("Choose what you would like to do.");
        DateTimeOffset? visit = null;
        if (input.Kind == "Visit")
        {
            if (input.VisitAt is not { } at || at < DateTimeOffset.UtcNow || at > DateTimeOffset.UtcNow.AddDays(60) || at.ToOffset(TimeSpan.FromMinutes(330)).Hour is < 8 or > 20) throw ApiException.Invalid("Choose a visit time between 8 am and 8 pm in the next 60 days.");
            visit = at.ToUniversalTime();
        }
        if (input.Kind == "Booking" && (input.Date == null || string.IsNullOrWhiteSpace(input.Sharing))) throw ApiException.Invalid("Choose a room type and joining date to request a booking.");
        if (!throttle.TryTake($"site-address:{address}", 20, TimeSpan.FromHours(1)) || !throttle.TryTake($"site-phone:{id}:{phone}", 5, TimeSpan.FromDays(1))) throw ApiException.TooMany("You have sent several requests already. The property will contact you soon.");

        await using var scope = scopes.For(tenant);
        var db = scope.ServiceProvider.GetRequiredService<NestStayDbContext>();
        var bookings = scope.ServiceProvider.GetRequiredService<BookingService>();
        await using var work = await db.BeginExclusive(tenant, cancellationToken);
        // The same person asking again adds to their open enquiry instead of creating another.
        var record = await (from r in db.Records join b in db.Bookings on r.Id equals b.RecordId where r.Module == BookingStages.Module && r.PropertyId == id && b.PhoneKey == phone && BookingStages.Open.Contains(r.Status) orderby r.Id descending select r).FirstOrDefaultAsync(cancellationToken);
        var (isNew, from) = (record == null, record?.Status ?? "");
        if (record == null)
        {
            var data = new Dictionary<string, string> { ["name"] = input.Name.Trim(), ["phone"] = input.Phone.Trim(), ["property"] = await db.Properties.Where(p => p.Id == id).Select(p => p.Name).SingleAsync(cancellationToken) };
            if (!string.IsNullOrWhiteSpace(input.Email)) data["email"] = input.Email.Trim();
            if (!string.IsNullOrWhiteSpace(input.Sharing)) data["sharing"] = input.Sharing.Trim();
            if (input.Date is { } date) data["date"] = date.ToString("yyyy-MM-dd");
            if (!string.IsNullOrWhiteSpace(input.Message)) data["message"] = input.Message.Trim();
            db.Records.Add(record = new OperationalRecord { PropertyId = id, Module = BookingStages.Module, Status = "New", RecordDate = input.Date ?? Clock.Today, DataJson = JsonSerializer.Serialize(data) });
            await db.SaveChangesAsync(cancellationToken);
            db.Bookings.Add(new BookingDetail { RecordId = record.Id, PhoneKey = phone, EmailKey = input.Email?.Trim().ToLowerInvariant() ?? "", Source = "Website", Cooling = input.Cooling is "AC" or "Non-AC" ? input.Cooling : "", FollowUpOn = Clock.Today });
            await db.SaveChangesAsync(cancellationToken);
        }
        var detail = await db.Bookings.SingleAsync(b => b.RecordId == record.Id, cancellationToken);
        var note = input.Kind switch { "Visit" => $"Website: visit on {visit!.Value.ToOffset(TimeSpan.FromMinutes(330)):dd MMM yyyy, h:mm tt}", "Booking" => $"Website: booking request for {input.Sharing} from {input.Date:dd MMM yyyy}", _ => "Website enquiry" };
        if (visit != null)
        {
            (detail.VisitAt, detail.FollowUpOn) = (visit, DateOnly.FromDateTime(visit.Value.ToOffset(TimeSpan.FromMinutes(330)).DateTime));
            if (record.Status is "New" or "Contacted") record.Status = "Visit scheduled";
        }
        else detail.FollowUpOn = Clock.Today;
        bookings.Log(record, "Stage", string.IsNullOrWhiteSpace(input.Message) ? note : $"{note}. {input.Message.Trim()}", from, record.Status);
        db.Notifications.Add(new Notification { Category = "bookings", Title = input.Kind switch { "Visit" => "Visit booked online", "Booking" => "Booking request online", _ => "New online enquiry" }, Body = $"{BookingService.Reference(record.Id)}: {(isNew ? "a new lead" : "an existing lead")} from the property website." });
        await db.SaveChangesAsync(cancellationToken);
        await work.CommitAsync(cancellationToken);
        return new { reference = BookingService.Reference(record.Id), message = input.Kind == "Visit" ? "Your visit is booked. The property will contact you if anything changes." : "Thank you. The property will contact you soon." };
    }
}

public sealed record SiteRequest([Required, MaxLength(10)] string Kind, [Required, MaxLength(100)] string Name, [Required, MaxLength(30)] string Phone, [EmailAddress, MaxLength(256)] string? Email, [MaxLength(40)] string? Sharing, [MaxLength(10)] string? Cooling,
    DateOnly? Date, DateTimeOffset? VisitAt, [MaxLength(300)] string? Message, [MaxLength(200)] string? Website, int Seconds = 0);

[ApiController, Route("api/public/stays/{slug}"), AllowAnonymous]
public sealed class PublicSiteController(PublicSiteService site) : ControllerBase
{
    [EnableRateLimiting("public"), HttpGet] public async Task<IActionResult> Get(string slug, CancellationToken cancellationToken) => Ok(await site.Get(slug, cancellationToken));

    [EnableRateLimiting("public"), RetryOnConflict, HttpPost("requests")]
    public async Task<IActionResult> Send(string slug, SiteRequest input, CancellationToken cancellationToken) => Accepted(await site.Request(slug, input, HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown", cancellationToken));

    [EnableRateLimiting("public-files"), HttpGet("photos/{photoId:int}")]
    public async Task<IActionResult> Photo(string slug, int photoId, CancellationToken cancellationToken)
    {
        var content = await site.Photo(slug, photoId, cancellationToken);
        Response.Headers.CacheControl = "public, max-age=3600";
        Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
        return File(content, "image/jpeg");
    }
}

// Receipts for someone who has moved out. The property shares the link; its token is the only credential.
[ApiController, Route("api/public/receipts"), AllowAnonymous, EnableRateLimiting("public")]
public sealed class PublicReceiptsController(ResidentAccessService access) : ControllerBase
{
    const string Header = "X-Receipt-Token";
    [HttpGet] public async Task<IActionResult> List([FromHeader(Name = Header)] string? token) { Response.Headers.CacheControl = "no-store"; return Ok(await access.Receipts(token)); }

    [HttpGet("settlements/{id:int}")]
    public async Task<IActionResult> Settlement(int id, [FromHeader(Name = Header)] string? token, CancellationToken cancellationToken)
    {
        var (content, name) = await access.Settlement(token, id, cancellationToken);
        return FileRules.Private(Response, content, "application/pdf", name);
    }

    [HttpGet("{paymentId:int}")]
    public async Task<IActionResult> Receipt(int paymentId, [FromHeader(Name = Header)] string? token, CancellationToken cancellationToken)
    {
        var (content, name) = await access.Receipt(token, paymentId, cancellationToken);
        return FileRules.Private(Response, content, "application/pdf", name);
    }
}
