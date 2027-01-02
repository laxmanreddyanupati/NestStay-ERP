using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace NestStay.Api.Modules.Payments;

public sealed record GatewayKeys(string KeyId, string Secret, string WebhookSecret);
// Status: captured is the only one that means the money was received.
public sealed record GatewayPayment(string Id, string? OrderId, decimal Amount, string Currency, string Status, string Problem);
public sealed record GatewayRefund(string Id, string PaymentId, decimal Amount, string Status);
public sealed record GatewayMessage(string Type, GatewayPayment? Payment, GatewayRefund? Refund);

// Refused: the provider understood and said no. Otherwise it could not be reached, and the outcome is unknown.
public sealed class GatewayException(bool refused, string message) : Exception(message) { public bool Refused => refused; }

// What the app needs from any online payment provider. Another provider is another implementation of this.
public interface IPaymentGateway
{
    string Name { get; }
    string CheckoutScript { get; }
    bool ValidKey(string keyId);
    bool IsLive(string keyId);
    Task Check(GatewayKeys keys, CancellationToken cancellationToken);
    Task<string> CreateOrder(GatewayKeys keys, decimal amount, string receipt, CancellationToken cancellationToken);
    Task<GatewayPayment> Payment(GatewayKeys keys, string paymentId, CancellationToken cancellationToken);
    Task<List<GatewayPayment>> OrderPayments(GatewayKeys keys, string orderId, CancellationToken cancellationToken);
    Task<GatewayPayment> Capture(GatewayKeys keys, string paymentId, decimal amount, CancellationToken cancellationToken);
    // The same key never returns the money twice.
    Task<GatewayRefund> Refund(GatewayKeys keys, string paymentId, decimal amount, string key, CancellationToken cancellationToken);
    Task<GatewayRefund> RefundStatus(GatewayKeys keys, string refundId, CancellationToken cancellationToken);
    bool VerifyCheckout(GatewayKeys keys, string orderId, string paymentId, string signature);
    bool VerifyMessage(GatewayKeys keys, byte[] body, string signature);
    GatewayMessage? Read(byte[] body);
}

public sealed class RazorpayGateway(IHttpClientFactory clients, IConfiguration config, ILogger<RazorpayGateway> logger) : IPaymentGateway
{
    // Payments:Razorpay:BaseUrl can point at a local stand-in for tests.
    string BaseUrl => (config["Payments:Razorpay:BaseUrl"] ?? "https://api.razorpay.com").TrimEnd('/');
    public string Name => "Razorpay";
    public string CheckoutScript => "https://checkout.razorpay.com/v1/checkout.js";

    public bool ValidKey(string keyId) => (keyId.StartsWith("rzp_test_") || keyId.StartsWith("rzp_live_")) && keyId.Length is > 12 and <= 60 && keyId.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');
    public bool IsLive(string keyId) => keyId.StartsWith("rzp_live_");

    // Amounts travel in paise, as whole numbers.
    static long Paise(decimal amount) => decimal.ToInt64(amount * 100);

