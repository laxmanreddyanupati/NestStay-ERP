using System.Diagnostics;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using NestStay.Infrastructure;

namespace NestStay.Api.Common;

public static partial class Platform
{
    public const string CorrelationHeader = "X-Correlation-ID";

    [GeneratedRegex("^[A-Za-z0-9_-]{8,64}$")]
    private static partial Regex SafeId();

    // Loopback, this machine, or a single-label name such as a Docker Compose service.
    public static bool IsLocalDatabase(string provider, string connectionString)
    {
        var server = provider == "PostgreSQL"
            ? new Npgsql.NpgsqlConnectionStringBuilder(connectionString).Host
            : new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(connectionString).DataSource;
        var host = (server ?? "").Replace("tcp:", "", StringComparison.OrdinalIgnoreCase).Split(',', '\\')[0].Trim();
        return host is "127.0.0.1" or "::1" or "." or "(local)" || host.StartsWith("(localdb)", StringComparison.OrdinalIgnoreCase)
            || host.Length > 0 && !host.Contains('.') && !host.Contains(':');
    }

    public static void UseCorrelationId(this WebApplication app) => app.Use(async (context, next) =>
    {
        var supplied = context.Request.Headers[CorrelationHeader].ToString();
        var id = SafeId().IsMatch(supplied) ? supplied : Guid.NewGuid().ToString("N");
        context.TraceIdentifier = id;
        context.Response.OnStarting(() =>
        {
            var headers = context.Response.Headers;
            headers[CorrelationHeader] = id;
            headers.XContentTypeOptions = "nosniff";
            headers.XFrameOptions = "DENY";
            headers["Referrer-Policy"] = "no-referrer";
            return Task.CompletedTask;
        });
        var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("NestStay.Api.Request");
        var metrics = context.RequestServices.GetRequiredService<PerformanceMetrics>();
        var started = Stopwatch.GetTimestamp();
        using (logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = id }))
        {
            try { await next(); }
            finally
            {
                var elapsed = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                // The route template, never the raw path: ids stay out of the logs and metrics cannot grow without bound.
                var route = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "unmatched";
                metrics.Observe(route, context.Response.StatusCode, elapsed);
                logger.LogInformation("{Method} {Route} responded {Status} in {ElapsedMs} ms for tenant {TenantId} user {UserId}, request {CorrelationId}", context.Request.Method, route,
                    context.Response.StatusCode, elapsed, context.User.FindFirstValue("tenant_id") ?? "-", context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "-", id);
            }
        }
    });

    // One query per request. A revoked session, disabled account or signed-out device is refused immediately.
    public static async Task ValidateSession(TokenValidatedContext context)
    {
        if (!int.TryParse(context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
        {
            context.Fail("Missing identity");
            return;
        }
        Guid? sessionId = Guid.TryParse(context.Principal!.FindFirstValue("session_id"), out var parsed) ? parsed : null;
        var now = DateTimeOffset.UtcNow;
        var db = context.HttpContext.RequestServices.GetRequiredService<NestStayDbContext>();
        var session = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => new
        {
            u.LockoutEnd, u.Role, u.TenantId,
            Version = db.UserTokens.Where(t => t.UserId == u.Id && t.LoginProvider == "NestStay" && t.Name == "SessionVersion").Select(t => t.Value).FirstOrDefault(),
            Alive = db.RefreshTokens.Any(t => t.UserId == u.Id && t.SessionId == sessionId && t.RevokedAt == null && t.ExpiresAt > now)
        }).SingleOrDefaultAsync(context.HttpContext.RequestAborted);
        var issued = context.Principal.FindFirstValue("resident_session");
        if (session == null || session.LockoutEnd > now) context.Fail("Access inactive");
        else if (sessionId == null || !session.Alive) context.Fail("Session ended");
        else if ((string.IsNullOrEmpty(issued) ? "initial" : issued) != (session.Version ?? "initial")) context.Fail("Session revoked");
        // A role or workspace change takes effect now, not when the token expires.
        else if (context.Principal.FindFirstValue(ClaimTypes.Role) != session.Role || context.Principal.FindFirstValue("tenant_id") != session.TenantId.ToString()) context.Fail("Access changed");
    }
}
