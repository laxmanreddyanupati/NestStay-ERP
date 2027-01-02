using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using NestStay.Api.Common;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Identity;

public sealed record SessionUser(int Id, string Name, string? Email, string Role, int TenantId, bool MustChangePassword);
public sealed record SessionTokens(string AccessToken, string RefreshToken, int ExpiresIn, SessionUser User);

// A session is one sign-in on one device. Its refresh token rotates on every use; ending the session
// also stops its access tokens, because each request checks that the session is still alive.
public sealed class SessionService(UserManager<AppUser> users, NestStayDbContext db, IConfiguration config,
    IHttpContextAccessor http, ILogger<SessionService> logger)
{
    public const string Issuer = "neststay";
    public const string Audience = "neststay-app";
    const int AccessMinutes = 15;
    // Two tabs can legitimately race to use the same token. Later reuse means the token was copied.
    static readonly TimeSpan ReuseGrace = TimeSpan.FromSeconds(30);

    Guid? CurrentSession => Guid.TryParse(http.HttpContext?.User.FindFirstValue("session_id"), out var id) ? id : null;

    public async Task<SessionTokens> Issue(AppUser user, Guid? sessionId = null)
    {
        var session = sessionId ?? Guid.NewGuid();
        var claims = new List<Claim>
        {
            new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()), new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim("tenant_id", user.TenantId.ToString()), new Claim(ClaimTypes.Role, user.Role), new Claim("role", user.Role), new Claim("session_id", session.ToString()),
            new Claim("resident_session", await users.GetAuthenticationTokenAsync(user, "NestStay", "SessionVersion") ?? "initial")
        };
        if (user.Email != null) claims.Add(new Claim(JwtRegisteredClaimNames.Email, user.Email));
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(config["Jwt:Key"]!));
        var jwt = new JwtSecurityToken(Issuer, Audience, claims, DateTime.UtcNow, DateTime.UtcNow.AddMinutes(AccessMinutes), new SigningCredentials(key, SecurityAlgorithms.HmacSha256));
        var raw = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));
        db.RefreshTokens.Add(new RefreshToken { UserId = user.Id, TokenHash = Hash(raw), SessionId = session, ExpiresAt = DateTimeOffset.UtcNow.AddDays(14) });
        // Also saves the revocation of the token being replaced, so rotation is a single commit.
        await db.SaveChangesAsync();
        return new SessionTokens(new JwtSecurityTokenHandler().WriteToken(jwt), raw, AccessMinutes * 60,
            new SessionUser(user.Id, user.Name, user.Email, user.Role, user.TenantId, user.MustChangePassword));
    }

    public async Task<SessionTokens> Refresh(string refreshToken)
    {
        var refused = new ApiException(StatusCodes.Status401Unauthorized, "Refresh token expired or revoked");
        var now = DateTimeOffset.UtcNow;
        var hash = Hash(refreshToken);
        var stored = await db.RefreshTokens.Include(x => x.User).SingleOrDefaultAsync(x => x.TokenHash == hash);
        if (stored?.User is null || stored.ExpiresAt <= now) throw refused;
        if (stored.RevokedAt is { } revoked)
        {
            if (stored.SessionId is { } session && now - revoked > ReuseGrace)
            {
                var ended = await db.RefreshTokens.Where(t => t.SessionId == session && t.RevokedAt == null).ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now));
                if (ended > 0)
                {
                    await Devices(stored.UserId).Where(d => d.SessionId == session).RevokePush();
                    logger.LogWarning("A used refresh token was presented again. Session ended for user {UserId}", stored.UserId);
                }
            }
            throw refused;
        }
        if (stored.User.LockoutEnd > now || !await ResidentMaySignIn(stored.User)) throw refused;
        stored.RevokedAt = now;
        try { return await Issue(stored.User, stored.SessionId); }
        catch (DbUpdateConcurrencyException) { throw refused; }
    }

    // Administrative resets may run in another user's context. Match the exact Identity id and session.
    IQueryable<PushDevice> Devices(int userId) => db.Set<PushDevice>().IgnoreQueryFilters()
        .Where(d => d.UserId == userId && d.ProtectedEndpoint != null);

    public async Task EndCurrent(int userId, string? refreshToken)
    {
        var now = DateTimeOffset.UtcNow;
        var current = CurrentSession;
        var hash = Hash(refreshToken ?? "");
        await db.RefreshTokens.Where(t => t.UserId == userId && t.RevokedAt == null && (t.TokenHash == hash || t.SessionId == current))
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now));
        await Devices(userId).Where(d => d.SessionId == current || db.RefreshTokens.Any(t => t.UserId == userId && t.SessionId == d.SessionId && t.TokenHash == hash)).RevokePush();
    }

    public async Task<int> EndOthers(int userId)
    {
        var now = DateTimeOffset.UtcNow;
        var current = CurrentSession;
        var ended = await db.RefreshTokens.Where(t => t.UserId == userId && t.RevokedAt == null && t.SessionId != current)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now));
        await Devices(userId).Where(d => d.SessionId != current).RevokePush();
        return ended;
    }

    // Ends every session, including this one. Used for resets, deactivation, role changes and checkout.
    public async Task EndAll(AppUser user)
    {
        var version = await users.SetAuthenticationTokenAsync(user, "NestStay", "SessionVersion", Guid.NewGuid().ToString("N"));
        if (!version.Succeeded) throw ApiException.Conflict("Account changed. Refresh and retry.");
        var now = DateTimeOffset.UtcNow;
        await db.RefreshTokens.Where(t => t.UserId == user.Id && t.RevokedAt == null).ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now));
        await Devices(user.Id).RevokePush();
    }

    // Residents can sign in only while their stay is active.
    public async Task<bool> ResidentMaySignIn(AppUser user) => user.Role != "Resident" || user.ResidentId != null
        && await db.Residents.IgnoreQueryFilters().AnyAsync(x => x.Id == user.ResidentId && x.TenantId == user.TenantId && x.Status == "Active");

    static string Hash(string raw) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
}
