using System.Net.Mail;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Modules.Identity;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Automation;

public static class CommunicationRegistration
{
    public static IServiceCollection AddCommunications(this IServiceCollection services)
    {
        services.AddHttpClient("whatsapp", c => c.Timeout = TimeSpan.FromSeconds(12))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        return services.AddScoped<CommunicationService>()
            .AddScoped<IMessageProviders, MessageProviders>().AddSingleton<IWhatsAppProvider, WhatsAppCloud>();
    }
}

public static class MessageTemplates
{
    // From NestStay itself to the owners of a workspace: not a template they can change, and never counted against their plan.
    public const string Platform = "platform";
    public static readonly string[] Channels = ["InApp", "Email", "WhatsApp", "SMS", "Push"];
    public static readonly string[] Variables = ["name", "workspace", "property", "detail", "link"];
    public static readonly Dictionary<string, string> Subjects = new()
    {
        ["rent-due"] = "Rent due soon", ["overdue"] = "Overdue rent", ["invoice"] = "Rent invoice",
        ["receipt"] = "Payment receipt", ["booking"] = "Booking confirmation", ["invitation"] = "Registration invitation", ["registered"] = "Welcome to your new home",
        ["check-in"] = "Upcoming check-in", ["maintenance"] = "Maintenance update", ["food"] = "Food menu",
        ["announcement"] = "Hostel announcement", ["checkout"] = "Upcoming checkout", ["summary"] = "Business summary",
        ["agreement"] = "Rental agreement", ["settlement"] = "Final settlement", ["report"] = "Financial report", ["alert"] = "Property update"
    };
    public static CommunicationTemplate Default(string key) => new() { Key = key, Subject = Subjects[key], Body = "Hello {name},\n\n{detail}\n\n{property}\n{link}" };

    static readonly Regex Slots = new(@"\{([a-z]+)\}", RegexOptions.NonBacktracking);
    public static bool Valid(string value) => Slots.Replace(value, m => Variables.Contains(m.Groups[1].Value) ? "" : m.Value).IndexOfAny(['{', '}']) == -1;
    public static string Render(string value, IReadOnlyDictionary<string, string> fields) => Slots.Replace(value, m => fields[m.Groups[1].Value]);

    public static string? Phone(string? value) => value != null && value.All(c => char.IsAsciiDigit(c) || c is '-' or ' ' or '+' or '(' or ')')
        && OtpService.Normalize(value) is { } mobile ? "+91" + mobile : null;

    // Step through real instants to handle a skipped or repeated hour on a daylight-saving boundary.
    public static DateTimeOffset NextAllowed(CommunicationPreference? preference, DateTimeOffset at)
    {
        if (preference?.QuietStart is not { } start || preference.QuietEnd is not { } end || start == end) return at;
        if (!TimeZoneInfo.TryFindSystemTimeZoneById(preference.TimeZone, out var zone)) zone = TimeZoneInfo.Utc;
        for (var minute = 0; minute < 26 * 60; minute++)
        {
            var hour = TimeZoneInfo.ConvertTime(at, zone).Hour;
            if (!(start < end ? hour >= start && hour < end : hour >= start || hour < end)) break;
            at = at.AddMinutes(1);
        }
        return at;
    }
}

public sealed class CommunicationService(NestStayDbContext db, ITenantContext tenant, IConfiguration config)
{
    internal sealed class Contact
    {
        public int? UserId { get; init; }
        public string Name { get; init; } = "";
        public string? Email { get; init; }
        public string? Phone { get; init; }
        public int? PropertyId { get; init; }
        public string Role { get; init; } = "";
    }
    internal IQueryable<Contact> Contacts()
    {
        var now = DateTimeOffset.UtcNow;
        return from u in db.Users.AsNoTracking()
               where u.TenantId == tenant.TenantId && !(u.LockoutEnd > now)
                   && (u.Role != "Resident" || u.Resident != null && u.Resident.Status == "Active")
               select new Contact { UserId = u.Id, Name = u.Name, Email = u.Email, Phone = u.PhoneNumberConfirmed ? u.PhoneNumber : null,
                   PropertyId = u.Resident != null && u.Resident.Room != null ? u.Resident.Room.PropertyId : null, Role = u.Role };
    }

