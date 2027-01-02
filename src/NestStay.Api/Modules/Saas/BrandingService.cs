using System.ComponentModel.DataAnnotations;
using System.Net.Mail;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Files;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Saas;

public sealed record BrandInput([MaxLength(60)] string? Name, [MaxLength(7)] string? Color, [MaxLength(7)] string? Accent, [MaxLength(200)] string? Footer, [MaxLength(256)] string? SupportEmail, [MaxLength(30)] string? SupportPhone);
public sealed record DomainInput([MaxLength(200)] string? Domain);

// A business's own name, logo and colours. They are kept when a plan stops including them, and simply not used until it does again.
public sealed partial class BrandingService(NestStayDbContext db, ITenantContext tenant, EntitlementService entitlements, FileStore files, AuditScope audit)
{
    public const int MaxLogoBytes = 300 * 1024;
    [GeneratedRegex(@"^(?=.{4,200}$)([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]{2,24}$")] private static partial Regex DomainName();

    public async Task<Brand> Current(CancellationToken ct = default)
    {
        var business = await db.Tenants.Where(t => t.Id == tenant.TenantId).Select(t => t.Name).SingleOrDefaultAsync(ct) ?? "NestStay";
        if (!await entitlements.Has(PlanCatalog.WhiteLabel, ct)) return new(business);
        var p = await db.TenantProfiles.AsNoTracking().Select(x => new { x.BrandName, x.BrandColor, x.AccentColor, x.BrandFooter, x.SupportEmail, x.SupportPhone }).SingleOrDefaultAsync(ct);
        return p == null || p.BrandName == "" ? new(business) : new(p.BrandName, p.BrandColor == "" ? Brand.Green : p.BrandColor, p.AccentColor == "" ? Brand.Gold : p.AccentColor, p.BrandFooter, p.SupportEmail, p.SupportPhone, true);
    }

    // For documents. Without white-label they keep the NestStay heading they always had.
    public async Task<Brand> ForDocuments(CancellationToken ct = default) => await Current(ct) is { Own: true } own ? own : Brand.NestStay;

    public async Task<object> Public(CancellationToken ct)
    {
        var (brand, logo) = (await Current(ct), await db.TenantProfiles.Where(p => p.LogoType != "").Select(p => (DateTimeOffset?)p.CreatedAt).AnyAsync(ct));
        return new { brand.Name, brand.Color, brand.Accent, brand.Footer, brand.Email, brand.Phone, own = brand.Own, logo = brand.Own && logo };
    }

    public async Task<object> Settings(CancellationToken ct)
    {
        var p = await db.TenantProfiles.AsNoTracking().SingleAsync(ct);
        return new
        {
            name = p.BrandName, color = p.BrandColor, accent = p.AccentColor, footer = p.BrandFooter, p.SupportEmail, p.SupportPhone, logo = p.LogoType != "", included = await entitlements.Has(PlanCatalog.WhiteLabel, ct),
            domain = new { name = p.CustomDomain, included = await entitlements.Has(PlanCatalog.CustomDomain, ct), record = p.CustomDomain == null ? null : $"_neststay.{p.CustomDomain}", value = p.DomainToken, verifiedAt = p.DomainVerifiedAt }
        };
    }

