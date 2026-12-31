using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api;

[ApiController, Route("api/resident-documents"), Authorize]
public sealed class ResidentDocumentsController(NestStayDbContext db, IConfiguration config) : ControllerBase
{
    const long MaxFileBytes = 10 * 1024 * 1024;
    static readonly HashSet<string> Types = ["image/jpeg", "image/png", "application/pdf"];
    static readonly HashSet<string> Kinds = ["Photo", "Identity", "Agreement", "Admission", "Supporting"];

    [HttpGet("resident/{residentId:int}")]
    public async Task<IActionResult> List(int residentId)
    {
        if (!await CanAccess(residentId)) return Forbid();
        return Ok(await db.ResidentDocuments.Where(x => x.ResidentId == residentId).OrderByDescending(x => x.CreatedAt).Select(x => new { x.Id, x.DocumentType, x.FileName, x.ContentType, x.SizeBytes, x.Status, x.VerificationNotes, x.CreatedAt, x.UploadedByUserId, x.IsCurrent, x.ReplacedDocumentId }).ToListAsync());
    }

    [HttpPost("resident/{residentId:int}")]
    [RequestSizeLimit(MaxFileBytes + 1024 * 1024)]
    public async Task<IActionResult> Upload(int residentId, [FromForm] IFormFile file, [FromForm] string documentType = "Supporting", [FromForm] string? notes = null)
    {
        if (!await CanAccess(residentId)) return Forbid();
        if (file is null || file.Length == 0 || file.Length > MaxFileBytes || !Types.Contains(file.ContentType) || !Kinds.Contains(documentType)) return BadRequest("Only non-empty JPG, PNG or PDF files up to 10 MB are accepted.");
        var resident = await db.Residents.SingleOrDefaultAsync(x => x.Id == residentId);
        if (resident is null) return NotFound();
        var tenantQuota = config.GetValue<long?>("Documents:TenantQuotaBytes") ?? 100L * 1024 * 1024;
        var residentQuota = config.GetValue<long?>("Documents:ResidentQuotaBytes") ?? 25L * 1024 * 1024;
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        var tenantUsage = await db.ResidentDocuments.Where(x => x.TenantId == resident.TenantId).SumAsync(x => (long?)x.SizeBytes) ?? 0;
        var residentUsage = await db.ResidentDocuments.Where(x => x.ResidentId == residentId).SumAsync(x => (long?)x.SizeBytes) ?? 0;
        if (tenantUsage + file.Length > tenantQuota) return Conflict("Tenant document storage quota exceeded.");
        if (residentUsage + file.Length > residentQuota) return Conflict("Resident document storage quota exceeded.");
        var current = await db.ResidentDocuments.Where(x => x.ResidentId == residentId && x.DocumentType == documentType && x.IsCurrent).ToListAsync();
        foreach (var old in current) old.IsCurrent = false;
        await using var stream = new MemoryStream(); await file.CopyToAsync(stream); var bytes = stream.ToArray();
        if (!ValidSignature(file.ContentType, bytes)) return BadRequest("The file content does not match its declared format.");
        var doc = new ResidentDocument { ResidentId = residentId, DocumentType = documentType, FileName = Path.GetFileName(file.FileName), ContentType = file.ContentType, SizeBytes = file.Length, Content = bytes, VerificationNotes = notes?.Trim() ?? "", UploadedByUserId = CurrentUserId() };
        if (current.Count > 0) doc.ReplacedDocumentId = current[0].Id;
        db.ResidentDocuments.Add(doc); await db.SaveChangesAsync(); await transaction.CommitAsync();
        return Created($"/api/resident-documents/{doc.Id}", new { doc.Id, doc.DocumentType, doc.FileName, doc.Status, doc.SizeBytes });
    }

    [HttpGet("{id:int}/download")]
    public async Task<IActionResult> Download(int id)
    {
        var doc = await db.ResidentDocuments.SingleOrDefaultAsync(x => x.Id == id);
        if (doc is null) return NotFound();
        if (!await CanAccess(doc.ResidentId)) return Forbid();
        return File(doc.Content, doc.ContentType, doc.FileName, enableRangeProcessing: false);
    }

    [HttpPatch("{id:int}/verify")]
    public async Task<IActionResult> Verify(int id, DocumentVerification input)
    {
        if (!IsManagement()) return Forbid();
        var doc = await db.ResidentDocuments.SingleOrDefaultAsync(x => x.Id == id);
        if (doc is null) return NotFound();
        doc.Status = input.Status is "Verified" or "Rejected" ? input.Status : "Pending"; doc.VerificationNotes = input.Notes?.Trim() ?? ""; doc.VerifiedAt = DateTimeOffset.UtcNow; doc.VerifiedByUserId = CurrentUserId();
        await db.SaveChangesAsync(); return Ok(new { doc.Id, doc.Status, doc.VerificationNotes, doc.VerifiedAt });
    }

    async Task<bool> CanAccess(int residentId, bool managementOnly = false)
    {
        var user = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!int.TryParse(user, out var uid)) return false;
        if (IsManagement()) return await db.Residents.AnyAsync(x => x.Id == residentId);
        return !managementOnly && User.IsInRole("Resident") && await db.Users.AnyAsync(x => x.Id == uid && x.ResidentId == residentId && !x.MustChangePassword)
            && await db.Residents.AnyAsync(x => x.Id == residentId && x.Status == "Active");
    }
    bool IsManagement() => User.IsInRole("Owner") || User.IsInRole("Manager") || User.IsInRole("SuperAdmin");
    int? CurrentUserId() => int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
    internal static bool ValidSignature(string type, byte[] b) => type switch { "application/pdf" => b.Length >= 5 && b[0] == 0x25 && b[1] == 0x50 && b[2] == 0x44 && b[3] == 0x46 && b[4] == 0x2D, "image/png" => b.Length >= 8 && b.Take(8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }), "image/jpeg" => b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF, _ => false };
}
public sealed record DocumentVerification(string Status, string? Notes);