    internal async Task<bool> Authorized(Contact user, int? propertyId, CancellationToken ct) => user.Role switch
    {
        "Owner" => true,
        "Resident" => propertyId == null || user.PropertyId == propertyId,
        _ => propertyId != null && await db.PropertyMemberships.AnyAsync(p => p.UserId == user.UserId && p.PropertyId == propertyId, ct)
    };

    public async Task<int> Queue(string template, string dedupe, int? propertyId, int userId, string detail, string[] channels,
        string page = "", DateTimeOffset? scheduled = null, CancellationToken ct = default)
    {
        var contact = await Contacts().SingleOrDefaultAsync(x => x.UserId == userId, ct);
        if (contact == null || !await Authorized(contact, propertyId, ct)) return 0;
        return await Enqueue(template, dedupe, propertyId ?? contact.PropertyId, [contact], detail, channels, page, scheduled, ct);
    }

    // Only internal booking/registration workflows may supply a non-account address.
    public Task<int> QueueGuest(string template, string dedupe, int? propertyId, string name, string? email, string? phone, string detail,
        string[] channels, bool whatsAppConsent = false, CancellationToken ct = default)
    {
        if (template is not ("booking" or "invitation" or "check-in")) throw ApiException.Invalid("This message requires an account.");
        return Enqueue(template, dedupe, propertyId, [new() { Name = name, Email = email, Phone = whatsAppConsent ? phone : null, PropertyId = propertyId, Role = "Guest" }], detail,
            channels.Where(c => c == "Email" || c == "WhatsApp" && whatsAppConsent).ToArray(), "", null, ct);
    }

    public async Task<int> Broadcast(BroadcastInput input, CancellationToken ct)
    {
        if (input.Template is not ("announcement" or "food") || string.IsNullOrWhiteSpace(input.Detail) || input.Detail.Length > 600
            || input.Channels is not { Length: > 0 and <= 5 } || input.Channels.Except(MessageTemplates.Channels).Any()
            || input.RequestId == Guid.Empty || input.Scheduled > DateTimeOffset.UtcNow.AddDays(365))
            throw ApiException.Invalid("Choose a message, at least one channel and a date within the next year.");
        await PropertyName(input.PropertyId, ct);
        var users = await Contacts().Where(x => x.Role == "Resident" && x.PropertyId == input.PropertyId).ToListAsync(ct);
        return await Enqueue(input.Template, $"broadcast:{input.RequestId:N}", input.PropertyId, users, input.Detail.Trim(),
            input.Channels, "", input.Scheduled, ct);
    }

    internal async Task<string> PropertyName(int? propertyId, CancellationToken ct) => propertyId == null
        ? await db.Tenants.Where(t => t.Id == tenant.TenantId).Select(t => t.Name).SingleAsync(ct)
        : await db.Properties.Where(p => p.Id == propertyId && !p.IsArchived).Select(p => p.Name).SingleOrDefaultAsync(ct)
            ?? throw ApiException.NotFound("Property not found.");

    internal async Task<List<CommunicationTemplate>> Templates(int? propertyId, CancellationToken ct)
    {
        var rows = await db.Set<CommunicationTemplate>().AsNoTracking().Where(t => t.ScopeProperty == 0 || t.ScopeProperty == propertyId).ToListAsync(ct);
        return MessageTemplates.Subjects.Keys.Select(key => rows.Where(t => t.Key == key).MaxBy(t => t.ScopeProperty) ?? MessageTemplates.Default(key)).ToList();
    }

    static string Limit(string value, int max) => value.Length <= max ? value : value[..(char.IsHighSurrogate(value[max - 2]) ? max - 2 : max - 1)] + "…";

    internal static bool Consented(string channel, Contact recipient, CommunicationPreference? prefs) => channel switch
    {
        "Email" => prefs?.Email != false,
        "InApp" => recipient.UserId != null,
        "Push" => recipient.UserId != null && prefs?.Push != false,
        "WhatsApp" when recipient.UserId == null => recipient.Phone != null,
        "WhatsApp" or "SMS" => prefs?.ConsentedPhone != null && MessageTemplates.Phone(recipient.Phone) == prefs.ConsentedPhone
            && (channel == "WhatsApp" ? prefs.WhatsApp : prefs.Sms),
        _ => false
    };

