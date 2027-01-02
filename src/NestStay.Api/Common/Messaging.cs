using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace NestStay.Api.Common;

public interface IMailSender
{
    bool Configured { get; }
    // False means the provider refused or could not be reached. The reason is logged, never the message body.
    Task<bool> Send(string to, string subject, string text, CancellationToken cancellationToken);
    async Task<Submission> SendTracked(string to, string subject, string text, Brand brand, string key, CancellationToken ct) =>
        new(await Send(to, subject, text, ct));
    // Asks whether the provider accepts the key. Sends nothing.
    Task<bool> Ping(CancellationToken cancellationToken) => Task.FromResult(Configured);
}

// Unknown: the provider did not answer in time, so the message may or may not have been accepted.
public sealed record Submission(bool Accepted, string? ProviderId = null, bool Unknown = false);

// Resend's HTTP API. Mail:ApiUrl can point at a local stand-in for tests.
public sealed class ResendMailSender(IHttpClientFactory clients, IConfiguration config, ILogger<ResendMailSender> logger) : IMailSender
{
    public bool Configured => !string.IsNullOrWhiteSpace(config["Mail:ApiKey"]) && !string.IsNullOrWhiteSpace(config["Mail:From"]) && AppLinks.Origin(config) != null;

    public async Task<bool> Send(string to, string subject, string text, CancellationToken cancellationToken) =>
        (await SendTracked(to, subject, text, "NestStay", "", cancellationToken)).Accepted;

    public async Task<Submission> SendTracked(string to, string subject, string text, Brand brand, string key, CancellationToken cancellationToken)
    {
        if (!Configured) return new(false);
        using var message = new HttpRequestMessage(HttpMethod.Post, config["Mail:ApiUrl"] ?? "https://api.resend.com/emails");
        if (message.RequestUri is not { IsAbsoluteUri: true } endpoint || !(endpoint.IsLoopback || endpoint is { Host: "api.resend.com", Scheme: "https" })) return new(false);
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config["Mail:ApiKey"]);
        if (key != "") message.Headers.Add("Idempotency-Key", key);
        var html = MailText.Html(brand, subject, text, AppLinks.Origin(config)!);
        message.Content = JsonContent.Create(new { from = config["Mail:From"], to = new[] { to }, subject, text, html });
        try
        {
            using var response = await clients.CreateClient("mail").SendAsync(message, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                // An accepted submission must not be retried just because the tracking ID was omitted.
                if (key != "") try
                {
                    using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken));
                    if (json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("id", out var id)
                        && id.ValueKind == JsonValueKind.String && id.GetString() is { Length: > 0 and <= 256 } value) return new(true, value);
                }
                catch (JsonException) { }
                return new(true);
            }
            logger.LogError("Email delivery failed with status {Status}", (int)response.StatusCode);
        }
        catch (Exception error) when (error is HttpRequestException || error is TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            logger.LogError("Email service unavailable");
        }
        return new(false);
    }

    public async Task<bool> Ping(CancellationToken cancellationToken)
    {
        if (!Configured || !Uri.TryCreate(config["Mail:ApiUrl"] ?? "https://api.resend.com/emails", UriKind.Absolute, out var emails) || !(emails.IsLoopback || emails is { Host: "api.resend.com", Scheme: "https" })) return false;
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(emails, "/domains"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config["Mail:ApiKey"]);
        using var response = await clients.CreateClient("mail").SendAsync(request, cancellationToken);
        // A key that may only send is refused this list by name. That still shows the key is good.
        return response.IsSuccessStatusCode || response.StatusCode == System.Net.HttpStatusCode.Unauthorized && (await response.Content.ReadAsStringAsync(cancellationToken)).Contains("restricted_api_key");
    }
}

