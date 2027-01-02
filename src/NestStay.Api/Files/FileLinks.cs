using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Infrastructure;

namespace NestStay.Api.Files;

public sealed record FileLink(string Url, DateTimeOffset ExpiresAt);

// An address that opens one private document for two minutes, for a viewer that cannot send a sign-in.
// Whoever makes one has already passed the document's own access check.
public sealed class FileLinks(NestStayDbContext db, WorkspaceScopes scopes, FileStore files, IDataProtectionProvider protection)
{
    public static readonly TimeSpan Life = TimeSpan.FromMinutes(2);
    sealed record Ticket(int Tenant, int Document, int User, long Until);
    IDataProtector Protector => protection.CreateProtector("file-link-v1");

    public async Task<FileLink> Create(int tenantId, int userId, int documentId, CancellationToken ct)
    {
        var file = await db.ResidentDocuments.AsNoTracking().Where(d => d.Id == documentId).Select(d => new { d.StorageKey, d.FileName, d.ContentType }).SingleAsync(ct);
        var until = DateTimeOffset.UtcNow + Life;
        // A private bucket signs its own address. Otherwise the API does, and sends the bytes itself.
        return new(files.Link(file.StorageKey, file.FileName, file.ContentType, Life)
            ?? "/api/public/files/" + WebEncoders.Base64UrlEncode(Protector.Protect(JsonSerializer.SerializeToUtf8Bytes(new Ticket(tenantId, documentId, userId, until.ToUnixTimeSeconds())))), until);
    }

    public async Task<(byte[] Content, string Type, string Name)> Open(string token, CancellationToken ct)
    {
        Ticket? ticket = null;
        try { if (token.Length <= 600) ticket = JsonSerializer.Deserialize<Ticket>(Protector.Unprotect(WebEncoders.Base64UrlDecode(token))); }
        catch (Exception error) when (error is FormatException or CryptographicException or JsonException) { }
        if (ticket == null || ticket.Until < DateTimeOffset.UtcNow.ToUnixTimeSeconds()) throw ApiException.NotFound("This link has expired. Open the document again.");
        await using var scope = scopes.For(ticket.Tenant);
        var own = scope.ServiceProvider.GetRequiredService<NestStayDbContext>();
        // Signing out, or losing the account, ends the links made before it.
        var now = DateTimeOffset.UtcNow;
        if (!await own.RefreshTokens.AnyAsync(t => t.UserId == ticket.User && t.RevokedAt == null && t.ExpiresAt > now, ct)) throw ApiException.NotFound("This link has expired. Open the document again.");
        var file = await own.ResidentDocuments.AsNoTracking().SingleOrDefaultAsync(d => d.Id == ticket.Document, ct) ?? throw ApiException.NotFound("Document not found.");
        return (await scope.ServiceProvider.GetRequiredService<FileStore>().Read(file.StorageKey, file.Content, ct), file.ContentType, file.FileName);
    }
}
