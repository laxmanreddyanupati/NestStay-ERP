using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Files;
using NestStay.Api.Modules.Saas;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Residents;

public sealed class DocumentService(NestStayDbContext db, ITenantContext tenant, IConfiguration config, FileStore files, FileLinks links, EntitlementService entitlements)
{
    public const long MaxBytes = 10 * 1024 * 1024;
    static readonly HashSet<string> Types = ["image/jpeg", "image/png", "application/pdf"];

    bool IsManagement => tenant.Role is "Owner" or "Manager" or "SuperAdmin";

    // Staff reach residents in their properties. A resident reaches only their own record, after setting a password.
    async Task RequireAccess(int residentId)
    {
        var allowed = IsManagement
            ? await db.Residents.AnyAsync(x => x.Id == residentId)
            : tenant.Role == "Resident" && await db.Users.AnyAsync(x => x.Id == tenant.UserId && x.ResidentId == residentId && !x.MustChangePassword)
                && await db.Residents.AnyAsync(x => x.Id == residentId && x.Status == "Active");
        if (!allowed) throw ApiException.Forbidden();
    }

    public async Task<object> List(int residentId)
    {
        await RequireAccess(residentId);
        var history = (await db.DocumentEvents.AsNoTracking().Where(e => db.ResidentDocuments.Any(d => d.Id == e.DocumentId && d.ResidentId == residentId)).OrderBy(e => e.Id).Select(e => new { e.DocumentId, e.Status, e.Note, e.CreatedAt }).ToListAsync()).ToLookup(e => e.DocumentId);
        return (await db.ResidentDocuments.AsNoTracking().Where(x => x.ResidentId == residentId).OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
            .Select(x => new { x.Id, x.DocumentType, x.FileName, x.ContentType, x.SizeBytes, x.Status, x.VerificationNotes, x.CreatedAt, x.UploadedByUserId, x.IsCurrent, x.ReplacedDocumentId, x.ExpiresOn }).ToListAsync())
            .Select(x => new { x.Id, x.DocumentType, x.FileName, x.ContentType, x.SizeBytes, x.Status, x.VerificationNotes, x.CreatedAt, x.UploadedByUserId, x.IsCurrent, x.ReplacedDocumentId, x.ExpiresOn, history = history[x.Id].Select(e => new { e.Status, e.Note, e.CreatedAt }) });
    }

    // Current documents nobody has checked yet, oldest first.
    public IQueryable<PendingDocument> Pending(ListQuery query)
    {
        var rows = db.ResidentDocuments.AsNoTracking().Where(d => d.IsCurrent && d.Status == "Pending" && d.Resident!.Status == "Active");
        if (query.PropertyId is { } property) rows = rows.Where(d => d.Resident!.Room!.PropertyId == property);
        if (query.Term is { } term) rows = rows.Where(d => d.Resident!.Name.ToLower().Contains(term) || d.DocumentType.ToLower().Contains(term));
        return rows.OrderBy(d => d.Id).Select(d => new PendingDocument { Id = d.Id, ResidentId = d.ResidentId, Resident = d.Resident!.Name, Property = d.Resident.Room!.Property!.Name, Room = d.Resident.Room.Number, DocumentType = d.DocumentType, FileName = d.FileName, CreatedAt = d.CreatedAt });
    }

    public Task<List<DocumentKind>> Kinds() => db.AllDocumentKinds();
    public async Task<List<DocumentKind>> SaveKinds(List<DocumentKindInput> input) { await db.SaveDocumentKinds(input); return await Kinds(); }