    public async Task Save(BrandInput input, CancellationToken ct)
    {
        await entitlements.Require(PlanCatalog.WhiteLabel, ct);
        static string Plain(string? text) => (text ?? "").Trim();
        var (name, color, accent, footer, email, phone) = (Plain(input.Name), Plain(input.Color).ToUpperInvariant(), Plain(input.Accent).ToUpperInvariant(), Plain(input.Footer), Plain(input.SupportEmail), Plain(input.SupportPhone));
        // Everything is escaped where it is shown. These never belong in a name, so they are refused here as well.
        if (new[] { name, footer }.Any(t => t.IndexOfAny(['<', '>', '{', '}']) >= 0 || t.Any(char.IsControl))) throw ApiException.Invalid("Use plain text for the name and footer.");
        if (color != "" && !Brand.IsColor(color) || accent != "" && !Brand.IsColor(accent)) throw ApiException.Invalid("Enter colours like #123D32.");
        var (main, second) = (color == "" ? Brand.Green : color, accent == "" ? Brand.Gold : accent);
        if (Brand.Contrast(main, "#FFFFFF") < 4.5) throw ApiException.Invalid("White text would be hard to read on this main colour. Choose a darker one.");
        if (Brand.Contrast(second, main) < 3) throw ApiException.Invalid("The accent colour is too close to the main colour. Choose one that stands out more.");
        if (email != "" && !(MailAddress.TryCreate(email, out var address) && address.Address == email)) throw ApiException.Invalid("Enter a valid support email address.");
        if (phone != "" && !phone.All(c => char.IsAsciiDigit(c) || c is '+' or '-' or ' ')) throw ApiException.Invalid("Enter a valid support phone number.");
        var p = await db.TenantProfiles.SingleAsync(ct);
        (p.BrandName, p.BrandColor, p.AccentColor, p.BrandFooter, p.SupportEmail, p.SupportPhone) = (name, color, accent, footer, email, phone);
        audit.Details = name;
        await db.SaveChangesAsync(ct);
    }

    public async Task SaveLogo(IFormFile? file, CancellationToken ct)
    {
        if (file is not { Length: > 0 and <= MaxLogoBytes } || file.ContentType is not ("image/png" or "image/jpeg")) throw ApiException.Invalid("Choose a PNG or JPG logo up to 300 KB.");
        using var stream = new MemoryStream();
        await file.CopyToAsync(stream, ct);
        var bytes = stream.ToArray();
        // An SVG can carry a script, so only real pictures are accepted, whatever the file calls itself.
        if (!FileRules.Matches(file.ContentType, bytes)) throw ApiException.Invalid("Choose a PNG or JPG logo up to 300 KB.");
        var (key, inline) = await files.Save(tenant.TenantId, "brand", bytes, file.ContentType, ct);
        string? old;
        try
        {
            await using var transaction = await db.BeginExclusive(tenant.TenantId, ct);
            await entitlements.RequireStorage(bytes.Length, ct: ct);
            var p = await db.TenantProfiles.SingleAsync(ct);
            old = p.LogoKey;
            (p.LogoKey, p.Logo, p.LogoType) = (key, inline, file.ContentType);
            db.AuditEntries.Add(new AuditEntry { UserId = tenant.UserId, Action = "Change logo", Entity = "account" });
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch { await files.Discard(key); throw; }
        if (old != null) await files.Discard(old);
    }

    public async Task<(byte[] Content, string Type)> Logo(CancellationToken ct)
    {
        var p = await db.TenantProfiles.AsNoTracking().Where(x => x.LogoType != "").Select(x => new { x.LogoKey, x.Logo, x.LogoType }).SingleOrDefaultAsync(ct) ?? throw ApiException.NotFound("No logo.");
        return (await files.Read(p.LogoKey, p.Logo, ct), p.LogoType);
    }

    // Only remembers the name and the value to publish. Nothing here changes any DNS record, and no page is served on the domain
    // until the platform's team has checked it and set it up.
    public async Task SaveDomain(DomainInput input, CancellationToken ct)
    {
        await entitlements.Require(PlanCatalog.CustomDomain, ct);
        var domain = input.Domain?.Trim().TrimEnd('.').ToLowerInvariant();
        if (string.IsNullOrEmpty(domain)) domain = null;
        else if (!DomainName().IsMatch(domain)) throw ApiException.Invalid("Enter a domain like stay.example.com.");
        if (domain != null && await db.TenantProfiles.IgnoreQueryFilters().AnyAsync(x => x.CustomDomain == domain && x.DomainVerifiedAt != null && x.TenantId != tenant.TenantId, ct)) throw ApiException.Conflict("This domain is already in use.");
        var p = await db.TenantProfiles.SingleAsync(ct);
        if (p.CustomDomain == domain) return;
        (p.CustomDomain, p.DomainVerifiedAt) = (domain, null);
        audit.Details = domain ?? "removed";
        await db.SaveChangesAsync(ct);
    }
}