    async Task<JsonElement> Call(GatewayKeys keys, HttpMethod method, string path, object? body, CancellationToken cancellationToken, (string Name, string Value)? header = null)
    {
        using var request = new HttpRequestMessage(method, $"{BaseUrl}/v1/{path}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{keys.KeyId}:{keys.Secret}")));
        if (header is { } extra) request.Headers.Add(extra.Name, extra.Value);
        if (body != null) request.Content = JsonContent.Create(body);
        try
        {
            using var response = await clients.CreateClient("payments").SendAsync(request, cancellationToken);
            var status = (int)response.StatusCode;
            if (response.IsSuccessStatusCode)
            {
                using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                return document.RootElement.Clone();
            }
            logger.LogError("Payment provider answered {Status} to {Method} {Kind}", status, method, path.Split('/')[0]);
            // Too many requests, a conflict with one still running, and server errors may all succeed later.
            throw new GatewayException(status is >= 400 and < 500 and not (408 or 409 or 429), status == 401 ? "The payment provider did not accept the keys." : "The payment provider did not accept the request.");
        }
        catch (Exception error) when (error is HttpRequestException or JsonException || error is TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            logger.LogError("Payment provider unavailable ({Failure})", error.GetType().Name);
            throw new GatewayException(false, "The payment provider could not be reached.");
        }
    }

    static string Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    static decimal Money(JsonElement e) => e.TryGetProperty("amount", out var v) && v.TryGetInt64(out var paise) ? paise / 100m : 0;
    static GatewayPayment Payment(JsonElement e) => new(Text(e, "id"), Text(e, "order_id") is { Length: > 0 } order ? order : null, Money(e), Text(e, "currency"), Text(e, "status"), Text(e, "error_description"));
    static GatewayRefund Refund(JsonElement e) => new(Text(e, "id"), Text(e, "payment_id"), Money(e), Text(e, "status"));
    static string Id(string id) => Uri.EscapeDataString(id);

    public Task Check(GatewayKeys keys, CancellationToken cancellationToken) => Call(keys, HttpMethod.Get, "payments?count=1", null, cancellationToken);
    public async Task<string> CreateOrder(GatewayKeys keys, decimal amount, string receipt, CancellationToken cancellationToken) =>
        Text(await Call(keys, HttpMethod.Post, "orders", new { amount = Paise(amount), currency = "INR", receipt }, cancellationToken), "id") is { Length: > 0 } id ? id : throw new GatewayException(false, "The payment provider sent an unexpected answer.");
    public async Task<GatewayPayment> Payment(GatewayKeys keys, string paymentId, CancellationToken cancellationToken) => Payment(await Call(keys, HttpMethod.Get, $"payments/{Id(paymentId)}", null, cancellationToken));
    public async Task<List<GatewayPayment>> OrderPayments(GatewayKeys keys, string orderId, CancellationToken cancellationToken) =>
        (await Call(keys, HttpMethod.Get, $"orders/{Id(orderId)}/payments", null, cancellationToken)).TryGetProperty("items", out var items) ? items.EnumerateArray().Select(Payment).ToList() : [];
    public async Task<GatewayPayment> Capture(GatewayKeys keys, string paymentId, decimal amount, CancellationToken cancellationToken) =>
        Payment(await Call(keys, HttpMethod.Post, $"payments/{Id(paymentId)}/capture", new { amount = Paise(amount), currency = "INR" }, cancellationToken));
    public async Task<GatewayRefund> Refund(GatewayKeys keys, string paymentId, decimal amount, string key, CancellationToken cancellationToken) =>
        Refund(await Call(keys, HttpMethod.Post, $"payments/{Id(paymentId)}/refund", new { amount = Paise(amount), receipt = key }, cancellationToken, ("X-Refund-Idempotency", key)));

    public async Task<GatewayRefund> RefundStatus(GatewayKeys keys, string refundId, CancellationToken cancellationToken) => Refund(await Call(keys, HttpMethod.Get, $"refunds/{Id(refundId)}", null, cancellationToken));

    static bool Signed(byte[] content, string secret, string signature)
    {
        if (secret == "" || signature.Length != 64) return false;
        var expected = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), content));
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(signature.ToLowerInvariant()));
    }

    public bool VerifyCheckout(GatewayKeys keys, string orderId, string paymentId, string signature) => Signed(Encoding.UTF8.GetBytes($"{orderId}|{paymentId}"), keys.Secret, signature);
    public bool VerifyMessage(GatewayKeys keys, byte[] body, string signature) => Signed(body, keys.WebhookSecret, signature);

    public GatewayMessage? Read(byte[] body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            JsonElement? Entity(string name) => root.TryGetProperty("payload", out var payload) && payload.TryGetProperty(name, out var part) && part.TryGetProperty("entity", out var entity) ? entity : null;
            return Text(root, "event") is { Length: > 0 } type ? new(type, Entity("payment") is { } p ? Payment(p) : null, Entity("refund") is { } r ? Refund(r) : null) : null;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException) { return null; }
    }
}
