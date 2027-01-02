using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Automation;

public sealed class DeliveryWebhooks(NestStayDbContext db, IConfiguration config)
{
    static bool Equal(byte[] a, byte[] b) => a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    public bool VerifyMeta(byte[] body, string signature)
    {
        if (config["WhatsApp:AppSecret"] is not { Length: > 0 } secret || !signature.StartsWith("sha256=")) return false;
        try { return Equal(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body), Convert.FromHexString(signature[7..])); }
        catch (FormatException) { return false; }
    }
    public bool VerifyMail(byte[] body, string id, string timestamp, string signatures)
    {
        if (config["Mail:WebhookSecret"] is not { Length: > 0 } secret || id.Length is 0 or > 256 ||
            !long.TryParse(timestamp, out var seconds) || Math.Abs((decimal)DateTimeOffset.UtcNow.ToUnixTimeSeconds() - seconds) > 300) return false;
        try
        {
            var key = Convert.FromBase64String(secret.StartsWith("whsec_") ? secret[6..] : secret);
            var prefix = Encoding.UTF8.GetBytes(id + "." + timestamp + ".");
            var expected = HMACSHA256.HashData(key, (byte[])[.. prefix, .. body]);
            foreach (var signature in signatures.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                if (signature.StartsWith("v1,") && Equal(expected, Convert.FromBase64String(signature[3..]))) return true;
        }
        catch (FormatException) { }
        return false;
    }
    public string Challenge(string mode, string token, string challenge)
    {
        var expected = config["WhatsApp:VerifyToken"];
        if (mode != "subscribe" || string.IsNullOrEmpty(expected) || challenge.Length > 256 ||
            !Equal(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(token))) throw ApiException.Forbidden();
        return challenge;
    }
    public async Task Meta(byte[] body, CancellationToken ct)
    {
        using var json = JsonDocument.Parse(body);
        if (!json.RootElement.TryGetProperty("entry", out var entries)) return;
        foreach (var entry in entries.EnumerateArray())
        foreach (var change in entry.GetProperty("changes").EnumerateArray())
        {
            var value = change.GetProperty("value");
            if (!value.TryGetProperty("metadata", out var metadata) || metadata.GetProperty("phone_number_id").GetString() != config["WhatsApp:PhoneNumberId"] || !value.TryGetProperty("statuses", out var statuses)) continue;
            foreach (var status in statuses.EnumerateArray())
            {
                if (!long.TryParse(status.GetProperty("timestamp").GetString(), out var stamp) || stamp < 0 || stamp > DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds()) continue;
                var result = status.GetProperty("status").GetString() switch { "delivered" => "Delivered", "read" => "Read", "failed" => "Bounced", _ => null };
                if (result != null) await Apply("WhatsApp", status.GetProperty("id").GetString(), result, DateTimeOffset.FromUnixTimeSeconds(stamp), ct);
            }
        }
    }
    public async Task Mail(byte[] body, CancellationToken ct)
    {
        using var json = JsonDocument.Parse(body);
        var root = json.RootElement;
        var status = root.GetProperty("type").GetString() switch { "email.delivered" => "Delivered", "email.opened" => "Read", "email.bounced" or "email.failed" or "email.complained" => "Bounced", _ => null };
        if (status == null || !root.TryGetProperty("created_at", out var time) || !time.TryGetDateTimeOffset(out var at) || at > DateTimeOffset.UtcNow.AddMinutes(5)) return;
        await Apply("Email", root.GetProperty("data").GetProperty("email_id").GetString(), status, at, ct);
    }
    async Task Apply(string channel, string? providerId, string status, DateTimeOffset at, CancellationToken ct)
    {
        if (providerId is not { Length: > 0 and <= 256 }) return;
        var matches = await db.NotificationDeliveries.IgnoreQueryFilters().AsNoTracking().Where(d => d.Channel == channel && d.ProviderId == providerId).Take(2).ToListAsync(ct);
        if (matches.Count != 1) return;
        var item = matches[0];
        if (at < item.SentAt?.AddMinutes(-5) || item.LastEventAt >= at || item.Status is "Read" or "Bounced" || item.Status == "Delivered" && status == "Delivered") return;
        var rows = db.NotificationDeliveries.IgnoreQueryFilters().Where(d => d.Id == item.Id && d.TenantId == item.TenantId && d.ProviderId == providerId && d.LastEventAt == item.LastEventAt && d.Status == item.Status);
        if (status == "Bounced") await DeliveryService.Finish(db, rows, item, status, "The provider reported delivery failure.", ct);
        else await rows.ExecuteUpdateAsync(s => s.SetProperty(d => d.Status, status).SetProperty(d => d.LastEventAt, at).SetProperty(d => d.Error, ""), ct);
    }
}

[ApiController, Route("api/public/delivery"), AllowAnonymous]
[Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("gateway")]
public sealed class DeliveryWebhooksController(DeliveryWebhooks hooks) : ControllerBase
{
    [HttpGet("whatsapp")]
    public IActionResult Challenge([FromQuery(Name = "hub.mode")] string mode, [FromQuery(Name = "hub.verify_token")] string token, [FromQuery(Name = "hub.challenge")] string challenge) => Content(hooks.Challenge(mode, token, challenge), "text/plain");

    [HttpPost("whatsapp"), RequestSizeLimit(262144)]
    public async Task<IActionResult> Meta(CancellationToken ct)
    {
        var body = await Body(ct);
        if (!hooks.VerifyMeta(body, Request.Headers["X-Hub-Signature-256"].ToString())) return Unauthorized();
        try { await hooks.Meta(body, ct); } catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException) { return BadRequest(); }
        return Ok();
    }
    [HttpPost("email"), RequestSizeLimit(262144)]
    public async Task<IActionResult> Mail(CancellationToken ct)
    {
        var body = await Body(ct);
        if (!hooks.VerifyMail(body, Request.Headers["svix-id"].ToString(), Request.Headers["svix-timestamp"].ToString(), Request.Headers["svix-signature"].ToString())) return Unauthorized();
        try { await hooks.Mail(body, ct); } catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException) { return BadRequest(); }
        return Ok();
    }
    async Task<byte[]> Body(CancellationToken ct)
    {
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        int n;
        while ((n = await Request.Body.ReadAsync(buffer, ct)) > 0) { if (output.Length + n > 262144) throw ApiException.Invalid("Webhook too large."); await output.WriteAsync(buffer.AsMemory(0, n), ct); }
        return output.ToArray();
    }
}