public interface ISmsSender
{
    // True only for the development mock, which returns the code to the caller instead of sending it.
    bool RevealsCode { get; }
    Task<bool> Send(string phone, string message, CancellationToken cancellationToken);
    async Task<Submission> SendTracked(string phone, string message, CancellationToken cancellationToken) => new(await Send(phone, message, cancellationToken));
    Task<bool> Ping(CancellationToken cancellationToken) => Task.FromResult(true);
}

// Registered only in Development with a local database. Nothing leaves the machine.
public sealed class MockSmsSender : ISmsSender
{
    public bool RevealsCode => true;
    public Task<bool> Send(string phone, string message, CancellationToken cancellationToken) => Task.FromResult(true);
}

// Twilio's Messages API. Numbers are ten digit Indian mobiles.
public sealed class TwilioSmsSender : ISmsSender
{
    public static bool Approved(IConfiguration config) => config.GetValue<bool>("Otp:Twilio:Approved")
        && new[] { "AccountSid", "AuthToken", "From" }.All(name => !string.IsNullOrWhiteSpace(config[$"Otp:Twilio:{name}"]));

    readonly IHttpClientFactory clients;
    readonly ILogger<TwilioSmsSender> logger;
    readonly string account, token, from, baseUrl;

    public TwilioSmsSender(IHttpClientFactory clients, IConfiguration config, ILogger<TwilioSmsSender> logger)
    {
        if (!Approved(config)) throw new InvalidOperationException("SMS requires an approved Twilio configuration.");
        string Required(string name) => config[$"Otp:Twilio:{name}"] is { Length: > 0 } value ? value
            : throw new InvalidOperationException($"Set Otp__Twilio__{name} to use Twilio for OTP.");
        (this.clients, this.logger) = (clients, logger);
        (account, token, from) = (Required("AccountSid"), Required("AuthToken"), Required("From"));
        baseUrl = (config["Otp:Twilio:BaseUrl"] ?? "https://api.twilio.com").TrimEnd('/');
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var endpoint) || !(endpoint.IsLoopback || endpoint is { Host: "api.twilio.com", Scheme: "https" }))
            throw new InvalidOperationException("Invalid Twilio endpoint.");
    }

    public bool RevealsCode => false;

    public async Task<bool> Send(string phone, string message, CancellationToken cancellationToken) => (await SendTracked(phone, message, cancellationToken)).Accepted;
    public async Task<Submission> SendTracked(string phone, string message, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/2010-04-01/Accounts/{Uri.EscapeDataString(account)}/Messages.json");
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{account}:{token}")));
        request.Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["To"] = "+91" + phone, ["From"] = from, ["Body"] = message });
        try
        {
            using var response = await clients.CreateClient("sms").SendAsync(request, cancellationToken);
            if (response.IsSuccessStatusCode) return new(true);
            logger.LogError("SMS delivery failed with status {Status}", (int)response.StatusCode);
        }
        catch (Exception error) when (error is HttpRequestException || error is TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            logger.LogError("SMS service unavailable");
            return new(false, Unknown: error is TaskCanceledException);
        }
        return new(false);
    }

    // Reads the account's own record.
    public async Task<bool> Ping(CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/2010-04-01/Accounts/{Uri.EscapeDataString(account)}.json");
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{account}:{token}")));
        using var response = await clients.CreateClient("sms").SendAsync(request, cancellationToken);
        return response.IsSuccessStatusCode;
    }
}

public static class AppLinks
{
    public static string? Origin(IConfiguration config) =>
        config["Cors:AllowedOrigin"]?.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault()?.TrimEnd('/');

    // The token is in the fragment, which browsers do not send to servers or include in referrers.
    public static string PasswordLink(IConfiguration config, int userId, string token) =>
        $"{Origin(config) ?? "http://localhost:5173"}/#reset={Uri.EscapeDataString(token)}&id={userId}";

    public static string SignupLink(IConfiguration config, string token) =>
        $"{Origin(config) ?? "http://localhost:5173"}/#signup={Uri.EscapeDataString(token)}";
}
