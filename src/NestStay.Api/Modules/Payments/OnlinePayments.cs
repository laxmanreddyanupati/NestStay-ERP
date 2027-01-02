using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Modules.Billing;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Payments;

// Paying online. The amount is worked out here, and money is recorded only after the provider itself confirms it: by a
// signed message, or by asking for the payment. What the browser says is used only to know which payment to ask about.
// The provider is never called while the workspace lock is held.
public sealed class OnlinePayments(NestStayDbContext db, IPaymentGateway gateway, IDataProtectionProvider protection, ReceiptService receipts, RefundService refunds, ITenantContext tenant, IHostEnvironment environment, ILogger<OnlinePayments> logger)
{
    IDataProtector Protector => protection.CreateProtector("payment-gateway");
    string Hide(string secret) => Convert.ToBase64String(Protector.Protect(Encoding.UTF8.GetBytes(secret)));
    string Show(string hidden) => hidden == "" ? "" : Encoding.UTF8.GetString(Protector.Unprotect(Convert.FromBase64String(hidden)));

    GatewayKeys? Keys(GatewayAccount? account)
    {
        if (account == null || account.KeyId == "" || account.SecretProtected == "") return null;
        // Real money is never moved from a development copy, whatever keys its database holds.
        if (environment.IsDevelopment() && gateway.IsLive(account.KeyId)) return null;
        try { return new(account.KeyId, Show(account.SecretProtected), Show(account.WebhookSecretProtected)); }
        catch (Exception error) when (error is CryptographicException or FormatException) { logger.LogError("The payment keys of tenant {TenantId} cannot be read. They must be entered again.", account.TenantId); return null; }
    }

    async Task<(GatewayAccount Account, GatewayKeys Keys)> Ready(bool enabled = true)
    {
        var account = await db.GatewayAccounts.AsNoTracking().SingleOrDefaultAsync();
        return account != null && (account.IsEnabled || !enabled) && Keys(account) is { } keys ? (account, keys) : throw ApiException.Unavailable("Online payment is not available. Please pay the property directly.");
    }

    // Only asks whether the provider accepts the keys.
    public async Task<bool> Ping(CancellationToken cancellationToken) { await gateway.Check((await Ready(false)).Keys, cancellationToken); return true; }
    public async Task<bool> Available() => await db.GatewayAccounts.AsNoTracking().SingleOrDefaultAsync() is { IsEnabled: true } account && Keys(account) != null;

    // ---- Settings ----

    public async Task<object> Settings()
    {
        var account = await db.GatewayAccounts.AsNoTracking().SingleOrDefaultAsync();
        return new { provider = gateway.Name, keyId = account?.KeyId ?? "", live = account != null && gateway.IsLive(account.KeyId), enabled = account?.IsEnabled ?? false, hasSecret = account?.SecretProtected is { Length: > 0 }, hasWebhookSecret = account?.WebhookSecretProtected is { Length: > 0 }, readable = account == null || Keys(account) != null, webhookPath = account == null ? null : $"/api/public/gateway/{account.WebhookKey}" };
    }

    public async Task<object> SaveSettings(GatewaySettings input)
    {
        var keyId = input.KeyId.Trim();
        if (!gateway.ValidKey(keyId)) throw ApiException.Invalid($"Enter the {gateway.Name} key id. It starts with rzp_test_ or rzp_live_.");
        if (environment.IsDevelopment() && gateway.IsLive(keyId)) throw ApiException.Invalid("Use test keys here. Live keys are refused in development.");
        var account = await db.GatewayAccounts.SingleOrDefaultAsync();
        if (account == null) db.GatewayAccounts.Add(account = new GatewayAccount { Provider = gateway.Name, WebhookKey = Tokens.New() });
        if (account.KeyId != keyId && string.IsNullOrWhiteSpace(input.Secret)) throw ApiException.Invalid("Enter the secret that belongs to this key.");
        account.KeyId = keyId;
        if (!string.IsNullOrWhiteSpace(input.Secret)) account.SecretProtected = Hide(input.Secret.Trim());
        if (!string.IsNullOrWhiteSpace(input.WebhookSecret)) account.WebhookSecretProtected = Hide(input.WebhookSecret.Trim());
        // Without the signed messages, a payment made just before someone closes the page would be found late.
        if (input.Enabled && (account.SecretProtected == "" || account.WebhookSecretProtected == "")) throw ApiException.Invalid("Enter both secrets before switching online payment on.");
        account.IsEnabled = input.Enabled;
        await db.SaveChangesAsync();
        return await Settings();
    }

