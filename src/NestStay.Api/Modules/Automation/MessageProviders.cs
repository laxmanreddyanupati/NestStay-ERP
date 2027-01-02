using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using NestStay.Api.Common;
using NestStay.Api.Modules.Push;
using NestStay.Domain;

namespace NestStay.Api.Modules.Automation;

public interface IMessageProviders
{
    bool Configured(string channel);
    Task<Submission> Submit(NotificationDelivery message, Brand brand, CancellationToken ct);
}

public sealed class MessageProviders(IMailSender mail, IWhatsAppProvider whatsApp, PushService push, ISmsSender? sms = null) : IMessageProviders
{
    public bool Configured(string channel) => channel switch
    {
        "InApp" => true, "SMS" => sms is { RevealsCode: false }, "Push" => push.Configured,
        "WhatsApp" => whatsApp.Configured, "Email" => mail.Configured, _ => false
    };

    public async Task<Submission> Submit(NotificationDelivery message, Brand brand, CancellationToken ct) => message.Channel switch
    {
        "Email" => await mail.SendTracked(message.Recipient, message.Subject, message.Body, brand,
            $"neststay/{message.TenantId}/{Tokens.Hash(message.DedupeKey)}", ct),
        "WhatsApp" => await whatsApp.Send(message, ct),
        "SMS" when sms is { RevealsCode: false } && MessageTemplates.Phone(message.Recipient) is { } number =>
            await sms.SendTracked(number[3..], message.Body, ct),
        "Push" when message.UserId is { } id => new(await push.Send(message.TenantId, id, ct)),
        _ => new(false)
    };
}

public interface IWhatsAppProvider
{
    bool Configured { get; }
    bool Mapped(string? key);
    Task<Submission> Send(NotificationDelivery message, CancellationToken ct);
    Task<bool> Ping(CancellationToken ct) => Task.FromResult(Configured);
}

// Only a server-configured approved Meta template may be submitted. Owner-entered text never selects
// the sender, provider URL, language, template name or parameter positions.
public sealed class WhatsAppCloud(IConfiguration config, IHttpClientFactory clients) : IWhatsAppProvider
{
    sealed record Mapping(string Name, string Language, string[] Variables);
    Mapping? ApprovedTemplate(string? key)
    {
        if (key == null || !MessageTemplates.Subjects.ContainsKey(key)) return null;
        var section = config.GetSection("WhatsApp:Templates:" + key);
        var variables = (section["Variables"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (section["Name"] is not { } name || !Regex.IsMatch(name, @"\A[a-z0-9_]{1,128}\z") ||
            section["Language"] is not { } lang || !Regex.IsMatch(lang, @"\A[a-z]{2,3}(_[A-Z]{2})?\z") ||
            variables.Except(MessageTemplates.Variables).Any()) return null;
        return new(name, lang, variables);
    }

    public bool Mapped(string? key) => ApprovedTemplate(key) != null;
    public bool Configured => config.GetValue<bool>("WhatsApp:Approved")
        && new[] { "AccessToken", "VerifyToken", "AppSecret" }.All(k => !string.IsNullOrWhiteSpace(config["WhatsApp:" + k]))
        && Regex.IsMatch(config["WhatsApp:PhoneNumberId"] ?? "", @"\A[0-9]{1,32}\z")
        && Regex.IsMatch(config["WhatsApp:GraphVersion"] ?? "", @"\Av[0-9]{1,3}\.[0-9]\z")
        && MessageTemplates.Subjects.Keys.Any(Mapped);

    // Reads the sending number's own record.
    public async Task<bool> Ping(CancellationToken ct)
    {
        if (!Configured) return false;
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://graph.facebook.com/{config["WhatsApp:GraphVersion"]}/{config["WhatsApp:PhoneNumberId"]}?fields=id");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config["WhatsApp:AccessToken"]);
        using var response = await clients.CreateClient("whatsapp").SendAsync(request, ct);
        return response.IsSuccessStatusCode;
    }

    public async Task<Submission> Send(NotificationDelivery message, CancellationToken ct)
    {
        if (!Configured || ApprovedTemplate(message.Template) is not { } mapping || MessageTemplates.Phone(message.Recipient) is not { } destination
            || JsonSerializer.Deserialize<Dictionary<string, string>>(message.ParametersJson ?? "{}") is not { } fields) return new(false);
        var values = mapping.Variables.Select(key => Regex.Replace(fields.GetValueOrDefault(key, ""), @"\s+", " ").Trim()).ToArray();
        if (values.Any(v => v.Length is 0 or > 1024)) return new(false);
        var parameters = values.Select(text => new { type = "text", text }).ToArray();
        object[] components = parameters.Length == 0 ? [] : [new { type = "body", parameters }];
        using var request = new HttpRequestMessage(HttpMethod.Post,
            $"https://graph.facebook.com/{config["WhatsApp:GraphVersion"]}/{config["WhatsApp:PhoneNumberId"]}/messages");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config["WhatsApp:AccessToken"]);
        request.Content = JsonContent.Create(new
        {
            messaging_product = "whatsapp", to = destination[1..], type = "template",
            template = new { name = mapping.Name, language = new { code = mapping.Language }, components }
        });
        using var response = await clients.CreateClient("whatsapp").SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) return new(false);
        // Accepted. It must not be sent again just because the reply could not be read.
        try
        {
            using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
            if (json.RootElement.TryGetProperty("messages", out var sent) && sent.GetArrayLength() > 0 &&
                sent[0].TryGetProperty("id", out var id) && id.GetString() is { Length: > 0 and <= 256 } providerId) return new(true, providerId);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException) { }
        return new(true);
    }
}
