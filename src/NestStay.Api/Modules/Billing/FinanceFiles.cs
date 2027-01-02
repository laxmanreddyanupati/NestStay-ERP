using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Files;
using NestStay.Api.Modules.Saas;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Billing;

// Proof kept with an entry: a photo of the meter, or the bill for an expense. Access follows the entry it belongs to.
public sealed class FinanceFiles(NestStayDbContext db, ITenantContext tenant, FileStore files, EntitlementService entitlements)
{
    public const string Meter = "meter", Expense = "expense", Work = "work", Asset = "asset", Inspection = "inspection", Order = "workorder", Bill = "vendorbill";
    public const int MaxBytes = 5 * 1024 * 1024, MaxFiles = 5;

    async Task Require(string kind, int id, CancellationToken cancellationToken)
    {
        if (!await (kind switch
        {
            Meter => db.MeterReadings.AnyAsync(r => r.Id == id, cancellationToken), Asset => db.Assets.AnyAsync(a => a.Id == id, cancellationToken), Inspection => db.RoomInspections.AnyAsync(i => i.Id == id, cancellationToken), Order => db.WorkOrders.AnyAsync(w => w.Id == id, cancellationToken), Bill => db.VendorBills.AnyAsync(b => b.Id == id, cancellationToken),
            Work => db.Records.AnyAsync(r => r.Id == id && (r.Module == "housekeeping" || r.Module == "servicing" || r.Module == "tasks" || r.Module == "laundry"), cancellationToken),
            _ => db.Records.AnyAsync(r => r.Id == id && (r.Module == "expenses" || r.Module == "income"), cancellationToken)
        })) throw ApiException.NotFound("Entry not found.");
    }

    public async Task<object> Add(string kind, int id, IFormFile? file, CancellationToken cancellationToken, string? stage = null)
    {
        if (stage is not (null or "" or "Before" or "After")) throw ApiException.Invalid("Choose before or after.");
        await Require(kind, id, cancellationToken);
        if (file is not { Length: > 0 and <= MaxBytes }) throw ApiException.Invalid("Choose a JPG, PNG or PDF file up to 5 MB.");
        using var stream = new MemoryStream();
        await file.CopyToAsync(stream, cancellationToken);
        var bytes = stream.ToArray();
        if (!FileRules.Matches(file.ContentType, bytes)) throw ApiException.Invalid("Choose a JPG, PNG or PDF file up to 5 MB.");
        if (await db.Attachments.CountAsync(a => a.OwnerType == kind && a.OwnerId == id && a.Stage == (stage ?? ""), cancellationToken) >= MaxFiles) throw ApiException.Conflict($"Keep up to {MaxFiles} files with one entry.");
        var (key, inline) = await files.Save(tenant.TenantId, kind + "s", bytes, file.ContentType, cancellationToken);
        var saved = new Attachment { OwnerType = kind, OwnerId = id, FileName = FileRules.SafeName(file.FileName, file.ContentType), ContentType = file.ContentType, SizeBytes = bytes.Length, StorageKey = key, Content = inline, UploadedByUserId = tenant.UserId, Stage = stage ?? "" };
        try
        {
            await using var transaction = db.Database.CurrentTransaction == null ? await db.BeginExclusive(tenant.TenantId, cancellationToken) : null;
            await entitlements.RequireStorage(bytes.Length, ct: cancellationToken);
            db.Attachments.Add(saved);
            await db.SaveChangesAsync(cancellationToken);
            if (transaction != null) await transaction.CommitAsync(cancellationToken);
        }
        catch { await files.Discard(key); throw; }
        return new { saved.Id, saved.FileName, saved.ContentType, saved.SizeBytes, saved.Stage };
    }

    public async Task<object> List(string kind, int id, CancellationToken cancellationToken)
    {
        await Require(kind, id, cancellationToken);
        return await db.Attachments.AsNoTracking().Where(a => a.OwnerType == kind && a.OwnerId == id).OrderBy(a => a.Id).Select(a => new { a.Id, a.FileName, a.ContentType, a.SizeBytes, a.Stage, a.CreatedAt }).ToListAsync(cancellationToken);
    }

    public async Task<(byte[] Content, string Type, string Name)> Read(string kind, int id, int fileId, CancellationToken cancellationToken)
    {
        await Require(kind, id, cancellationToken);
        var file = await db.Attachments.AsNoTracking().SingleOrDefaultAsync(a => a.Id == fileId && a.OwnerType == kind && a.OwnerId == id, cancellationToken) ?? throw ApiException.NotFound("File not found.");
        return (await files.Read(file.StorageKey, file.Content, cancellationToken), file.ContentType, file.FileName);
    }
}