    internal static string? Address(string channel, Contact recipient) => channel switch
    {
        "Email" => recipient.Email is { Length: > 0 and <= 256 } email && MailAddress.TryCreate(email, out var m) && m.Address == email ? email : null,
        "WhatsApp" or "SMS" => MessageTemplates.Phone(recipient.Phone),
        _ => recipient.UserId is int id ? $"User {id}" : null
    };

    async Task<int> Enqueue(string key, string dedupe, int? propertyId, List<Contact> contacts, string detail, string[] channels,
        string page, DateTimeOffset? scheduled, CancellationToken ct)
    {
        if (contacts.Count == 0) return 0;
        var template = (await Templates(propertyId, ct)).Single(t => t.Key == key);
        var enabled = template.Channels.Split(',');
        var selected = channels.Intersect(enabled).ToArray();
        if (selected.Length == 0) return 0;
        var workspace = await PropertyName(null, ct);
        var property = propertyId == null ? workspace : await PropertyName(propertyId, ct);
        var ids = contacts.Select(c => c.UserId ?? 0).ToArray();
        var prefs = await db.Set<CommunicationPreference>().AsNoTracking().Where(x => ids.Contains(x.UserId)).ToDictionaryAsync(x => x.UserId, ct);
        // Dedupe across repeated submissions, including retries before the unit of work is saved.
        var prefix = Tokens.Hash($"{key}:{dedupe}")[..32] + ":";
        var existing = (await db.NotificationDeliveries.Where(x => x.DedupeKey.StartsWith(prefix)).Select(d => d.DedupeKey).ToListAsync(ct))
            .Concat(db.NotificationDeliveries.Local.Select(d => d.DedupeKey)).ToHashSet();
        var queued = 0;
        foreach (var contact in contacts)
        {
            var pref = prefs.GetValueOrDefault(contact.UserId ?? 0);
            var basicName = MailText.Greeting(contact.Name);
            var fields = new Dictionary<string, string>
            {
                ["workspace"] = workspace, ["property"] = property, ["detail"] = detail,
                ["name"] = basicName == "Hello," ? "there" : basicName[6..^1], ["link"] = AppLinks.Origin(config) ?? ""
            };
            var subject = Limit(MessageTemplates.Render(template.Subject, fields).ReplaceLineEndings(" "), 160);
            var body = Limit(MessageTemplates.Render(template.Body, fields).Trim(), 2000);
            var group = prefix + (contact.UserId?.ToString() ?? Tokens.Hash(contact.Email ?? contact.Phone)[..24]);
            var fallback = enabled.Contains(template.Fallback) && !selected.Contains(template.Fallback) ? template.Fallback : "";
            var primaries = selected.Where(c => Consented(c, contact, pref) && Address(c, contact) != null).ToList();
            var canFallBack = fallback != "" && Consented(fallback, contact, pref) && Address(fallback, contact) != null;
            if (primaries.Count == 0 && canFallBack) { primaries.Add(fallback); canFallBack = false; }
            foreach (var channel in canFallBack ? primaries.Append(fallback) : primaries)
            {
                var identity = group + ":" + channel;
                if (!existing.Add(identity)) continue;
                bool standby = canFallBack && channel == fallback;
                db.NotificationDeliveries.Add(new()
                {
                    UserId = contact.UserId, PropertyId = propertyId, Template = key, Page = Limit(page, 40),
                    Channel = channel, Recipient = Address(channel, contact)!, Subject = subject, Body = body,
                    ParametersJson = channel == "WhatsApp" ? JsonSerializer.Serialize(fields) : null,
                    GroupKey = group, DedupeKey = identity, Status = standby ? "Standby" : "Queued",
                    Fallback = canFallBack && !standby ? fallback : null,
                    NextAttemptAt = MessageTemplates.NextAllowed(pref, scheduled?.ToUniversalTime() ?? DateTimeOffset.UtcNow)
                });
                if (!standby) queued++;
            }
        }
        return queued;
    }
}
