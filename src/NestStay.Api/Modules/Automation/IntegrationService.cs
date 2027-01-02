using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Modules.Agreements;
using NestStay.Api.Modules.Payments;
using NestStay.Api.Modules.Push;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Automation;

// What the workspace can see about the services the server is connected to. Keys and addresses are never part of it.
public sealed record IntegrationRow(string Key, string Name, bool Configured, string Mode, string Connectivity, DateTimeOffset? LastSuccess, DateTimeOffset? LastTest,
    int Usage, int Pending, int Failures, string? Attention, string Requirements, bool CanTest);

public sealed class IntegrationService(NestStayDbContext db, ITenantContext tenant, IConfiguration config, IServiceProvider services, IMessageProviders providers, IMailSender mail, IWhatsAppProvider whatsApp,
    PushService push, IPaymentGateway gateway, OnlinePayments payments, IKycProvider kyc, IESignatureProvider signature, Throttle throttle)
{
    const string Tested = "Test connection", Kind = "integrations";
    ISmsSender? Sms => services.GetService<ISmsSender>();
    IFileStorage? Storage => services.GetService<IFileStorage>();

    // Set by whoever installs the keys, because most providers cannot be asked which kind they are.
    string Mode(string key, bool configured) => !configured ? "Off" : config.GetValue<bool>($"Integrations:{key}:Sandbox") ? "Sandbox" : "Production";

    public async Task<List<IntegrationRow>> List(CancellationToken ct)
    {
        var tests = (await db.AuditEntries.AsNoTracking().Where(a => a.Entity == Kind && a.Action == Tested).OrderByDescending(a => a.Id).Take(100).Select(a => new { a.Details, a.CreatedAt }).ToListAsync(ct))
            .GroupBy(t => t.Details.Split(':')[0]).ToDictionary(g => g.Key, g => (At: g.First().CreatedAt, Good: g.First().Details.EndsWith("answered")));
        var week = DateTimeOffset.UtcNow.AddDays(-7);
        var stats = (await db.NotificationDeliveries.GroupBy(d => d.Channel).Select(g => new
        {
            Channel = g.Key, Usage = g.Count(d => d.SentAt != null), Pending = g.Count(d => d.Status == "Queued" || d.Status == "Sending"),
            Failures = g.Count(d => d.CreatedAt >= week && (d.Status == "Failed" || d.Status == "Blocked" || d.Status == "DeadLetter" || d.Status == "Bounced")), LastSuccess = g.Max(d => d.SentAt)
        }).ToListAsync(ct)).ToDictionary(s => s.Channel);

        IntegrationRow Row(string key, string name, bool configured, string mode, string needs, DateTimeOffset? last = null, int usage = 0, int pending = 0, int failures = 0, bool canTest = true)
        {
            var tested = tests.TryGetValue(key, out var t) ? t : default((DateTimeOffset At, bool Good)?);
            var connectivity = !configured ? "Not connected" : tested is { } test ? test.Good ? "Answered the last test" : "Did not answer the last test" : last != null ? "Accepted the last request" : "Not tested yet";
            var attention = configured && tested is { Good: false } ? "The last connection test failed." : failures > 0 ? $"{failures} problem{(failures == 1 ? "" : "s")} in the last 7 days." : !configured && pending > 0 ? $"{pending} waiting for this service." : null;
            return new(key, name, configured, mode, connectivity, last, tested?.At, usage, pending, failures, attention, needs, configured && canTest);
        }
        IntegrationRow Channel(string key, string name, string needs)
        {
            var configured = providers.Configured(key);
            var s = stats.GetValueOrDefault(key);
            return Row(key, name, configured, key == "SMS" && Sms is { RevealsCode: true } ? "Development only" : Mode(key, configured), needs, s?.LastSuccess, s?.Usage ?? 0, s?.Pending ?? 0, s?.Failures ?? 0);
        }

        var account = await db.GatewayAccounts.AsNoTracking().FirstOrDefaultAsync(ct);
        var orders = await db.PaymentOrders.GroupBy(_ => 1).Select(g => new { Paid = g.Count(p => p.Status == "Paid"), Open = g.Count(p => p.Status == "Created"), Bad = g.Count(p => p.CreatedAt >= week && (p.Status == "Failed" || p.Status == "Review")) }).SingleOrDefaultAsync(ct);
        var lastPaid = await db.PaymentOrders.Where(p => p.Status == "Paid").MaxAsync(p => (DateTimeOffset?)p.CreatedAt, ct);
        var storage = config["Storage:Provider"] ?? "Database";
        var files = await db.ResidentDocuments.CountAsync(d => d.StorageKey != null, ct) + await db.Attachments.CountAsync(a => a.StorageKey != null, ct) + await db.PropertyPhotos.CountAsync(p => p.StorageKey != null, ct);
        var reviews = await db.Set<IdentityReview>().GroupBy(_ => 1).Select(g => new { Open = g.Count(r => r.Status == "Pending"), Bad = g.Count(r => r.CreatedAt >= week && r.Status == "Provider failed") }).SingleOrDefaultAsync(ct);
        return
        [
            Channel("Email", "Email", "A Resend API key, a sending address on a verified domain, and the webhook signing secret for delivery and bounce reports."),
            Channel("WhatsApp", "WhatsApp Business", "A verified Meta business, its phone number ID, an access token, the app secret, a verify token, and approved message templates."),
            Channel("SMS", "SMS and sign-in codes", "A Twilio account and sender, with the DLT registration that Indian numbers require."),
            Channel("Push", "Web push", "A VAPID key pair and a contact address. No outside account is needed."),
            Row("Payments", "Online payments", account is { IsEnabled: true }, account == null ? "Off" : gateway.IsLive(account.KeyId) ? "Production" : "Sandbox", "Razorpay keys and a webhook secret, entered under Online payments. Live keys are refused in development.", lastPaid, orders?.Paid ?? 0, orders?.Open ?? 0, orders?.Bad ?? 0),
            Row("Storage", "File storage", storage == "S3", storage switch { "S3" => Mode("Storage", true), "Local" => "On this server", _ => "In the database" }, "A private S3-compatible bucket, such as Cloudflare R2, with a key limited to that bucket.", null, files),
            Row("Identity", "Digital identity checks", kyc.Configured, Mode("Identity", kyc.Configured), "An agreement with an authorized provider and an adapter for it. Manual document review works without one.", null, 0, reviews?.Open ?? 0, reviews?.Bad ?? 0, false),
            Row("Signature", "Electronic signatures", signature.Configured, Mode("Signature", signature.Configured), "An agreement with a signature provider and an adapter for it. The recorded acknowledgement works without one and is not an electronic signature.", canTest: false),
        ];
    }

    // Asks the provider a question that changes nothing. Nobody is messaged and no money moves.
    public async Task<object> Test(string key, CancellationToken ct)
    {
        Func<CancellationToken, Task<bool>>? ask = key switch
        {
            "Email" when mail.Configured => mail.Ping, "WhatsApp" when whatsApp.Configured => whatsApp.Ping, "SMS" when Sms is { RevealsCode: false } sms => sms.Ping,
            "Push" when push.Configured => _ => Task.FromResult(true), "Storage" when Storage is { } storage => storage.Ping,
            "Payments" when await db.GatewayAccounts.AnyAsync(ct) => payments.Ping,
            "Email" or "WhatsApp" or "SMS" or "Push" or "Payments" or "Storage" or "Identity" or "Signature" => null,
            _ => throw ApiException.NotFound("Integration not found.")
        };
        if (ask == null) throw ApiException.Conflict("This service is not connected, so there is nothing to test.");
        if (!throttle.TryTake($"integration:{tenant.TenantId}:{key}", 3, TimeSpan.FromMinutes(5))) throw ApiException.TooMany("Wait a few minutes before you test this again.");
        bool good;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(12));
        // The reason can hold an address or an identifier, so only the outcome leaves here.
        try { good = await ask(limit.Token); } catch (Exception) when (!ct.IsCancellationRequested) { good = false; }
        db.AuditEntries.Add(new AuditEntry { Action = Tested, Entity = Kind, UserId = tenant.UserId, Details = $"{key}: {(good ? "answered" : "no answer")}" });
        await db.SaveChangesAsync(ct);
        return new { ok = good, message = good ? "The service answered." : "The service did not accept the connection. Check its keys on the server." };
    }
}
