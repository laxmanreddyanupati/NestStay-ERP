using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Automation;

public sealed record BroadcastInput(int PropertyId, string Template, string Detail, string[] Channels, Guid RequestId, DateTimeOffset? Scheduled = null);
public sealed record TemplateInput(string Subject, string Body, string[] Channels, string Fallback = "");
public sealed record PreferenceInput(bool Email = true, bool Push = true, bool WhatsApp = false, bool Sms = false,
    int? QuietStart = null, int? QuietEnd = null, string TimeZone = "Asia/Kolkata");

public sealed class CommunicationSettings(NestStayDbContext db, ITenantContext tenant, CommunicationService messages)
{
    public async Task<object> Templates(int? propertyId, CancellationToken ct)
    {
        await messages.PropertyName(propertyId, ct);
        return (await messages.Templates(propertyId, ct)).Select(t => new { t.Key, t.Subject, t.Body, channels = t.Channels.Split(','), t.Fallback });
    }

    public async Task SaveTemplate(string key, int? propertyId, TemplateInput input, CancellationToken ct)
    {
        await messages.PropertyName(propertyId, ct);
        if (!MessageTemplates.Subjects.ContainsKey(key) || string.IsNullOrWhiteSpace(input.Subject) || input.Subject.Length > 120
            || string.IsNullOrWhiteSpace(input.Body) || input.Body.Length > 800 || !MessageTemplates.Valid(input.Subject) || !MessageTemplates.Valid(input.Body)
            || input.Channels is not { Length: > 0 and <= 5 } || input.Channels.Except(MessageTemplates.Channels).Any()
            || input.Fallback != "" && !input.Channels.Contains(input.Fallback)) throw ApiException.Invalid("Choose valid text, template variables and channels.");
        var scope = propertyId ?? 0;
        var row = await db.Set<CommunicationTemplate>().SingleOrDefaultAsync(t => t.ScopeProperty == scope && t.Key == key, ct);
        if (row == null) db.Add(row = new CommunicationTemplate { ScopeProperty = scope, Key = key });
        (row.Subject, row.Body, row.Channels, row.Fallback) = (input.Subject.Trim(), input.Body.Trim(), string.Join(',', input.Channels.Distinct()), input.Fallback);
    }

    public async Task<object> Preferences(CancellationToken ct)
    {
        var p = await db.Set<CommunicationPreference>().AsNoTracking().SingleOrDefaultAsync(p => p.UserId == tenant.UserId, ct) ?? new();
        return new { p.Email, p.Push, p.WhatsApp, p.Sms, p.QuietStart, p.QuietEnd, p.TimeZone };
    }

    public async Task SavePreferences(PreferenceInput input, CancellationToken ct)
    {
        if (input.QuietStart is < 0 or > 23 || input.QuietEnd is < 0 or > 23 || input.QuietStart.HasValue != input.QuietEnd.HasValue)
            throw ApiException.Invalid("Set both quiet-hour values from 0 to 23, or leave both empty.");
        var zone = Schedule.Zone(input.TimeZone).Id;
        var user = await db.Users.SingleAsync(u => u.Id == tenant.UserId && u.TenantId == tenant.TenantId, ct);
        var phone = user.PhoneNumberConfirmed ? MessageTemplates.Phone(user.PhoneNumber) : null;
        if ((input.WhatsApp || input.Sms) && phone == null) throw ApiException.Conflict("Verify your mobile number before consenting to mobile messages.");
        var row = await db.Set<CommunicationPreference>().SingleOrDefaultAsync(p => p.UserId == tenant.UserId, ct);
        if (row == null) db.Add(row = new CommunicationPreference { UserId = tenant.UserId });
        (row.Email, row.Push, row.WhatsApp, row.Sms, row.QuietStart, row.QuietEnd, row.TimeZone, row.ConsentedPhone) =
            (input.Email, input.Push, input.WhatsApp, input.Sms, input.QuietStart, input.QuietEnd, zone, input.WhatsApp || input.Sms ? phone : null);
    }
}

[ApiController, Route("api/communications"), Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("integrations")]
public sealed class CommunicationController(CommunicationSettings settings, CommunicationService messages) : ControllerBase
{
    [HttpGet("templates"), Authorize(Roles = Access.Owners)]
    public async Task<IActionResult> Templates(int? propertyId, CancellationToken ct) => Ok(await settings.Templates(propertyId, ct));
    [HttpPut("templates/{key}"), Authorize(Roles = Access.Owners), Transactional("Configure", "communication template")]
    public async Task<IActionResult> Template(string key, int? propertyId, TemplateInput input, CancellationToken ct) { await settings.SaveTemplate(key, propertyId, input, ct); return NoContent(); }
    [HttpPost("broadcast"), Authorize(Roles = Access.Owners), Transactional("Queue", "broadcast")]
    public async Task<IActionResult> Broadcast(BroadcastInput input, CancellationToken ct) => Accepted(new { queued = await messages.Broadcast(input, ct) });
    [HttpGet("preferences"), Authorize(Roles = Access.Staff + "," + Access.Resident)]
    public async Task<IActionResult> Preferences(CancellationToken ct) => Ok(await settings.Preferences(ct));
    [HttpPut("preferences"), Authorize(Roles = Access.Staff + "," + Access.Resident), Saas.OpenWhenExpired, Transactional("Consent", "communication preferences")]
    public async Task<IActionResult> Preferences(PreferenceInput input, CancellationToken ct) { await settings.SavePreferences(input, ct); return NoContent(); }
}
