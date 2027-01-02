using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Modules.Saas;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Residents;

// Collected: asked for when someone registers. The others are added by staff.
public sealed record DocumentKind(string Type, string Label, bool Enabled, bool Required, bool BuiltIn, bool Collected);
public sealed record DocumentKindInput(string Type, bool Enabled, bool Required);

public static partial class DocumentKinds
{
    static readonly DocumentKind[] Defaults =
    [
        new("Identity", "Identity proof", true, true, true, true), new("Photo", "Photograph", true, true, true, true), new("Address", "Address proof", true, false, true, true), new("Occupation", "Student or employment ID", true, false, true, true),
        new("Police verification", "Police verification acknowledgement", false, false, true, true), new("Supporting", "Supporting document", true, false, true, true), new("Agreement", "Rental agreement", true, false, true, false), new("Admission", "Admission form", true, false, true, false)
    ];
    [GeneratedRegex("^[A-Za-z][A-Za-z0-9 -]{1,39}$")] private static partial Regex Name();

    public static async Task<List<DocumentKind>> AllDocumentKinds(this NestStayDbContext db)
    {
        var rules = await db.DocumentRules.AsNoTracking().OrderBy(r => r.Id).ToListAsync();
        return Defaults.Select(d => rules.FirstOrDefault(r => r.DocumentType == d.Type) is { } rule ? d with { Enabled = rule.Enabled, Required = rule.Enabled && rule.Required && d.Collected } : d)
            .Concat(rules.Where(r => Defaults.All(d => d.Type != r.DocumentType)).Select(r => new DocumentKind(r.DocumentType, r.DocumentType, r.Enabled, r.Enabled && r.Required, false, true))).ToList();
    }

    public static async Task SaveDocumentKinds(this NestStayDbContext db, List<DocumentKindInput> input)
    {
        if (input.Count > 20 || input.Any(i => i.Type == null || !Name().IsMatch(i.Type.Trim())) || input.Select(i => i.Type.Trim().ToLowerInvariant()).Distinct().Count() != input.Count)
            throw ApiException.Invalid("Use up to 20 distinct names of 2 to 40 letters, numbers, spaces and hyphens.");
        if (!input.Any(i => i.Enabled)) throw ApiException.Invalid("Keep at least one kind of document.");
        var rules = await db.DocumentRules.ToListAsync();
        foreach (var item in input)
        {
            var rule = rules.FirstOrDefault(r => string.Equals(r.DocumentType, item.Type.Trim(), StringComparison.OrdinalIgnoreCase));
            if (rule == null) db.DocumentRules.Add(rule = new DocumentRule { DocumentType = Defaults.FirstOrDefault(d => string.Equals(d.Type, item.Type.Trim(), StringComparison.OrdinalIgnoreCase))?.Type ?? item.Type.Trim() });
            (rule.Enabled, rule.Required) = (item.Enabled, item.Required);
        }
        await db.SaveChangesAsync();
    }

    // Every private document a workspace stores, wherever it was uploaded from.
    public static async Task<long> DocumentBytes(this NestStayDbContext db, int tenantId, CancellationToken cancellationToken) =>
        (await db.ResidentDocuments.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).SumAsync(x => (long?)x.SizeBytes, cancellationToken) ?? 0)
        + (await db.OnboardingDocuments.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).SumAsync(x => (long?)x.SizeBytes, cancellationToken) ?? 0);

    public static async Task CheckDocumentSpace(this NestStayDbContext db, int tenantId, int residentId, long length, IConfiguration config, CancellationToken ct, EntitlementService entitlements)
    {
        var ceiling = await entitlements.RequireStorage(length, config.GetValue<long?>("Documents:TenantQuotaBytes"), 100L * 1024 * 1024, ct);
        var workspaceUsage = await db.DocumentBytes(tenantId, ct);
        var residentUsage = await db.ResidentDocuments.Where(x => x.ResidentId == residentId).SumAsync(x => (long?)x.SizeBytes, ct) ?? 0;
        if (workspaceUsage + length >= ceiling) throw ApiException.Conflict("Tenant document storage quota exceeded.");
        if (residentUsage + length >= (config.GetValue<long?>("Documents:ResidentQuotaBytes") ?? 25L * 1024 * 1024)) throw ApiException.Conflict("Resident document storage quota exceeded.");
    }
}