    public async Task<object> CheckSettings(CancellationToken cancellationToken)
    {
        if (Keys(await db.GatewayAccounts.AsNoTracking().SingleOrDefaultAsync(cancellationToken)) is not { } keys) return new { ok = false, message = "Save your keys first." };
        try { await gateway.Check(keys, cancellationToken); return new { ok = true, message = $"{gateway.Name} accepted the keys." }; }
        catch (GatewayException error) { return new { ok = false, message = error.Message }; }
    }

    // ---- Paying ----

    static int[] Chosen(PaymentOrder order) => JsonSerializer.Deserialize<int[]>(order.InvoiceIdsJson) ?? [];

    public async Task<object> Start(int residentId, PayOnline input, string? key, CancellationToken cancellationToken)
    {
        var (account, keys) = await Ready();
        PaymentOrder? order;
        await using (var transaction = await db.BeginExclusive(tenant.TenantId, cancellationToken))
        {
            var due = await receipts.Dues(residentId);
            var ids = input.InvoiceIds is { Count: > 0 } ? input.InvoiceIds.Distinct().ToList() : due.Select(d => d.Id).ToList();
            var chosen = due.Where(d => ids.Contains(d.Id)).ToList();
            if (chosen.Count == 0 || chosen.Count != ids.Count) throw ApiException.Conflict("These invoices are already paid. Refresh the page.");
            if (chosen.Count > 60) throw ApiException.Invalid("Choose up to 60 invoices.");
            var total = chosen.Sum(d => d.Balance);
            var amount = input.Amount ?? total;
            if (!Money.Valid(amount) || amount < 1 || amount > total) throw ApiException.Invalid($"Pay between INR 1.00 and INR {total:0.00}.");
            var invoices = JsonSerializer.Serialize(chosen.Select(d => d.Id).Order());
            var recent = DateTimeOffset.UtcNow.AddMinutes(-15);
            order = key == null ? null : await db.PaymentOrders.SingleOrDefaultAsync(o => o.IdempotencyKey == key, cancellationToken);
            if (order != null && (order.ResidentId != residentId || order.Amount != amount || order.InvoiceIdsJson != invoices)) throw ApiException.Conflict("This Idempotency-Key was used for a different payment.");
            // Pressing Pay again continues the same attempt.
            order ??= await db.PaymentOrders.OrderByDescending(o => o.Id).FirstOrDefaultAsync(o => o.ResidentId == residentId && o.Status == "Created" && o.ProviderOrderId != null && o.Amount == amount && o.InvoiceIdsJson == invoices && o.CreatedAt > recent, cancellationToken);
            if (order == null)
            {
                db.PaymentOrders.Add(order = new PaymentOrder { ResidentId = residentId, Amount = amount, InvoiceIdsJson = invoices, IdempotencyKey = key });
                await db.SaveChangesAsync(cancellationToken);
            }
            await transaction.CommitAsync(cancellationToken);
        }
        if (order.Status == "Created" && order.ProviderOrderId == null)
            try
            {
                var created = await gateway.CreateOrder(keys, order.Amount, $"neststay-{order.Id}", cancellationToken);
                // Two requests may ask at the same time. Everyone uses the first answer that was saved.
                await db.PaymentOrders.Where(o => o.Id == order.Id && o.ProviderOrderId == null).ExecuteUpdateAsync(s => s.SetProperty(o => o.ProviderOrderId, created), cancellationToken);
                await db.Entry(order).ReloadAsync(cancellationToken);
            }
            catch (GatewayException error)
            {
                (order.Status, order.Problem) = ("Failed", error.Message);
                await db.SaveChangesAsync(CancellationToken.None);
                throw ApiException.Unavailable("Online payment could not be started. You have not been charged. Try again in a minute.");
            }
        if (order.Status != "Created") throw ApiException.Conflict($"This payment is already {order.Status.ToLowerInvariant()}.");
        return new { order.Id, order.Amount, amountInPaise = decimal.ToInt64(order.Amount * 100), currency = "INR", provider = gateway.Name, script = gateway.CheckoutScript, keyId = account.KeyId, providerOrderId = order.ProviderOrderId };
    }