    public async Task<object> Upload(int residentId, IFormFile? file, string kind, string? notes, DateOnly? expiresOn, CancellationToken cancellationToken)
    {
        await RequireAccess(residentId);
        if (tenant.Role == "Resident" && kind is "Agreement" or "Admission")
            throw ApiException.Invalid("Residents cannot replace signed admission documents.");
        if (file is null || file.Length == 0 || file.Length > MaxBytes || !Types.Contains(file.ContentType))
            throw ApiException.Invalid("Only non-empty JPG, PNG or PDF files up to 10 MB are accepted.");
        if (!(await db.AllDocumentKinds()).Any(k => k.Type == kind && k.Enabled)) throw ApiException.Invalid("Choose one of the kinds of document in use.");
        if (notes?.Length > 500) throw ApiException.Invalid("Use up to 500 characters for the note.");
        // Only staff set agreement expiry, because it drives the owner's renewal alerts.
        if (expiresOn != null && (kind != "Agreement" || !IsManagement)) throw ApiException.Invalid("An expiry date applies only to agreements uploaded by property staff.");
        using var stream = new MemoryStream();
        await file.CopyToAsync(stream, cancellationToken);
        var bytes = stream.ToArray();
        if (!FileRules.Matches(file.ContentType, bytes)) throw ApiException.Invalid("The file content does not match its declared format.");

        // Storage is an external resource. Save it before taking the workspace lock, then
        // re-check quotas under the lock and discard it if the database write loses a race.
        var (key, inline) = await files.Save(tenant.TenantId, "documents", bytes, file.ContentType, cancellationToken);
        try
        {
            await using var transaction = await db.BeginExclusive(tenant.TenantId, cancellationToken);
            await db.CheckDocumentSpace(tenant.TenantId, residentId, bytes.Length, config, cancellationToken, entitlements);
            var current = await db.ResidentDocuments.Where(x => x.ResidentId == residentId && x.DocumentType == kind && x.IsCurrent).OrderByDescending(x => x.Id).ToListAsync(cancellationToken);
            foreach (var old in current) old.IsCurrent = false;
            var document = new ResidentDocument
            {
                ResidentId = residentId, DocumentType = kind, FileName = FileRules.SafeName(file.FileName, file.ContentType), ContentType = file.ContentType, SizeBytes = bytes.Length,
                Content = inline, StorageKey = key, ExpiresOn = expiresOn, VerificationNotes = notes?.Trim() ?? "", UploadedByUserId = tenant.UserId, ReplacedDocumentId = current.FirstOrDefault()?.Id
            };
            db.ResidentDocuments.Add(document);
            await db.SaveChangesAsync(cancellationToken);
            db.DocumentEvents.Add(new DocumentEvent { DocumentId = document.Id, Status = "Pending", Note = "Uploaded", UserId = tenant.UserId });
            db.AuditEntries.Add(new AuditEntry { UserId = tenant.UserId, Action = "Upload", Entity = "documents", EntityId = document.Id, Details = kind });
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new { document.Id, document.DocumentType, document.FileName, document.Status, document.SizeBytes };
        }
        catch { await files.Discard(key); throw; }
    }

    public async Task<(byte[] Content, string Type, string Name)> Download(int id, CancellationToken cancellationToken)
    {
        var document = await db.ResidentDocuments.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, cancellationToken) ?? throw ApiException.NotFound("Document not found.");
        await RequireAccess(document.ResidentId);
        return (await files.Read(document.StorageKey, document.Content, cancellationToken), document.ContentType, document.FileName);
    }

    public async Task<FileLink> Link(int id, CancellationToken cancellationToken)
    {
        var owner = await db.ResidentDocuments.AsNoTracking().Where(x => x.Id == id).Select(x => (int?)x.ResidentId).SingleOrDefaultAsync(cancellationToken) ?? throw ApiException.NotFound("Document not found.");
        await RequireAccess(owner);
        db.AuditEntries.Add(new AuditEntry { UserId = tenant.UserId, Action = "Open link", Entity = "documents", EntityId = id });
        await db.SaveChangesAsync(cancellationToken);
        return await links.Create(tenant.TenantId, tenant.UserId, id, cancellationToken);
    }

    public async Task<object> Verify(int id, string status, string? notes)
    {
        if (status is not ("Verified" or "Rejected" or "Pending")) throw ApiException.Invalid("Choose Verified, Rejected or Pending.");
        if (notes?.Length > 500) throw ApiException.Invalid("Use up to 500 characters for the note.");
        if (status == "Rejected" && string.IsNullOrWhiteSpace(notes)) throw ApiException.Invalid("Give the reason, so the resident knows what to send instead.");
        var document = await db.ResidentDocuments.SingleOrDefaultAsync(x => x.Id == id) ?? throw ApiException.NotFound("Document not found.");
        if (document.DocumentType == "Agreement" && document.Status is "Issued" or "Acknowledged" or "Approved" or "Superseded")
            throw ApiException.Conflict("Generated agreements use resident acknowledgement and owner approval.");
        (document.Status, document.VerificationNotes) = (status, notes?.Trim() ?? "");
        (document.VerifiedAt, document.VerifiedByUserId) = (DateTimeOffset.UtcNow, tenant.UserId);
        db.DocumentEvents.Add(new DocumentEvent { DocumentId = id, Status = status, Note = document.VerificationNotes, UserId = tenant.UserId });
        db.AuditEntries.Add(new AuditEntry { UserId = tenant.UserId, Action = status, Entity = "documents", EntityId = id });
        await db.SaveChangesAsync();
        return new { document.Id, document.Status, document.VerificationNotes, document.VerifiedAt };
    }
}
