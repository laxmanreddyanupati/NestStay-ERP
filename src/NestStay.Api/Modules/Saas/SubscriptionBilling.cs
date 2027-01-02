using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Files;
using NestStay.Api.Modules.Payments;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Saas;

public sealed record PlanOrder(int PlanId, [Required, MaxLength(16)] string Cycle, [MaxLength(30)] string? PromoCode = null, decimal? ExpectedTotal = null);
public sealed record OfflinePayment([Required, MaxLength(20)] string Method, [Required, MaxLength(100)] string Reference);
public sealed record RefundInput(decimal Amount, [Required, MaxLength(300)] string Reason, [MaxLength(100)] string? Reference = null);

// What a business pays NestStay. It uses the same gateway code as rent, with NestStay's own keys, and its own tables: nothing
// in this file reads or writes an Invoice, Payment, Receipt or any other part of a resident's account.
public sealed class SubscriptionBilling(NestStayDbContext db, IPaymentGateway gateway, IConfiguration config, IHostEnvironment environment, ITenantContext tenant, SubscriptionService subscriptions, PlatformRulesService platform,
    EntitlementService entitlements, OwnerNotices notices, AfterCommit afterCommit, ILogger<SubscriptionBilling> logger)
{
    public const string CounterKey = "invoice-number";

    GatewayKeys? Keys()
    {
        var keys = new GatewayKeys(config["Platform:Payments:KeyId"] ?? "", config["Platform:Payments:Secret"] ?? "", config["Platform:Payments:WebhookSecret"] ?? "");
        if (keys.Secret == "" || !gateway.ValidKey(keys.KeyId)) return null;
        // Real money needs a deployed app and a decision, not just a key.
        return gateway.IsLive(keys.KeyId) && (environment.IsDevelopment() || !config.GetValue<bool>("Platform:Payments:AllowLive")) ? null : keys;
    }
    public bool OnlineReady => Keys() != null;
    public bool TestMode => Keys() is { } keys && !gateway.IsLive(keys.KeyId);
    GatewayKeys Ready() => Keys() ?? throw ApiException.Unavailable("Online payment is not available for subscriptions yet. Use the payment instructions on the invoice.");

    // ---- Invoices ----

    // Numbers follow each other without gaps. The counter's row stays locked until this transaction ends.
    async Task<string> NextNumber(CancellationToken ct)
    {
        if (await db.PlatformSettings.Where(s => s.Key == CounterKey).ExecuteUpdateAsync(u => u.SetProperty(s => s.Number, s => s.Number + 1), ct) != 1) throw new InvalidOperationException("The invoice counter is missing.");
        return $"NS-{Clock.Today.Year}-{await db.PlatformSettings.Where(s => s.Key == CounterKey).Select(s => s.Number).SingleAsync(ct):D6}";
    }

    async Task<SubscriptionInvoice> Bill(SubscriptionQuote q, string termsJson, string? key, CancellationToken ct)
    {
        var profile = await db.TenantProfiles.AsNoTracking().SingleAsync(ct);
        var business = await db.Tenants.Where(t => t.Id == tenant.TenantId).Select(t => t.Name).SingleAsync(ct);
        string[] to = [profile.BillingName == "" ? business : profile.BillingName, profile.Address, string.Join(", ", new[] { profile.City, profile.State, profile.Pincode }.Where(x => x != "")), profile.Gstin == "" ? "" : "GSTIN " + profile.Gstin, profile.BillingEmail == "" ? profile.Email : profile.BillingEmail];
        PromoCode? promo = null;
        if (q.PromoCode != "")
        {
            promo = await db.PromoCodes.AsNoTracking().SingleAsync(p => p.Code == q.PromoCode, ct);
            // Counted in one statement, so two businesses cannot both take the last use.
            if (await db.PromoCodes.Where(p => p.Id == promo.Id && p.IsActive && (p.MaxRedemptions == null || p.Redeemed < p.MaxRedemptions)).ExecuteUpdateAsync(u => u.SetProperty(p => p.Redeemed, p => p.Redeemed + 1), ct) != 1)
                throw ApiException.Conflict("This code has been used as often as it can be.");
        }
        var invoice = new SubscriptionInvoice
        {
            Number = await NextNumber(ct), Purpose = q.Purpose, PlanId = q.PlanId, PlanVersion = q.PlanVersion, PlanName = q.Plan, TermsJson = termsJson, Cycle = q.Cycle, PeriodStart = q.PeriodStart, PeriodEnd = q.PeriodEnd, Price = q.Price, Unused = q.Unused, Discount = q.Discount,
            Credit = q.Credit, TaxRate = q.TaxRate, Tax = q.Tax, Total = q.Total, PromoId = promo?.Id, PromoCode = q.PromoCode, DueOn = q.Purpose == "Renewal" && q.PeriodStart > Clock.Today ? q.PeriodStart.AddDays(-1) : Clock.Today, BillTo = string.Join("\n", to.Where(l => l != "")), IdempotencyKey = key
        };
        db.SubscriptionInvoices.Add(invoice);
        await db.SaveChangesAsync(ct);
        if (promo != null) db.PromoRedemptions.Add(new PromoRedemption { PromoId = promo.Id, InvoiceId = invoice.Id, Amount = q.Discount });
        if (q.Credit > 0) db.SubscriptionCredits.Add(new SubscriptionCredit { Amount = -q.Credit, Reason = $"Used for invoice {invoice.Number}", InvoiceId = invoice.Id });
        await db.SaveChangesAsync(ct);
        return invoice;
    }

    // The owner chose a plan to start now. The total they saw must still be the total.
    public async Task<object> Order(PlanOrder input, string? key, CancellationToken ct)
    {
        await using var transaction = await db.BeginExclusive(tenant.TenantId, ct);
        if (key != null && await db.SubscriptionInvoices.AsNoTracking().SingleOrDefaultAsync(i => i.IdempotencyKey == key, ct) is { } earlier)
            return earlier.PlanId == input.PlanId && earlier.Cycle == input.Cycle ? View(earlier) : throw ApiException.Conflict("This Idempotency-Key was used for a different order.");
        // Given back before the quote is made, so that a second try sees the same credit and code as the first.
        await subscriptions.VoidOpen(ct);
        await db.SaveChangesAsync(ct);
        var quote = await subscriptions.Quote(input.PlanId, input.Cycle, input.PromoCode, ct);
        if (quote.Problems.Length > 0) throw ApiException.Conflict("This plan is too small for what you use now. " + string.Join(" ", quote.Problems));
        if (quote.PromoProblem != "") throw ApiException.Invalid(quote.PromoProblem);
        if (quote.Timing != "Now") throw ApiException.Conflict("This plan can start when your current period ends. Choose it for the next period instead.");
        if (input.ExpectedTotal != null && input.ExpectedTotal != quote.Total) throw ApiException.Conflict("The total changed. Check it and confirm again.");
        var invoice = await Bill(quote, await db.Plans.Where(p => p.Id == input.PlanId).Select(p => p.TermsJson).SingleAsync(ct), key, ct);
        db.AuditEntries.Add(new AuditEntry { UserId = tenant.UserId, Action = "Choose plan", Entity = "subscription", EntityId = invoice.Id, Details = $"{invoice.PlanName}, {invoice.Cycle.ToLowerInvariant()}, INR {invoice.Total:0.00}" });
        // Covered by credit or a code: there is nothing to pay.
        if (invoice.Total == 0) await Settle(invoice, new SubscriptionPayment { InvoiceId = invoice.Id, Amount = 0, Method = "Credit", Reference = invoice.Number }, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        entitlements.Forget(tenant.TenantId);
        return View(invoice);
    }

    // The next period on the customer's own terms, unless they chose something else for it. Runs inside Advance.
    public async Task MakeRenewal(Subscription s, CancellationToken ct)
    {
        if (await db.SubscriptionInvoices.AnyAsync(i => (i.Status == "Open" || i.Status == "Paid") && i.PeriodStart > s.EndsOn, ct)) return;
        var (terms, json, planId, version, cycle) = (PlanCatalog.Read(s.TermsJson), s.TermsJson, s.PlanId!.Value, s.PlanVersion, s.Cycle);
        if (s.NextPlanId != null)
        {
            var next = await db.Plans.AsNoTracking().SingleAsync(p => p.Id == s.NextPlanId, ct);
            var chosen = PlanCatalog.Read(next.TermsJson);
            var problems = await subscriptions.Problems(chosen, ct);
            if (problems.Count == 0) (terms, json, planId, version, cycle) = (chosen, next.TermsJson, next.Id, next.Version, s.NextCycle!);
            else
            {
                (s.NextPlanId, s.NextCycle) = (null, null);
                await notices.Tell("Your planned change was not made", $"{next.Name} is now too small for what you use, so your renewal is for {terms.Plan}. {string.Join(" ", problems)}", $"change-refused:{s.EndsOn}", ct: ct);
            }
        }
        var price = s.NextPlanId == null ? s.Price : (cycle == "Annual" ? terms.AnnualPrice : terms.MonthlyPrice) ?? s.Price;
        var start = s.EndsOn!.Value.AddDays(1);
        var quote = SubscriptionService.Total(new(planId, version, terms.Plan, cycle, "Now", "Renewal", start, (cycle == "Annual" ? start.AddYears(1) : start.AddMonths(1)).AddDays(-1), price, 0, 0, "", "", (await platform.Get(ct)).TaxPercent, 0, 0, 0, []), await subscriptions.Balance(ct));
        var invoice = await Bill(quote, json, $"renewal:{start:yyyy-MM-dd}:{await db.SubscriptionInvoices.CountAsync(i => i.PeriodStart == start, ct)}", ct);
        if (invoice.Total == 0) await Settle(invoice, new SubscriptionPayment { InvoiceId = invoice.Id, Amount = 0, Method = "Credit", Reference = invoice.Number }, ct);
        else await notices.Tell("Your renewal invoice is ready", $"Invoice {invoice.Number} for {invoice.PlanName}, INR {invoice.Total:N2}, is due on {invoice.DueOn:dd MMMM yyyy}. Pay it under Subscription.", $"renewal:{invoice.Number}", ct: ct);
    }

    static object View(SubscriptionInvoice i) => new { i.Id, i.Number, i.Status, i.Purpose, i.PlanName, i.Cycle, i.PeriodStart, i.PeriodEnd, i.Price, i.Unused, i.Discount, i.PromoCode, i.TaxRate, i.Tax, i.Credit, i.Total, i.DueOn, i.PaidAt, i.CreatedAt };

    public async Task<object> List(CancellationToken ct)
    {
        var invoices = await db.SubscriptionInvoices.AsNoTracking().OrderByDescending(i => i.Id).Take(200).ToListAsync(ct);
        var payments = await db.SubscriptionPayments.AsNoTracking().OrderByDescending(p => p.Id).Take(200).Select(p => new { p.Id, p.InvoiceId, p.Amount, p.Status, p.Method, p.Reference, p.Problem, p.CreatedAt, p.CompletedAt, refunded = db.SubscriptionRefunds.Where(r => r.PaymentId == p.Id && r.Status == "Paid").Sum(r => (decimal?)r.Amount) ?? 0m }).ToListAsync(ct);
        return new { invoices = invoices.Select(View), payments, online = OnlineReady, testMode = TestMode, instructions = (await platform.Get(ct)).PaymentInstructions };
    }

    async Task<SubscriptionInvoice> Invoice(int id, CancellationToken ct) => await db.SubscriptionInvoices.SingleOrDefaultAsync(i => i.Id == id, ct) ?? throw ApiException.NotFound("Invoice not found.");

    public async Task<(byte[] Content, string Name)> InvoicePdf(int id, CancellationToken ct)
    {
        var (i, rules) = (await Invoice(id, ct), await platform.Get(ct));
        List<(string, string)> facts = [("Billed to", i.BillTo.Replace("\n", ", ")), ("Issued", i.CreatedAt.ToOffset(TimeSpan.FromMinutes(330)).ToString("dd MMM yyyy")), ("Due", i.DueOn.ToString("dd MMM yyyy")), ("Period", $"{i.PeriodStart:dd MMM yyyy} to {i.PeriodEnd:dd MMM yyyy}"), ("Status", i.Status)];
        if (i.Status == "Open" && rules.PaymentInstructions != "") facts.Add(("How to pay", rules.PaymentInstructions));
        List<string[]> rows = [[$"{i.PlanName} plan, {i.Cycle.ToLowerInvariant()}", Pdf.Number(i.Price)]];
        if (i.Unused > 0) rows.Add(["Unused part of your earlier plan", "-" + Pdf.Number(i.Unused)]);
        if (i.Discount > 0) rows.Add([$"Discount, code {i.PromoCode}", "-" + Pdf.Number(i.Discount)]);
        if (i.Tax > 0) rows.Add([$"Tax at {i.TaxRate:0.##}%", Pdf.Number(i.Tax)]);
        if (i.Credit > 0) rows.Add(["Account credit", "-" + Pdf.Number(i.Credit)]);
        var seller = string.Join(", ", new[] { rules.SellerName, rules.SellerAddress, rules.SellerGstin == "" ? "" : "GSTIN " + rules.SellerGstin }.Where(x => x != ""));
        return (Pdf.Table("Subscription invoice", $"{i.Number} from {seller}", facts, [("Description", false), ("Amount, INR", true)], rows, [["Total", Pdf.Number(i.Total)]], "This invoice is for the use of NestStay. It is separate from the rent of your residents."), $"{i.Number}.pdf");
    }

    public async Task<(byte[] Content, string Name)> ReceiptPdf(int paymentId, CancellationToken ct)
    {
        var p = await db.SubscriptionPayments.AsNoTracking().SingleOrDefaultAsync(x => x.Id == paymentId && x.Status == "Paid", ct) ?? throw ApiException.NotFound("Receipt not found.");
        var (i, rules) = (await Invoice(p.InvoiceId, ct), await platform.Get(ct));
        var back = await db.SubscriptionRefunds.Where(r => r.PaymentId == p.Id && r.Status == "Paid").SumAsync(r => (decimal?)r.Amount, ct) ?? 0m;
        List<(string, string)> rows = [("Received from", i.BillTo.Split('\n')[0]), ("Received by", rules.SellerName), ("Invoice", i.Number), ("For", $"{i.PlanName} plan, {i.PeriodStart:dd MMM yyyy} to {i.PeriodEnd:dd MMM yyyy}"), ("Amount received", Pdf.Amount(p.Amount)), ("Method", p.Method), ("Reference", p.ProviderPaymentId ?? p.Reference), ("Received on", p.CompletedAt!.Value.ToOffset(TimeSpan.FromMinutes(330)).ToString("dd MMM yyyy"))];
        if (back > 0) rows.Add(("Refunded", Pdf.Amount(back)));
        return (Pdf.Document("Subscription receipt", $"Receipt S{p.Id}", rows, "This receipt is for the use of NestStay. It is separate from the rent of your residents."), $"NestStay-subscription-receipt-{p.Id}.pdf");
    }

    // ---- Paying online ----

    public async Task<object> Pay(int invoiceId, CancellationToken ct)
    {
        if (!await db.SubscriptionInvoices.AnyAsync(i => i.Id == invoiceId, ct)) throw ApiException.NotFound("Invoice not found.");
        var keys = Ready();
        SubscriptionPayment? payment;
        await using (var transaction = await db.BeginExclusive(tenant.TenantId, ct))
        {
            var invoice = await Invoice(invoiceId, ct);
            if (invoice.Status != "Open") throw ApiException.Conflict(invoice.Status == "Paid" ? "This invoice is already paid." : "This invoice was cancelled. Choose your plan again.");
            var recent = DateTimeOffset.UtcNow.AddMinutes(-15);
            payment = await db.SubscriptionPayments.Where(p => p.InvoiceId == invoiceId && p.Status == "Created" && p.CreatedAt > recent).OrderByDescending(p => p.Id).FirstOrDefaultAsync(ct);
            if (payment == null)
            {
                db.SubscriptionPayments.Add(payment = new SubscriptionPayment { InvoiceId = invoiceId, Amount = invoice.Total, UserId = tenant.UserId });
                await db.SaveChangesAsync(ct);
            }
            await transaction.CommitAsync(ct);
        }
        if (payment.ProviderOrderId == null)
            try
            {
                var order = await gateway.CreateOrder(keys, payment.Amount, $"neststay-plan-{payment.Id}", ct);
                await db.SubscriptionPayments.Where(p => p.Id == payment.Id && p.ProviderOrderId == null).ExecuteUpdateAsync(u => u.SetProperty(p => p.ProviderOrderId, order), ct);
                await db.Entry(payment).ReloadAsync(ct);
            }
            catch (GatewayException error)
            {
                await db.SubscriptionPayments.Where(p => p.Id == payment.Id && p.Status == "Created").ExecuteUpdateAsync(u => u.SetProperty(p => p.Status, "Failed").SetProperty(p => p.Problem, error.Message), CancellationToken.None);
                throw ApiException.Unavailable("Online payment could not be started. You have not been charged. Try again in a minute.");
            }
        return new { payment.Id, payment.Amount, amountInPaise = decimal.ToInt64(payment.Amount * 100), currency = "INR", provider = gateway.Name, script = gateway.CheckoutScript, keyId = keys.KeyId, providerOrderId = payment.ProviderOrderId };
    }

    async Task<SubscriptionPayment> Payment(int id, CancellationToken ct) => await db.SubscriptionPayments.SingleOrDefaultAsync(p => p.Id == id, ct) ?? throw ApiException.NotFound("Payment not found.");
    static object View(SubscriptionPayment p) => new { p.Id, p.InvoiceId, p.Amount, p.Status, p.Problem, p.CompletedAt };

    public async Task<object> Verify(int id, PaymentProof proof, CancellationToken ct)
    {
        var payment = await Payment(id, ct);
        if (payment.Status == "Paid") return View(payment);
        var keys = Ready();
        if (payment.ProviderOrderId == null || !gateway.VerifyCheckout(keys, payment.ProviderOrderId, proof.PaymentId, proof.Signature)) throw ApiException.Invalid("This payment could not be verified. If money left your account it will be recorded as soon as the bank confirms it.");
        try
        {
            var found = await gateway.Payment(keys, proof.PaymentId, ct);
            if (found.OrderId != payment.ProviderOrderId) throw ApiException.Invalid("This payment belongs to a different order.");
            await Conclude(payment, found, keys, ct);
        }
        catch (GatewayException) { logger.LogWarning("Subscription payment {PaymentId} is waiting for confirmation", id); }
        return View(await Payment(id, ct));
    }

    async Task Conclude(SubscriptionPayment payment, GatewayPayment found, GatewayKeys keys, CancellationToken ct)
    {
        if (found.Status == "authorized" && found.Amount == payment.Amount) found = await gateway.Capture(keys, found.Id, payment.Amount, ct);
        await using var transaction = await db.BeginExclusive(tenant.TenantId, ct);
        await Take(payment, found, ct);
        await transaction.CommitAsync(ct);
        entitlements.Forget(tenant.TenantId);
        await afterCommit.Run();
    }

    // The only place the provider's word becomes money. Runs under the workspace lock.
    async Task<string> Take(SubscriptionPayment payment, GatewayPayment found, CancellationToken ct)
    {
        await db.Entry(payment).ReloadAsync(ct);
        if (found.Status == "failed")
        {
            if (payment.Status is not ("Created" or "Cancelled")) return "Processed";
            (payment.Status, payment.Problem) = ("Failed", Short(found.Problem == "" ? "The payment was not completed." : found.Problem));
            var s = await subscriptions.Find(ct);
            subscriptions.Log("Payment failed", s, SubscriptionService.Mrr(s), SubscriptionService.PlanName(s), payment.Problem);
            await notices.Tell("A subscription payment failed", $"The payment of INR {payment.Amount:N2} did not go through: {payment.Problem} You have not been charged by NestStay. You can try again under Subscription.", $"failed:{payment.Id}", ct: ct);
            await db.SaveChangesAsync(ct);
            return "Processed";
        }
        if (found.Status is not ("captured" or "refunded")) return "Ignored";
        if (payment.Status == "Paid" || await db.SubscriptionPayments.IgnoreQueryFilters().AnyAsync(p => p.ProviderPaymentId == found.Id && p.Status == "Paid", ct)) return "Processed";
        payment.ProviderPaymentId = found.Id;
        if (found.Currency != "INR" || found.Amount != payment.Amount || found.Status == "refunded")
        {
            (payment.Status, payment.Problem) = ("Review", found.Status == "refunded" ? "The provider has already returned this payment." : $"The provider reports {found.Currency} {found.Amount:0.00} for an order of INR {payment.Amount:0.00}.");
            await db.SaveChangesAsync(ct);
            logger.LogError("Subscription payment {PaymentId} does not match and needs review", payment.Id);
            return "Processed";
        }
        await Settle(await Invoice(payment.InvoiceId, ct), payment, ct);
        return "Processed";
    }

    static string Short(string text) => text.Length <= 300 ? text : text[..299] + "…";

    async Task Settle(SubscriptionInvoice invoice, SubscriptionPayment payment, CancellationToken ct)
    {
        (payment.Status, payment.CompletedAt, payment.Problem) = ("Paid", DateTimeOffset.UtcNow, "");
        if (payment.Id == 0) db.SubscriptionPayments.Add(payment);
        if (invoice.Status == "Open")
        {
            (invoice.Status, invoice.PaidAt) = ("Paid", DateTimeOffset.UtcNow);
            await subscriptions.Apply(invoice, Clock.Today, ct);
            // Any other open invoice was worked out for the plan as it was before this payment. The right one is made again.
            await subscriptions.VoidOpen(ct, except: invoice.Id);
            await notices.Tell("Payment received", $"Thank you. INR {payment.Amount:N2} was received for invoice {invoice.Number}. Your {invoice.PlanName} plan is paid until {invoice.PeriodEnd:dd MMMM yyyy}.", $"paid:{invoice.Number}", ct: ct);
        }
        // Money that arrived after its invoice was settled or cancelled is the customer's, and waits for their next invoice.
        else if (payment.Amount > 0)
        {
            db.SubscriptionCredits.Add(new SubscriptionCredit { Amount = payment.Amount, Reason = $"Paid for invoice {invoice.Number}, which was already {invoice.Status.ToLowerInvariant()}", InvoiceId = invoice.Id });
            logger.LogWarning("Subscription payment {Reference} arrived for an invoice that is {Status}; it was kept as credit", payment.ProviderPaymentId ?? payment.Reference, invoice.Status);
        }
        db.AuditEntries.Add(new AuditEntry { UserId = tenant.UserId == 0 ? null : tenant.UserId, Action = "Subscription payment", Entity = "subscription", EntityId = invoice.Id, Details = $"INR {payment.Amount:0.00}, {payment.Method}, {invoice.Number}" });
        await db.SaveChangesAsync(ct);
    }

    // ---- Messages from the provider ----

    public bool Genuine(byte[] body, string signature) => Keys() is { } keys && gateway.VerifyMessage(keys, body, signature);

    public async Task Receive(byte[] body, string eventId, WorkspaceScopes scopes, CancellationToken ct)
    {
        if (gateway.Read(body) is not { } message) throw ApiException.Invalid("The message could not be read.");
        if (eventId.Length is 0 or > 80) eventId = Convert.ToHexString(SHA256.HashData(body));
        if (await db.PlatformGatewayEvents.AnyAsync(e => e.EventId == eventId, ct)) return;
        var (order, refund) = (message.Payment?.OrderId, message.Refund);
        var owner = order != null ? await db.SubscriptionPayments.IgnoreQueryFilters().Where(p => p.ProviderOrderId == order).Select(p => (int?)p.TenantId).SingleOrDefaultAsync(ct)
            : refund != null ? await db.SubscriptionPayments.IgnoreQueryFilters().Where(p => p.ProviderPaymentId == refund.PaymentId).Select(p => (int?)p.TenantId).SingleOrDefaultAsync(ct) : null;
        var entry = new PlatformGatewayEvent { EventId = eventId, Type = message.Type.Length > 40 ? message.Type[..40] : message.Type, Status = "Unmatched", ProviderPaymentId = message.Payment?.Id ?? refund?.PaymentId, Amount = refund?.Amount ?? message.Payment?.Amount ?? 0 };
        if (owner is not { } tenantId) { entry.Note = "Not started in NestStay."; db.PlatformGatewayEvents.Add(entry); await db.SaveChangesAsync(ct); return; }
        await using var scope = scopes.For(tenantId);
        await scope.ServiceProvider.GetRequiredService<SubscriptionBilling>().Record(message, entry, ct);
    }

    // The event and what it caused are saved together, so a message that failed half way is handled again when it is resent.
    async Task Record(GatewayMessage message, PlatformGatewayEvent entry, CancellationToken ct)
    {
        await using var transaction = await db.BeginExclusive(tenant.TenantId, ct);
        if (await db.PlatformGatewayEvents.AnyAsync(e => e.EventId == entry.EventId, ct)) return;
        db.PlatformGatewayEvents.Add(entry);
        entry.Status = "Ignored";
        if (message.Type is "payment.captured" or "order.paid" or "payment.failed" && message.Payment is { } found)
            entry.Status = await Take(await db.SubscriptionPayments.SingleAsync(p => p.ProviderOrderId == found.OrderId, ct), found, ct);
        else if (message.Type is "refund.processed" or "refund.failed" && message.Refund is { } back)
        {
            var refund = await db.SubscriptionRefunds.SingleOrDefaultAsync(r => r.ProviderRefundId == back.Id, ct)
                ?? await db.SubscriptionRefunds.Where(r => r.Status == "Processing" && r.ProviderRefundId == null && r.Amount == back.Amount && db.SubscriptionPayments.Any(p => p.Id == r.PaymentId && p.ProviderPaymentId == back.PaymentId)).OrderBy(r => r.Id).FirstOrDefaultAsync(ct);
            if (refund == null) (entry.Status, entry.Note) = ("Unmatched", "This refund was not started in NestStay.");
            else { await Finish(refund, back with { Status = message.Type == "refund.processed" ? "processed" : "failed" }, ct); entry.Status = "Processed"; }
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        entitlements.Forget(tenant.TenantId);
        await afterCommit.Run();
    }

    // Asks about payments that never reported back.
    public async Task Sync(CancellationToken ct)
    {
        if (Keys() is not { } keys) return;
        DateTimeOffset oldest = DateTimeOffset.UtcNow.AddDays(-5), settled = DateTimeOffset.UtcNow.AddMinutes(-5), expired = DateTimeOffset.UtcNow.AddDays(-1);
        foreach (var payment in await db.SubscriptionPayments.Where(p => p.ProviderOrderId != null && p.Status != "Paid" && p.Status != "Review" && p.CreatedAt > oldest && p.CreatedAt < settled).Take(20).ToListAsync(ct))
            try
            {
                var found = await gateway.OrderPayments(keys, payment.ProviderOrderId!, ct);
                if ((found.FirstOrDefault(p => p.Status == "captured") ?? found.FirstOrDefault(p => p.Status == "authorized")) is { } good) await Conclude(payment, good, keys, ct);
                else if (payment.Status == "Created" && found.LastOrDefault(p => p.Status == "failed") is { } bad) await Conclude(payment, bad, keys, ct);
                else if (payment.Status == "Created" && payment.CreatedAt < expired) await db.SubscriptionPayments.Where(p => p.Id == payment.Id && p.Status == "Created").ExecuteUpdateAsync(u => u.SetProperty(p => p.Status, "Cancelled").SetProperty(p => p.Problem, "Not completed within a day."), ct);
            }
            catch (GatewayException) { return; }
        foreach (var id in await db.SubscriptionRefunds.Where(r => r.Status == "Processing").Select(r => r.Id).ToListAsync(ct)) await SendRefund(id, ct);
    }

    // ---- For platform administrators, inside PlatformWork ----

    public async Task<string> RecordOffline(int invoiceId, OfflinePayment input, CancellationToken ct)
    {
        if (input.Method is not ("Bank transfer" or "UPI" or "Cheque")) throw ApiException.Invalid("Choose bank transfer, UPI or cheque.");
        var (invoice, reference) = (await Invoice(invoiceId, ct), input.Reference.Trim());
        if (invoice.Status != "Open") throw ApiException.Conflict($"This invoice is already {invoice.Status.ToLowerInvariant()}.");
        if (reference.Length < 4) throw ApiException.Invalid("Enter the bank's reference for this payment.");
        if (await db.SubscriptionPayments.IgnoreQueryFilters().AnyAsync(p => p.Status == "Paid" && p.Reference == reference, ct)) throw ApiException.Conflict("A payment with this reference is already recorded.");
        await Settle(invoice, new SubscriptionPayment { InvoiceId = invoice.Id, Amount = invoice.Total, Method = input.Method, Reference = reference }, ct);
        return $"{invoice.Number}, INR {invoice.Total:0.00}, {input.Method} {reference}";
    }

    public async Task<string> Void(int invoiceId, CancellationToken ct)
    {
        var invoice = await Invoice(invoiceId, ct);
        if (invoice.Status != "Open") throw ApiException.Conflict("Only an open invoice can be cancelled.");
        await subscriptions.VoidOpen(ct, invoiceId);
        return invoice.Number;
    }

    public string Credit(decimal amount, string reason, decimal balance, int userId)
    {
        if (amount == 0 || Math.Abs(amount) > 10_000_000 || decimal.Round(amount, 2) != amount || string.IsNullOrWhiteSpace(reason)) throw ApiException.Invalid("Enter an amount and a reason.");
        if (balance + amount < 0) throw ApiException.Conflict($"The customer has INR {balance:0.00} of credit, so no more than that can be taken back.");
        db.SubscriptionCredits.Add(new SubscriptionCredit { Amount = amount, Reason = reason.Trim(), UserId = userId });
        return $"INR {amount:0.00}: {reason.Trim()}";
    }

    public async Task<(int Id, string Details)> StartRefund(int paymentId, RefundInput input, string? key, int userId, CancellationToken ct)
    {
        if (key != null && await db.SubscriptionRefunds.AsNoTracking().SingleOrDefaultAsync(r => r.IdempotencyKey == key, ct) is { } earlier)
            return earlier.PaymentId == paymentId && earlier.Amount == input.Amount ? (earlier.Id, "Repeated request") : throw ApiException.Conflict("This Idempotency-Key was used for a different refund.");
        var payment = await Payment(paymentId, ct);
        if (payment.Status != "Paid" || payment.Amount == 0) throw ApiException.Conflict("Only money that was received can be returned.");
        var left = payment.Amount - (await db.SubscriptionRefunds.Where(r => r.PaymentId == paymentId && r.Status != "Failed").SumAsync(r => (decimal?)r.Amount, ct) ?? 0m);
        if (input.Amount <= 0 || !Money.Valid(input.Amount) || input.Amount > left) throw ApiException.Invalid($"Enter an amount up to INR {left:0.00}.");
        // A payment that was kept as credit is returned from that credit, so the customer never has the same money twice.
        var invoice = await Invoice(payment.InvoiceId, ct);
        var kept = invoice.Status != "Paid" || await db.SubscriptionPayments.AnyAsync(p => p.InvoiceId == invoice.Id && p.Status == "Paid" && (p.CompletedAt < payment.CompletedAt || p.CompletedAt == payment.CompletedAt && p.Id < payment.Id), ct);
        if (kept && await subscriptions.Balance(ct) is var credit && credit < input.Amount) throw ApiException.Conflict($"This payment was kept as credit, and INR {credit:0.00} of the customer's credit is left. No more than that can be returned.");
        var online = payment.Method == "Online";
        if (online) Ready();
        else if (string.IsNullOrWhiteSpace(input.Reference)) throw ApiException.Invalid("This was not paid online. Return the money yourself first, then enter the bank's reference.");
        var refund = new SubscriptionRefund { PaymentId = paymentId, Amount = input.Amount, Reason = input.Reason.Trim(), UserId = userId, IdempotencyKey = key };
        if (!online) (refund.Status, refund.Reference, refund.CompletedAt) = ("Paid", input.Reference!.Trim(), DateTimeOffset.UtcNow);
        db.SubscriptionRefunds.Add(refund);
        await db.SaveChangesAsync(ct);
        if (kept) db.SubscriptionCredits.Add(new SubscriptionCredit { Amount = -input.Amount, Reason = FromCredit(refund), InvoiceId = invoice.Id, UserId = userId });
        await db.SaveChangesAsync(ct);
        return (refund.Id, $"INR {input.Amount:0.00} of payment {paymentId}: {input.Reason.Trim()}");
    }

    // Safe to repeat: the refund's own id is the provider's idempotency key.
    public async Task<object> SendRefund(int id, CancellationToken ct)
    {
        var row = await db.SubscriptionRefunds.AsNoTracking().Where(r => r.Id == id).Select(r => new { r.Status, r.Amount, r.ProviderRefundId, Payment = db.SubscriptionPayments.Where(p => p.Id == r.PaymentId).Select(p => p.ProviderPaymentId).First() }).SingleAsync(ct);
        if (row.Status == "Processing" && row.Payment != null && Keys() is { } keys)
        {
            GatewayRefund? result = null;
            try { result = row.ProviderRefundId is { } known ? await gateway.RefundStatus(keys, known, ct) : await gateway.Refund(keys, row.Payment, row.Amount, $"neststay-plan-refund-{id}", ct); }
            catch (GatewayException error) when (!error.Refused || row.ProviderRefundId != null) { logger.LogWarning("Subscription refund {RefundId} is waiting for the provider", id); }
            catch (GatewayException) { result = new("", row.Payment, row.Amount, "failed"); }
            if (result != null)
            {
                await using var transaction = await db.BeginExclusive(tenant.TenantId, ct);
                var refund = await db.SubscriptionRefunds.SingleAsync(r => r.Id == id, ct);
                await db.Entry(refund).ReloadAsync(ct);
                await Finish(refund, result, ct);
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
            }
        }
        return await db.SubscriptionRefunds.AsNoTracking().Where(r => r.Id == id).Select(r => new { r.Id, r.Amount, r.Status, r.Reason }).SingleAsync(ct);
    }

    static string FromCredit(SubscriptionRefund refund) => $"Returned to the customer, refund R{refund.Id}";

    async Task Finish(SubscriptionRefund refund, GatewayRefund result, CancellationToken ct)
    {
        if (refund.Status != "Processing") return;
        if (result.Id != "") refund.ProviderRefundId = result.Id;
        if (result.Status is "processed" or "failed") (refund.Status, refund.CompletedAt) = (result.Status == "processed" ? "Paid" : "Failed", DateTimeOffset.UtcNow);
        // The money never left, so credit that was taken for it comes back.
        var reason = FromCredit(refund);
        if (refund.Status == "Failed" && await db.SubscriptionCredits.Where(c => c.Reason == reason).SumAsync(c => (decimal?)c.Amount, ct) is < 0 and var taken)
            db.SubscriptionCredits.Add(new SubscriptionCredit { Amount = -taken, Reason = $"Refund R{refund.Id} did not go through" });
    }
}