    async Task<PaymentOrder> Own(int id, int residentId) => await db.PaymentOrders.SingleOrDefaultAsync(o => o.Id == id && o.ResidentId == residentId) ?? throw ApiException.NotFound("Payment not found.");
    static object View(PaymentOrder o) => new { o.Id, o.Amount, o.Status, o.Problem, o.ReceiptId, o.CreatedAt, o.CompletedAt };

    public async Task<object> Status(int id, int residentId) => View(await Own(id, residentId));
    public async Task<object> Mine(int residentId) => (await db.PaymentOrders.AsNoTracking().Where(o => o.ResidentId == residentId).OrderByDescending(o => o.Id).Take(20).ToListAsync()).Select(View);

    // Called when the provider's window closes after a payment.
    public async Task<object> Verify(int id, int residentId, PaymentProof proof, CancellationToken cancellationToken)
    {
        var order = await Own(id, residentId);
        if (order.Status == "Paid") return View(order);
        var (_, keys) = await Ready(false);
        // The order id comes from our own record, never from the browser.
        if (order.ProviderOrderId == null || !gateway.VerifyCheckout(keys, order.ProviderOrderId, proof.PaymentId, proof.Signature)) throw ApiException.Invalid("This payment could not be verified. If money left your account it will be recorded as soon as the bank confirms it.");
        try
        {
            var payment = await gateway.Payment(keys, proof.PaymentId, cancellationToken);
            if (payment.OrderId != order.ProviderOrderId) throw ApiException.Invalid("This payment belongs to a different order.");
            await Conclude(order, payment, keys, cancellationToken);
        }
        // The signature is genuine, but the provider did not answer. Its signed message or the next check will settle it.
        catch (GatewayException) { logger.LogWarning("Payment order {OrderId} is waiting for confirmation", order.Id); }
        return View(await Own(id, residentId));
    }

    public async Task Cancel(int id, int residentId)
    {
        var order = await Own(id, residentId);
        if (order.Status != "Created") return;
        (order.Status, order.Problem) = ("Cancelled", "Closed before paying.");
        await db.SaveChangesAsync();
    }

    async Task Conclude(PaymentOrder order, GatewayPayment payment, GatewayKeys keys, CancellationToken cancellationToken)
    {
        if (payment.Status == "authorized" && payment.Amount == order.Amount) payment = await gateway.Capture(keys, payment.Id, order.Amount, cancellationToken);
        await using var transaction = await db.BeginExclusive(tenant.TenantId, cancellationToken);
        await db.Entry(order).ReloadAsync(cancellationToken);
        await Settle(order, payment);
        await transaction.CommitAsync(cancellationToken);
    }

    // The only place online money becomes a receipt. Runs under the workspace lock; the unique payment id is the last guard.
    async Task<string> Settle(PaymentOrder order, GatewayPayment payment)
    {
        if (payment.Status == "failed") { if (order.Status is "Created" or "Cancelled") (order.Status, order.Problem) = ("Failed", RentRun.Short(payment.Problem == "" ? "The payment was not completed." : payment.Problem, 300)); await db.SaveChangesAsync(); return "Processed"; }
        if (payment.Status is not ("captured" or "refunded")) return "Ignored";
        if (await db.Receipts.AnyAsync(r => r.GatewayPaymentId == payment.Id)) return "Processed";
        if (payment.Currency != "INR" || payment.Amount != order.Amount || payment.Status == "refunded")
        {
            (order.Status, order.Problem, order.ProviderPaymentId) = ("Review", payment.Status == "refunded" ? "The provider has already returned this payment." : $"The provider reports {payment.Currency} {payment.Amount:0.00} for an order of INR {order.Amount:0.00}.", payment.Id);
            await db.SaveChangesAsync();
            logger.LogError("Payment order {OrderId} does not match its payment and needs review", order.Id);
            return "Processed";
        }
        // Chosen invoices first. Anything that was paid some other way in the meantime leaves an advance.
        var (left, parts) = (payment.Amount, new List<Allocation>());
        var chosen = Chosen(order);
        foreach (var due in (await receipts.Dues(order.ResidentId)).Where(d => chosen.Contains(d.Id)))
        {
            var part = Math.Min(left, due.Balance);
            if (part > 0) parts.Add(new(due.Id, part));
            left -= part;
        }
        var second = order.ReceiptId != null;
        var receipt = await receipts.Take(new Receipt { ResidentId = order.ResidentId, Amount = payment.Amount, Method = "Online", Source = gateway.Name, Reference = payment.Id, GatewayPaymentId = payment.Id, ReceivedOn = Clock.Today, Note = second ? $"Second payment for online order {order.Id}" : "" }, parts);
        if (!second) (order.Status, order.ReceiptId, order.ProviderPaymentId, order.CompletedAt, order.Problem) = ("Paid", receipt.Id, payment.Id, DateTimeOffset.UtcNow, "");
        db.AuditEntries.Add(new AuditEntry { Action = "Online payment", Entity = "receipts", EntityId = receipt.Id, UserId = tenant.UserId, Details = $"INR {payment.Amount:0.00}, order {order.Id}" });
        await db.SaveChangesAsync();
        return "Processed";
    }

