using Microsoft.EntityFrameworkCore;
using NestStay.Api.Modules.Residents;
using NestStay.Api.Modules.Saas;
using NestStay.Application;
using NestStay.Infrastructure;

namespace NestStay.Api.Files;

// How much a workspace stores, and whether the files and the records that refer to them still agree. Changes nothing.
public sealed class StorageReport(NestStayDbContext db, ITenantContext tenant, IConfiguration config, IServiceProvider services, EntitlementService entitlements)
{
    const int Most = 20000, Examples = 10;

    public async Task<object> Get(CancellationToken ct)
    {
        var used = new List<(string Name, int Files, long Bytes)>();
        async Task Count(string name, IQueryable<long> sizes) { if (await sizes.CountAsync(ct) is > 0 and var files) used.Add((name, files, await sizes.SumAsync(ct))); }
        await Count("Resident documents", db.ResidentDocuments.Select(d => d.SizeBytes));
        await Count("Registration documents", db.OnboardingDocuments.Where(d => d.SizeBytes > 0).Select(d => d.SizeBytes));
        foreach (var kind in await db.Attachments.Select(a => a.OwnerType).Distinct().OrderBy(k => k).ToListAsync(ct))
            await Count("Attachments: " + kind, db.Attachments.Where(a => a.OwnerType == kind).Select(a => a.SizeBytes));
        var photos = await db.PropertyPhotos.CountAsync(ct);

        var provider = services.GetService<IFileStorage>();
        var kept = await db.ResidentDocuments.Where(d => d.StorageKey != null).Select(d => d.StorageKey!)
            .Concat(db.OnboardingDocuments.Where(d => d.StorageKey != null).Select(d => d.StorageKey!))
            .Concat(db.Attachments.Where(a => a.StorageKey != null).Select(a => a.StorageKey!))
            .Concat(db.PropertyPhotos.Where(p => p.StorageKey != null).Select(p => p.StorageKey!)).ToListAsync(ct);
        var known = kept.ToHashSet();
        var found = provider == null ? [] : await provider.List($"{FileStore.Root}{tenant.TenantId}/", Most + 1, ct);
        var complete = found.Count <= Most;
        // An upload writes its file before its record, so a new file without one is not yet an orphan.
        var settled = DateTimeOffset.UtcNow.AddHours(-1);
        var orphans = found.Where(f => !known.Contains(f.Key) && f.ModifiedAt < settled).ToList();
        var here = found.Select(f => f.Key).ToHashSet();
        var missing = complete && provider != null ? kept.Where(k => !here.Contains(k)).ToList() : [];
        return new
        {
            provider = config["Storage:Provider"] ?? "Database", photos,
            categories = used.Select(u => new { u.Name, u.Files, u.Bytes }), bytes = used.Sum(u => u.Bytes),
            documentBytes = await db.DocumentBytes(tenant.TenantId, ct), documentLimit = await entitlements.DocumentLimit(config.GetValue<long?>("Documents:TenantQuotaBytes"), 100L * 1024 * 1024, ct),
            stored = new { files = found.Count, bytes = found.Sum(f => f.SizeBytes), complete },
            orphans = new { count = orphans.Count, bytes = orphans.Sum(o => o.SizeBytes), examples = orphans.Take(Examples).Select(o => o.Key) },
            missing = new { count = missing.Count, examples = missing.Take(Examples) },
            scanning = services.GetRequiredService<IFileScanner>().Configured
        };
    }
}
