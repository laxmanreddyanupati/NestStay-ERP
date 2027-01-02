using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using NestStay.Api.Common;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Push;

public sealed class PushService(NestStayDbContext db, ITenantContext tenant, IHttpContextAccessor context,
    IConfiguration config, IDataProtectionProvider protection, IHttpClientFactory clients, Throttle throttle)
{
    readonly DbSet<PushDevice> devices = db.Set<PushDevice>();
    Guid Session => Guid.TryParse(context.HttpContext?.User.FindFirstValue("session_id"), out var id)
        ? id : throw ApiException.Conflict("Sign in again to manage this device.");
    IDataProtector Protector(int workspace, int user, Guid session) =>
        protection.CreateProtector($"push-v1:{workspace}:{user}:{session:N}");

    // Only browser push services, never arbitrary user-supplied destinations. Recheck on dispatch.
    static Uri? Allowed(string? address)
    {
        if (address is not { Length: > 0 and <= 2048 } || !Uri.TryCreate(address, UriKind.Absolute, out var uri)
            || uri.Scheme != "https" || !uri.IsDefaultPort || uri.UserInfo != "" || uri.Fragment != ""
            || uri.AbsolutePath.Length < 2 || !uri.IsWellFormedOriginalString()) return null;
        return uri.IdnHost is "fcm.googleapis.com" or "updates.push.services.mozilla.com" or "web.push.apple.com"
            || uri.IdnHost.EndsWith(".notify.windows.com", StringComparison.Ordinal) ? uri : null;
    }

    public bool Configured
    {
        get
        {
            if (!config.GetValue<bool>("Push:Enabled") || !Uri.TryCreate(config["Push:Subject"], UriKind.Absolute, out var subject)
                || subject.Scheme is not ("https" or "mailto") || string.IsNullOrEmpty(config["Push:PublicKey"])
                || string.IsNullOrEmpty(config["Push:PrivateKey"])) return false;
            try { using var key = SigningKey(); return true; }
            catch (Exception e) when (e is FormatException or ArgumentException or CryptographicException) { return false; }
        }
    }

    ECDsa SigningKey()
    {
        var point = WebEncoders.Base64UrlDecode(config["Push:PublicKey"]!);
        var secret = WebEncoders.Base64UrlDecode(config["Push:PrivateKey"]!);
        if (point.Length != 65 || point[0] != 4 || secret.Length != 32) throw new FormatException();
        return ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = point[1..33], Y = point[33..] },
            D = secret
        });
    }

    public async Task<object> State(CancellationToken ct)
    {
        var session = Session;
        var configured = Configured;
        return new { configured, publicKey = configured ? config["Push:PublicKey"] : null,
            subscribed = await devices.AnyAsync(d => d.SessionId == session && d.ProtectedEndpoint != null, ct) };
    }

    public async Task Subscribe(PushInput input, CancellationToken ct)
    {
        if (!throttle.TryTake($"push:{tenant.UserId}", 8, TimeSpan.FromMinutes(5))) throw ApiException.TooMany("Try again later.");
        var uri = Allowed(input.Endpoint) ?? throw ApiException.Invalid("Unsupported push service.");
        if (!Configured) throw ApiException.Conflict("Web push has not been configured.");
        var session = Session;
        var row = await devices.SingleOrDefaultAsync(d => d.SessionId == session, ct);
        if (row == null) devices.Add(row = new PushDevice { UserId = tenant.UserId, SessionId = session });
        row.EndpointHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(uri.AbsoluteUri)));
        row.ProtectedEndpoint = Protector(tenant.TenantId, tenant.UserId, session).Protect(uri.AbsoluteUri);
    }

    public Task Unsubscribe(CancellationToken ct)
    {
        var session = Session;
        return devices.Where(d => d.SessionId == session).RevokePush(ct);
    }

    // The outbox worker can be outside a request. Always bind both tenant and user, and require a live session.
    public async Task<bool> Send(int tenantId, int userId, CancellationToken ct)
    {
        if (!Configured) return false;
        var now = DateTimeOffset.UtcNow;
        var mine = devices.IgnoreQueryFilters().Where(d => d.TenantId == tenantId && d.UserId == userId && d.ProtectedEndpoint != null);
        var active = await mine.AsNoTracking().Where(d => db.RefreshTokens.Any(t => t.UserId == userId
            && t.SessionId == d.SessionId && t.RevokedAt == null && t.ExpiresAt > now)).ToListAsync(ct);
        var accepted = false;
        using var client = clients.CreateClient("push");
        foreach (var device in active)
        {
            var row = mine.Where(d => d.Id == device.Id && d.EndpointHash == device.EndpointHash);
            try
            {
                var endpoint = Allowed(Protector(tenantId, userId, device.SessionId).Unprotect(device.ProtectedEndpoint!));
                if (endpoint == null) { await row.RevokePush(ct); continue; }
                // RFC 8292 VAPID with an empty wake-up. No resident or financial information leaves the application.
                using var key = SigningKey();
                var credentials = new SigningCredentials(new ECDsaSecurityKey(key), SecurityAlgorithms.EcdsaSha256)
                    { CryptoProviderFactory = new CryptoProviderFactory { CacheSignatureProviders = false } };
                var token = new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(audience: endpoint.GetLeftPart(UriPartial.Authority),
                    claims: [new Claim("sub", config["Push:Subject"]!)], expires: DateTime.UtcNow.AddMinutes(10), signingCredentials: credentials));
                using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
                request.Headers.Add("TTL", "300");
                request.Headers.Authorization = new("vapid", $"t={token}, k={config["Push:PublicKey"]}");
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                if (response.StatusCode is HttpStatusCode.Gone or HttpStatusCode.NotFound) await row.RevokePush(ct);
                else if (response.IsSuccessStatusCode)
                {
                    accepted = true;
                    await row.ExecuteUpdateAsync(s => s.SetProperty(d => d.LastAcceptedAt, now), ct);
                }
            }
            catch (CryptographicException) { await row.RevokePush(ct); }
            catch (Exception error) when (!ct.IsCancellationRequested && error is HttpRequestException or OperationCanceledException) { }
        }
        return accepted;
    }
}