    // ---- Messages from the provider ----

    public async Task<bool> Genuine(byte[] body, string signature) => Keys(await db.GatewayAccounts.AsNoTracking().SingleOrDefaultAsync()) is { } keys && gateway.VerifyMessage(keys, body, signature);

    // The caller has checked the signature. A message that was handled before changes nothing.
    public async Task Receive(byte[] body, string eventId, CancellationToken cancellationToken)
    {
        if (gateway.Read(body) is not { } message) throw ApiException.Invalid("The message could not be read.");
        if (eventId.Length is 0 or > 80) eventId = Convert.ToHexString(SHA256.HashData(body));
        await using var transaction = await db.BeginExclusive(tenant.TenantId, cancellationToken);
        if (await db.GatewayEvents.AnyAsync(e => e.EventId == eventId, cancellationToken)) return;
        var entry = new GatewayEvent { EventId = eventId, Type = RentRun.Short(message.Type, 40), Status = "Ignored", ProviderOrderId = message.Payment?.OrderId, ProviderPaymentId = message.Payment?.Id ?? message.Refund?.PaymentId, Amount = message.Refund?.Amount ?? message.Payment?.Amount ?? 0 };
        db.GatewayEvents.Add(entry);
        if (message.Type is "payment.captured" or "order.paid" or "payment.failed" && message.Payment is { } payment)
        {
            var order = payment.OrderId == null ? null : await db.PaymentOrders.SingleOrDefaultAsync(o => o.ProviderOrderId == payment.OrderId, cancellationToken);
            if (order == null) (entry.Status, entry.Note) = (message.Type == "payment.failed" ? "Ignored" : "Unmatched", "This payment was not started in NestStay.");
            else entry.Status = await Settle(order, payment);
        }
        else if (message.Type is "refund.processed" or "refund.failed" && message.Refund is { } back)
        {
            // The message can arrive before the answer to our own request does.
            var refund = await db.Refunds.SingleOrDefaultAsync(r => r.GatewayRefundId == back.Id, cancellationToken)
                ?? await db.Refunds.Where(r => r.Status == "Processing" && r.GatewayRefundId == null && r.Amount == back.Amount && db.Receipts.Any(x => x.Id == r.ReceiptId && x.GatewayPaymentId == back.PaymentId)).OrderBy(r => r.Id).FirstOrDefaultAsync(cancellationToken);
            if (refund == null) (entry.Status, entry.Note) = ("Unmatched", "This refund was not started in NestStay.");
            else { await Finish(refund, back with { Status = message.Type == "refund.processed" ? "processed" : "failed" }); entry.Status = "Processed"; }
        }
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    // ---- Refunds ----

    const string SendOnline = "Send online";

    // Sends an approved refund back to the card or account it came from.
    public async Task<object> SendRefund(int id, CancellationToken cancellationToken)
    {
        // Not loaded here: the row is read, and checked, only once the lock is held.
        if (!await db.Refunds.AnyAsync(r => r.Id == id, cancellationToken)) throw ApiException.NotFound("Refund not found.");
        await Ready(false);
        await using (var transaction = await db.BeginExclusive(tenant.TenantId, cancellationToken))
        {
            var refund = await refunds.Find(id);
            if (refund.ReceiptId == null) throw ApiException.Conflict("This refund did not come from an online payment. Pay it directly and record it.");
            if (refund.Status != "Approved") throw ApiException.Conflict(refund.Status == "Requested" ? "The owner has not approved this refund yet." : $"This refund is already {refund.Status.ToLowerInvariant()}.");
            (refund.Status, refund.Method, refund.Note) = ("Processing", "Online", "");
            db.AuditEntries.Add(new AuditEntry { Action = SendOnline, Entity = "refunds", EntityId = id, UserId = tenant.UserId, Details = $"INR {refund.Amount:0.00}" });
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        await Continue(id, cancellationToken);
        var after = await db.Refunds.AsNoTracking().SingleAsync(r => r.Id == id, cancellationToken);
        return new { after.Id, after.Status, after.Note };
    }

    // Safe to repeat: the same key gives the same refund. Only after the provider has refused one does the next try get a new key.
    async Task Continue(int id, CancellationToken cancellationToken)
    {
        var (_, keys) = await Ready(false);
        var row = await db.Refunds.AsNoTracking().Where(r => r.Id == id && r.Status == "Processing" && r.ReceiptId != null).Select(r => new { r.Amount, r.GatewayRefundId, Tries = db.AuditEntries.Count(a => a.Action == SendOnline && a.Entity == "refunds" && a.EntityId == id), Payment = db.Receipts.Where(x => x.Id == r.ReceiptId).Select(x => x.GatewayPaymentId).FirstOrDefault() }).SingleOrDefaultAsync(cancellationToken);
        if (row?.Payment == null) return;
        GatewayRefund result;
        try { result = row.GatewayRefundId is { } known ? await gateway.RefundStatus(keys, known, cancellationToken) : await gateway.Refund(keys, row.Payment, row.Amount, $"neststay-refund-{tenant.TenantId}-{id}-{row.Tries}", cancellationToken); }
        catch (GatewayException error) when (!error.Refused || row.GatewayRefundId != null) { logger.LogWarning("Refund {RefundId} is waiting for the provider", id); return; }
        catch (GatewayException error) { result = new("", row.Payment, row.Amount, "failed"); logger.LogError("Refund {RefundId} was refused: {Reason}", id, error.Message); }
        await using var transaction = await db.BeginExclusive(tenant.TenantId, cancellationToken);
        await Finish(await refunds.Find(id), result);
        await transaction.CommitAsync(cancellationToken);
    }

    async Task Finish(Refund refund, GatewayRefund result)
    {
        await db.Entry(refund).ReloadAsync();
        if (refund.Status != "Processing") return;
        if (result.Id != "") refund.GatewayRefundId = result.Id;
        if (result.Status == "failed") { (refund.Status, refund.Note) = ("Approved", "The provider did not accept this refund. Try again, or pay the resident directly."); if (result.Id != "") refund.GatewayRefundId = null; await db.SaveChangesAsync(); }
        else if (result.Status == "processed") await refunds.Paid(refund, Clock.Today, result.Id);
        else await db.SaveChangesAsync();
    }

    // ---- Catching up ----

    // Asks about payments that never reported back, in case a message was lost.
    public async Task<object> Sync(CancellationToken cancellationToken)
    {
        // Without keys there is nobody to ask, and nothing can be waiting.
        if (Keys(await db.GatewayAccounts.AsNoTracking().SingleOrDefaultAsync(cancellationToken)) is not { } keys) return new { checkedOrders = 0, settled = 0, closed = 0, unreachable = 0 };
        var (now, settled, closed, failed) = (DateTimeOffset.UtcNow, 0, 0, 0);
        DateTimeOffset oldest = now.AddDays(-5), settledBy = now.AddMinutes(-5), expired = now.AddDays(-1);
        var open = await db.PaymentOrders.Where(o => o.ReceiptId == null && o.Status != "Review" && o.ProviderOrderId != null && o.CreatedAt > oldest && o.CreatedAt < settledBy).OrderBy(o => o.Id).Take(50).ToListAsync(cancellationToken);
        foreach (var order in open)
            try
            {
                var payments = await gateway.OrderPayments(keys, order.ProviderOrderId!, cancellationToken);
                if ((payments.FirstOrDefault(p => p.Status == "captured") ?? payments.FirstOrDefault(p => p.Status == "authorized")) is { } good) { await Conclude(order, good, keys, cancellationToken); settled++; }
                else if (payments.LastOrDefault(p => p.Status == "failed") is { } bad && order.Status == "Created") { await Conclude(order, bad, keys, cancellationToken); closed++; }
                else if (order.Status == "Created" && order.CreatedAt < expired) { (order.Status, order.Problem) = ("Cancelled", "Not completed within a day."); await db.SaveChangesAsync(cancellationToken); closed++; }
            }
            catch (GatewayException) { failed++; if (failed >= 3) break; }
        foreach (var id in await db.Refunds.Where(r => r.Status == "Processing").OrderBy(r => r.Id).Select(r => r.Id).Take(50).ToListAsync(cancellationToken)) await Continue(id, cancellationToken);
        return new { checkedOrders = open.Count, settled, closed, unreachable = failed };
    }

    public IQueryable<OrderRow> Orders(ListQuery query)
    {
        var source = db.PaymentOrders.AsNoTracking();
        if (query.PropertyId is { } property) source = source.Where(o => o.Resident!.Room!.PropertyId == property);
        if (query.ResidentId is { } resident) source = source.Where(o => o.ResidentId == resident);
        if (query.Status is { Length: > 0 } status) source = status == "Problem" ? source.Where(o => o.Status == "Failed" || o.Status == "Review") : source.Where(o => o.Status == status);
        if (query.From is { } from) { var start = Clock.StartOf(from); source = source.Where(o => o.CreatedAt >= start); }
        if (query.To is { } to) { var end = Clock.StartOf(to.AddDays(1)); source = source.Where(o => o.CreatedAt < end); }
        if (query.Term is { } term) source = source.Where(o => o.Resident!.Name.ToLower().Contains(term) || o.ProviderPaymentId != null && o.ProviderPaymentId.ToLower().Contains(term) || o.ProviderOrderId != null && o.ProviderOrderId.ToLower().Contains(term));
        return source.OrderByDescending(o => o.Id).Select(o => new OrderRow { Id = o.Id, CreatedAt = o.CreatedAt, Resident = o.Resident!.Name, Property = o.Resident.Room!.Property!.Name, Amount = o.Amount, Status = o.Status, Problem = o.Problem, OrderId = o.ProviderOrderId, PaymentId = o.ProviderPaymentId, ReceiptId = o.ReceiptId });
    }

    // Messages about money that NestStay knows nothing of, such as a payment link made on the provider's own site.
    public async Task<object> Unmatched() => await db.GatewayEvents.AsNoTracking().Where(e => e.Status == "Unmatched").OrderByDescending(e => e.Id).Take(50).Select(e => new { e.Id, e.Type, e.Amount, e.ProviderPaymentId, e.Note, e.CreatedAt }).ToListAsync();
}

// Runs the catch-up for every workspace that has something waiting, at most once in ten minutes.
public sealed class GatewaySync(IServiceScopeFactory scopes, WorkspaceScopes workspaces, ILogger<GatewaySync> logger)
{
    DateTimeOffset last;

    public async Task RunAll(CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        if (now - last < TimeSpan.FromMinutes(10)) return;
        last = now;
        List<int> waiting;
        DateTimeOffset oldest = now.AddDays(-5), newest = now.AddMinutes(-5);
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NestStayDbContext>();
            waiting = await db.GatewayAccounts.IgnoreQueryFilters().Where(a => db.PaymentOrders.IgnoreQueryFilters().Any(o => o.TenantId == a.TenantId && o.ReceiptId == null && o.Status != "Review" && o.ProviderOrderId != null && o.CreatedAt > oldest && o.CreatedAt < newest) || db.Refunds.IgnoreQueryFilters().Any(r => r.TenantId == a.TenantId && r.Status == "Processing")).Select(a => a.TenantId).ToListAsync(cancellationToken);
        }
        foreach (var tenantId in waiting)
            try
            {
                await using var scope = workspaces.For(tenantId);
                await scope.ServiceProvider.GetRequiredService<OnlinePayments>().Sync(cancellationToken);
            }
            catch (Exception error) when (error is not OperationCanceledException) { logger.LogError("Online payments of tenant {TenantId} could not be checked ({Failure})", tenantId, error.GetType().Name); }
    }
}

public sealed class OrderRow
{
    public int Id { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public string Resident { get; init; } = "";
    public string Property { get; init; } = "";
    public decimal Amount { get; init; }
    public string Status { get; init; } = "";
    public string Problem { get; init; } = "";
    public string? OrderId { get; init; }
    public string? PaymentId { get; init; }
    public int? ReceiptId { get; init; }
}
public sealed record GatewaySettings([Required, MaxLength(60)] string KeyId, [MaxLength(200)] string? Secret, [MaxLength(200)] string? WebhookSecret, bool Enabled);
public sealed record PayOnline(List<int>? InvoiceIds = null, decimal? Amount = null);
public sealed record PaymentProof([Required, MaxLength(60)] string PaymentId, [Required, MaxLength(200)] string Signature);
