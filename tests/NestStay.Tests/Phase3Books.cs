using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

// Online payments, the books, the bank statement and the reports.
public partial class Workflows
{
    // Stands in for the payment provider. It keeps its own orders and payments, as the real one does, and no request leaves the machine.
    sealed class TestBank : HttpMessageHandler
    {
        public const string KeyId = "rzp_test_0123456789", Secret = "test-secret", MessageSecret = "test-message-secret";
        public readonly Dictionary<string, (long Amount, List<string> Payments)> Orders = [];
        public readonly Dictionary<string, JsonObject> Payments = [];
        public readonly Dictionary<string, JsonObject> Refunds = [];
        public readonly List<string> Calls = [];
        public bool Down, RefuseRefunds;
        public string RefundStatus = "processed";
        int number;

        public static string Sign(string text, string secret) => Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(text)));
        // What happens on the provider's own page.
        public string PayFor(string order, string status = "captured", long? amount = null, string currency = "INR")
        {
            lock (this)
            {
                var id = $"pay_{++number:00000000}";
                Payments[id] = new() { ["id"] = id, ["order_id"] = order, ["amount"] = amount ?? Orders[order].Amount, ["currency"] = currency, ["status"] = status, ["error_description"] = status == "failed" ? "The bank declined the card" : null };
                Orders[order].Payments.Add(id);
                return id;
            }
        }
        public string Message(string type, string payment) => new JsonObject { ["event"] = type, ["payload"] = new JsonObject { ["payment"] = new JsonObject { ["entity"] = Payments[payment].DeepClone() } } }.ToJsonString();
        public string RefundMessage(string type, string refund) => new JsonObject { ["event"] = type, ["payload"] = new JsonObject { ["refund"] = new JsonObject { ["entity"] = Refunds.Values.First(r => r["id"]!.ToString() == refund).DeepClone() } } }.ToJsonString();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content == null ? null : JsonNode.Parse(await request.Content.ReadAsStringAsync(cancellationToken));
            await Task.Delay(20, cancellationToken);
            lock (this)
            {
                var path = request.RequestUri!.AbsolutePath["/v1/".Length..];
                Calls.Add($"{request.Method} {path}");
                static HttpResponseMessage Answer(HttpStatusCode status, JsonNode? content = null) => new(status) { Content = new StringContent(content?.ToJsonString() ?? "{}") };
                if (Down) return Answer(HttpStatusCode.ServiceUnavailable);
                if (request.Headers.Authorization?.Parameter != Convert.ToBase64String(Encoding.UTF8.GetBytes($"{KeyId}:{Secret}"))) return Answer(HttpStatusCode.Unauthorized);
                var parts = path.Split('/');
                switch (parts)
                {
                    case ["orders"]: var id = $"order_{++number:00000000}"; Orders[id] = ((long)body!["amount"]!, []); return Answer(HttpStatusCode.OK, new JsonObject { ["id"] = id });
                    case ["orders", var order, "payments"]: return Answer(HttpStatusCode.OK, new JsonObject { ["items"] = new JsonArray(Orders[order].Payments.Select(p => (JsonNode)Payments[p].DeepClone()).ToArray()) });
                    case ["payments"]: return Answer(HttpStatusCode.OK, new JsonObject { ["items"] = new JsonArray() });
                    case ["payments", var payment]: return Payments.TryGetValue(payment, out var found) ? Answer(HttpStatusCode.OK, found.DeepClone()) : Answer(HttpStatusCode.BadRequest);
                    case ["payments", var payment, "capture"]: Payments[payment]["status"] = "captured"; return Answer(HttpStatusCode.OK, Payments[payment].DeepClone());
                    case ["payments", var payment, "refund"]:
                        if (RefuseRefunds) return Answer(HttpStatusCode.BadRequest);
                        var key = request.Headers.GetValues("X-Refund-Idempotency").Single();
                        if (!Refunds.ContainsKey(key)) Refunds[key] = new() { ["id"] = $"rfnd_{++number:00000000}", ["payment_id"] = payment, ["amount"] = (long)body!["amount"]!, ["status"] = RefundStatus };
                        return Answer(HttpStatusCode.OK, Refunds[key].DeepClone());
                    case ["refunds", var refund]: return Answer(HttpStatusCode.OK, Refunds.Values.First(r => r["id"]!.ToString() == refund).DeepClone());
                    default: return Answer(HttpStatusCode.NotFound);
                }
            }
        }
    }

    // The demo workspace with online payment switched on, and a resident who owes the given invoices.
    async Task<(TestBank Bank, WebApplicationFactory<Program> Server, string Owner, string Resident, int Id, string Hook, List<int> Invoices)> OnlineWorkspace(params decimal[] amounts)
    {
        var bank = new TestBank();
        var server = api.WithWebHostBuilder(b => b.ConfigureServices(s => s.AddHttpClient("payments").ConfigurePrimaryHttpMessageHandler(() => bank)));
        bare = server.CreateClient();
        string owner = await TokenFor("owner@neststay.local"), resident = await ResidentToken();
        var id = Database(db => db.Residents.IgnoreQueryFilters().Single(r => r.Email == "resident@neststay.local").Id);
        var open = (await Owes(owner, id)).Due;
        if (open > 0) await Ok("POST", "receipts", owner, new { residentId = id, amount = open, method = "Cash", receivedOn = today });
        var invoices = new List<int>();
        foreach (var amount in amounts) invoices.Add((int)(await Ok("POST", "billing/charges", owner, new { residentId = id, kind = "Service", description = $"Service {invoices.Count}", amount, dueDate = On(invoices.Count) }))["invoice"]!["id"]!);
        var saved = await Ok("PUT", "payment-gateway", owner, new { keyId = TestBank.KeyId, secret = TestBank.Secret, webhookSecret = TestBank.MessageSecret, enabled = true });
        return (bank, server, owner, resident, id, saved["webhookPath"]!.ToString()["/api/".Length..], invoices);
    }
    async Task<HttpResponseMessage> Hook(string path, string body, string? signature = null, string? eventId = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/" + path) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.Add("X-Razorpay-Signature", signature ?? TestBank.Sign(body, TestBank.MessageSecret));
        if (eventId != null) request.Headers.Add("X-Razorpay-Event-Id", eventId);
        return await bare!.SendAsync(request);
    }
    static object Proof(string order, string payment, string secret = TestBank.Secret) => new { paymentId = payment, signature = TestBank.Sign($"{order}|{payment}", secret) };

    [Fact]
    public async Task AnOnlinePaymentCountsOnlyWhenTheProviderConfirmsIt()
    {
        var (bank, server, owner, resident, id, hook, invoices) = await OnlineWorkspace(700, 300);
        using var _ = server;
        Assert.Equal((1000m, 0m), await Owes(owner, id));
        // The amount is checked against what is owed, and nobody can pay another person's invoice.
        foreach (var bad in new object[] { new { amount = 1000.01 }, new { amount = 0 }, new { amount = 10.001 } }) Assert.Equal(400, await Status("POST", "resident/online-payments", resident, bad));
        Assert.Equal(409, await Status("POST", "resident/online-payments", resident, new { invoiceIds = new[] { invoices[0], 999999 } }));

        var starts = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Send("POST", "resident/online-payments", resident, new { }, "pay-1")));
        var answers = new List<JsonNode>();
        foreach (var s in starts) { Assert.Equal(200, (int)s.StatusCode); answers.Add(await Body(s)); }
        var order = answers[0];
        Assert.Single(answers.Select(a => $"{a["id"]} {a["providerOrderId"]}").Distinct());
        Assert.Equal((1000m, 100000L, TestBank.KeyId), ((decimal)order["amount"]!, (long)order["amountInPaise"]!, order["keyId"]!.ToString()));
        Assert.DoesNotContain(TestBank.Secret, order.ToJsonString());
        Assert.Equal(409, (int)(await Send("POST", "resident/online-payments", resident, new { amount = 5 }, "pay-1")).StatusCode);

        string providerOrder = order["providerOrderId"]!.ToString(), verify = $"resident/online-payments/{order["id"]}/verify";
        // A made-up signature, a payment for another order and a failed payment record nothing.
        var payment = bank.PayFor(providerOrder);
        Assert.Equal(400, await Status("POST", verify, resident, new { paymentId = payment, signature = new string('0', 64) }));
        Assert.Equal(400, await Status("POST", verify, resident, Proof(providerOrder, payment, "another-secret")));
        Assert.Equal(400, await Status("POST", verify, resident, Proof("order_other", payment)));
        Assert.Equal((1000m, 0m), await Owes(owner, id));
        // The provider does not answer: still waiting, not paid.
        bank.Down = true;
        Assert.Equal("Created", (await Ok("POST", verify, resident, Proof(providerOrder, payment)))["status"]!.ToString());
        bank.Down = false;

        // The browser and the provider's message arrive together, several times.
        var message = bank.Message("payment.captured", payment);
        var all = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Send("POST", verify, resident, Proof(providerOrder, payment))).Concat(Enumerable.Range(0, 3).Select(_ => Hook(hook, message, eventId: "evt-1"))).Append(Hook(hook, message, eventId: "evt-resent-by-hand")).Append(Hook(hook, bank.Message("order.paid", payment), eventId: "evt-2")));
        Assert.All(all, r => Assert.Equal(200, (int)r.StatusCode));
        Assert.Equal((0m, 0m), await Owes(owner, id));
        Assert.Equal(1, Database(db => db.Receipts.IgnoreQueryFilters().Count(r => r.GatewayPaymentId == payment)));
        Assert.Equal(3, Database(db => db.GatewayEvents.IgnoreQueryFilters().Count()));
        var money = await Ok("GET", "resident/money", resident);
        Assert.Equal((0m, true, "Paid"), ((decimal)money["due"]!, (bool)money["online"]!, money["attempts"]![0]!["status"]!.ToString()));
        var receipt = (int)money["attempts"]![0]!["receiptId"]!;
        var pdf = await Bytes($"resident/money/receipts/{receipt}", resident);
        Assert.Equal(pdf, await Bytes($"receipts/{receipt}/pdf", owner));
        Assert.Contains("(INR 1,000.00)", Encoding.Latin1.GetString(pdf));
        // Nothing is left to pay, and an online receipt is undone through a refund, not by reversing it.
        Assert.Equal(409, await Status("POST", "resident/online-payments", resident, new { }));
        Assert.Equal(409, await Status("POST", $"receipts/{receipt}/reverse", owner, new { reason = "Mistake" }));
    }

    [Fact]
    public async Task PaymentMessagesAreTrustedOnlyWithAValidSignature()
    {
        var (bank, server, owner, resident, id, hook, invoices) = await OnlineWorkspace(500, 400, 300);
        using var _ = server;
        async Task<(int Id, string Provider)> Start(params int[] chosen) { var o = await Ok("POST", "resident/online-payments", resident, new { invoiceIds = chosen }); return ((int)o["id"]!, o["providerOrderId"]!.ToString()); }
        async Task<(string Status, string Problem)> State(int order) { var o = await Ok("GET", $"resident/online-payments/{order}", resident); return (o["status"]!.ToString(), o["problem"]!.ToString()); }
        var first = await Start(invoices[0]);
        var paid = bank.PayFor(first.Provider);
        var message = bank.Message("payment.captured", paid);
        Assert.Equal(400, (int)(await Hook(hook, message, TestBank.Sign(message, TestBank.Secret))).StatusCode);
        Assert.Equal(400, (int)(await Hook(hook, message.Replace("50000", "1"), TestBank.Sign(message, TestBank.MessageSecret))).StatusCode);
        Assert.Equal(400, (int)(await Hook(hook, message, "")).StatusCode);
        Assert.Equal(404, (int)(await Hook("public/gateway/unknown", message)).StatusCode);
        Assert.Equal(400, (int)(await Hook(hook, "not json")).StatusCode);
        Assert.Equal((1200m, 0), ((await Owes(owner, id)).Due, Database(db => db.GatewayEvents.IgnoreQueryFilters().Count())));

        // Declined first, then paid with another card on the same order.
        var declined = bank.PayFor(first.Provider, "failed");
        Assert.Equal(200, (int)(await Hook(hook, bank.Message("payment.failed", declined))).StatusCode);
        Assert.Equal(("Failed", "The bank declined the card"), await State(first.Id));
        Assert.Equal(200, (int)(await Hook(hook, message)).StatusCode);
        Assert.Equal(("Paid", ""), await State(first.Id));
        // A late failure message does not undo it.
        Assert.Equal(200, (int)(await Hook(hook, bank.Message("payment.failed", declined), eventId: "late")).StatusCode);
        Assert.Equal("Paid", (await State(first.Id)).Status);
        Assert.Equal(700m, (await Owes(owner, id)).Due);

        // The wrong amount is never recorded. It waits for a person.
        var second = await Start(invoices[1]);
        Assert.Equal(200, (int)(await Hook(hook, bank.Message("payment.captured", bank.PayFor(second.Provider, amount: 100)))).StatusCode);
        Assert.Equal("Review", (await State(second.Id)).Status);
        Assert.Equal(700m, (await Owes(owner, id)).Due);
        var order = bank.Orders.Keys.First();
        bank.Orders["order_elsewhere"] = (100, []);
        Assert.Equal(200, (int)(await Hook(hook, bank.Message("payment.captured", bank.PayFor("order_elsewhere")))).StatusCode);
        Assert.Single((await Ok("GET", "online-payments/unmatched", owner)).AsArray());
        Assert.Equal(1, (int)(await Ok("GET", "online-payments?status=Problem&page=1", owner))["total"]!);
        Assert.Contains("online payment to check", (await Ok("GET", "dashboard/action-center", owner)).ToJsonString());

        // Paid in cash while the payment page was open: the online money becomes an advance.
        var third = await Start(invoices[2]);
        await Ok("POST", "payments", owner, new { invoiceId = invoices[2], amount = 300, method = "Cash", paidOn = today });
        Assert.Equal(200, (int)(await Hook(hook, bank.Message("payment.captured", bank.PayFor(third.Provider)))).StatusCode);
        Assert.Equal((400m, 300m), await Owes(owner, id));

        // The page was closed and every message was lost. Asking the provider finds the payment.
        var fourth = await Start(invoices[1]);
        Assert.Equal(204, await Status("POST", $"resident/online-payments/{fourth.Id}/cancel", resident));
        bank.PayFor(fourth.Provider, "authorized");
        var earlier = DateTimeOffset.UtcNow.AddMinutes(-30);
        Database(db => db.PaymentOrders.IgnoreQueryFilters().ExecuteUpdate(s => s.SetProperty(o => o.CreatedAt, earlier)));
        var checks = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Ok("POST", "online-payments/sync", owner)));
        Assert.Equal("Paid", (await State(fourth.Id)).Status);
        Assert.Equal((0m, 300m), await Owes(owner, id));
        Assert.Equal(3, Database(db => db.Receipts.IgnoreQueryFilters().Count(r => r.GatewayPaymentId != null)));
    }

    [Fact]
    public async Task AnOnlineRefundIsSentOnceAndFollowedToTheEnd()
    {
        var (bank, server, owner, resident, id, hook, invoices) = await OnlineWorkspace(500);
        using var _ = server;
        var order = await Ok("POST", "resident/online-payments", resident, new { });
        await Ok("POST", "payments", owner, new { invoiceId = invoices[0], amount = 500, method = "Cash", paidOn = today });
        var payment = bank.PayFor(order["providerOrderId"]!.ToString());
        Assert.Equal(200, (int)(await Hook(hook, bank.Message("payment.captured", payment))).StatusCode);
        var receipt = Database(db => db.Receipts.IgnoreQueryFilters().Single(r => r.GatewayPaymentId == payment).Id);
        async Task<int> Ask(decimal amount) { await Ok("POST", "refunds", owner, new { residentId = id, source = "Advance", amount, reason = "Paid twice", receiptId = receipt }); return (int)(await Ok("GET", "refunds?page=1", owner))["items"]![0]!["id"]!; }
        async Task<JsonNode> Row(int refund) => (await Ok("GET", "refunds?page=1", owner))["items"]!.AsArray().Single(r => (int)r!["id"]! == refund)!;
        var one = await Ask(200);
        if ((await Row(one))["status"]!.ToString() == "Requested") await Ok("POST", $"refunds/{one}/approve", owner);
        // No answer: nobody knows yet, so it stays in progress and cannot be paid by hand as well.
        bank.Down = true;
        Assert.Equal("Processing", (await Ok("POST", $"payment-gateway/refunds/{one}", owner))["status"]!.ToString());
        Assert.Equal(409, await Status("POST", $"refunds/{one}/pay", owner, new { method = "Cash", paidOn = today }));
        Assert.Equal(409, await Status("POST", $"payment-gateway/refunds/{one}", owner));
        (bank.Down, bank.RefundStatus) = (false, "pending");
        await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Ok("POST", "online-payments/sync", owner)));
        Assert.Single(bank.Refunds);
        Assert.Equal("Processing", (await Row(one))["status"]!.ToString());
        var sent = bank.Refunds.Values.Single();
        sent["status"] = "processed";
        await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Hook(hook, bank.RefundMessage("refund.processed", sent["id"]!.ToString()), eventId: "refund-1")));
        Assert.Equal("Paid", (await Row(one))["status"]!.ToString());
        Assert.Equal((0m, 300m), await Owes(owner, id));

        // Refused by the provider: the owner can try again with a fresh request, or pay directly.
        (bank.RefuseRefunds, bank.RefundStatus) = (true, "processed");
        var two = await Ask(300);
        if ((await Row(two))["status"]!.ToString() == "Requested") await Ok("POST", $"refunds/{two}/approve", owner);
        Assert.Equal("Approved", (await Ok("POST", $"payment-gateway/refunds/{two}", owner))["status"]!.ToString());
        bank.RefuseRefunds = false;
        await Once(4, 200, 409, () => Send("POST", $"payment-gateway/refunds/{two}", owner));
        Assert.Equal((2, 50000L), (bank.Refunds.Count, bank.Refunds.Values.Sum(r => (long)r["amount"]!)));
        Assert.Equal((0m, 0m), await Owes(owner, id));
        Assert.Equal("Paid", (await Ok("GET", "resident/money", resident))["refunds"]![0]!["status"]!.ToString());
    }

    [Fact]
    public async Task PaymentKeysAreKeptSecretAndLiveKeysAreRefusedInDevelopment()
    {
        var (bank, server, owner, resident, _, hook, _) = await OnlineWorkspace(100);
        using var _ = server;
        var stored = Database(db => db.GatewayAccounts.IgnoreQueryFilters().AsNoTracking().Single());
        Assert.DoesNotContain(TestBank.Secret, stored.SecretProtected + Encoding.UTF8.GetString(Convert.FromBase64String(stored.SecretProtected)));
        var shown = (await Ok("GET", "payment-gateway", owner)).ToJsonString();
        Assert.DoesNotContain("secret\":\"", shown, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(TestBank.MessageSecret, shown);
        Assert.Equal(400, await Status("PUT", "payment-gateway", owner, new { keyId = "rzp_live_0123456789", secret = "x", webhookSecret = "y", enabled = true }));
        Assert.Equal(400, await Status("PUT", "payment-gateway", owner, new { keyId = "rzp_test_9999999999", enabled = true }));
        Assert.True((bool)(await Ok("POST", "payment-gateway/check", owner))["ok"]!);
        await Ok("PUT", "payment-gateway", owner, new { keyId = TestBank.KeyId, secret = "wrong", enabled = true });
        Assert.False((bool)(await Ok("POST", "payment-gateway/check", owner))["ok"]!);
        // Keys that reach the database some other way are not used either.
        bank.Calls.Clear();
        Database(db => db.GatewayAccounts.IgnoreQueryFilters().ExecuteUpdate(s => s.SetProperty(a => a.KeyId, "rzp_live_0123456789")));
        Assert.Equal(503, await Status("POST", "resident/online-payments", resident, new { }));
        Assert.Empty(bank.Calls);
        Assert.False((bool)(await Ok("GET", "resident/money", resident))["online"]!);
        // Another workspace has its own settings, and its own empty lists.
        var stranger = await OwnerToken();
        Assert.Equal("", (await Ok("GET", "payment-gateway", stranger))["keyId"]!.ToString());
        Assert.Equal(0, (int)(await Ok("GET", "online-payments?page=1", stranger))["total"]!);
    }

    [Fact]
    public async Task ExpensesNeedApprovalRepeatAndReachTheCashbook()
    {
        var owner = await OwnerToken();
        int property = await NewProperty(owner, "Palm"), other = await NewProperty(owner, "Lake");
        await Ok("PUT", $"billing/settings/{property}", owner, Billing(approvalOver: 1000));
        var accountant = (await Staff(owner, "Accountant", property)).Token;
        object Entry(string category, decimal amount, int at, string method = "Cash") => new { propertyId = at, data = new { category, subject = category, amount = amount.ToString(System.Globalization.CultureInfo.InvariantCulture), date = today, method, paidTo = "Ravi Stores" } };
        async Task<JsonNode> Book(string query = "") => await Ok("GET", "cashbook" + query, owner);
        async Task<(decimal In, decimal Out, decimal Closing)> Totals(string query = "") { var b = await Book(query); return ((decimal)b["received"]!, (decimal)b["paid"]!, (decimal)b["closing"]!); }

        await Ok("POST", "records/expenses", accountant, Entry("Food", 400, property));
        var large = (int)(await Ok("POST", "records/expenses", accountant, Entry("Maintenance", 2500, property, "UPI")))["id"]!;
        await Ok("POST", "records/income", accountant, Entry("Laundry", 150, property));
        Assert.Equal((150m, 400m, -250m), await Totals());
        Assert.Equal(1, (int)(await Ok("GET", "records/expenses?status=Awaiting approval&page=1", owner))["total"]!);
        Assert.Equal(403, await Status("PATCH", $"records/expenses/{large}", accountant, new { status = "Recorded" }));
        Assert.Contains("approve", (await Ok("GET", "dashboard/action-center", owner)).ToJsonString(), StringComparison.OrdinalIgnoreCase);
        await Ok("PATCH", $"records/expenses/{large}", owner, new { status = "Recorded" });
        Assert.Equal((150m, 2900m, -2750m), await Totals());
        Assert.Equal((0m, 2500m, -2500m), await Totals("?method=UPI"));
        foreach (var bad in new[] { Entry("Food", -1, property), Entry("Food", 1.001m, property), Entry("Food", 1, property, "Barter") }) Assert.Equal(400, await Status("POST", "records/expenses", owner, bad));

        // The bill is kept with the expense and only people who can see the property can open it.
        await Ok("POST", $"cashbook/entries/{large}/files", accountant, Upload("bill.pdf", "application/pdf", "%PDF-1.7\nbill"u8.ToArray()));
        Assert.Equal(400, await Status("POST", $"cashbook/entries/{large}/files", accountant, Upload("bill.pdf", "application/pdf", "MZ"u8.ToArray())));
        var file = (int)(await Ok("GET", $"cashbook/entries/{large}/files", accountant))[0]!["id"]!;
        Assert.Equal("%PDF-1.7\nbill"u8.ToArray(), await Bytes($"cashbook/entries/{large}/files/{file}", owner));
        var outsider = (await Staff(owner, "Accountant", other)).Token;
        Assert.Equal((404, 404, 404), (await Status("GET", $"cashbook/entries/{large}/files", outsider), await Status("GET", $"cashbook/entries/{large}/files/{file}", outsider), await Status("GET", $"cashbook/entries/{large}/files", await OwnerToken())));
        Assert.Equal(0m, (decimal)(await Ok("GET", "cashbook", outsider))["paid"]!);

        // A salary on the first of each month, twice run and once recorded.
        object Recurring(decimal amount, int? at, int day = 1) => new { propertyId = at, category = "Staff salary", subject = "Cook", amount, method = "Bank transfer", paidTo = "Meena", dayOfMonth = day, startsOn = MonthStart.ToString("yyyy-MM-dd") };
        Assert.Equal(403, await Status("POST", "cashbook/recurring", accountant, Recurring(5000, property)));
        Assert.Equal(400, await Status("POST", "cashbook/recurring", owner, Recurring(5000, property, 31)));
        if (Day(0).Day <= 31) // The start may be up to a month ago, which the first of this month always is.
        {
            var recurring = (int)(await Ok("POST", "cashbook/recurring", owner, Recurring(5000, property)))["id"]!;
            async Task Run() { using var scope = api.Services.CreateScope(); await scope.ServiceProvider.GetRequiredService<NestStay.Api.Modules.Automation.AutomationService>().RunAlways(default); }
            await Task.WhenAll(Run(), Run(), Run());
            await Run();
            Assert.Equal((150m, 7900m, -7750m), await Totals());
            Assert.Equal(204, await Status("POST", $"cashbook/recurring/{recurring}/end", owner));
            Assert.Equal(409, await Status("POST", $"cashbook/recurring/{recurring}/end", owner));
        }

        // Rent, a deposit and an advance each appear once, and the opening balance carries everything before the range.
        var room = await NewRoom(owner, property, "101", 1, 3000);
        var resident = await NewResident(owner, room, 1, deposit: 2000);
        await Ok("POST", "receipts", owner, new { residentId = resident, amount = 3500, method = "Cash", receivedOn = today });
        Assert.Equal((5650m, 7900m, -2250m), await Totals());
        Assert.Equal(-2250m, (decimal)(await Book($"?from={On(1)}&to={On(2)}"))["opening"]!);
        Assert.Equal((0m, 0m, 0m), await Totals($"?propertyId={other}"));
        var csv = Encoding.UTF8.GetString(await Bytes("cashbook?format=csv", owner));
        Assert.Contains("Ravi Stores", csv);
        Assert.Contains("-2250.00", csv);

        // Collected, earned, owed, held and spent are five different figures.
        var overview = await Ok("GET", "finance/overview", owner);
        decimal F(string name) => (decimal)overview[name]!;
        Assert.Equal((3500m, 3150m, 7900m, -4750m, 0m, 2000m, 500m), (F("collected"), F("revenue"), F("expenses"), F("profit"), F("outstanding"), F("depositsHeld"), F("advances")));
        Assert.Equal(403, await Status("GET", "finance/overview", (await Staff(owner, "Warden", property)).Token));
    }

    [Fact]
    public async Task ABankStatementIsMatchedToWhatWasRecorded()
    {
        var owner = await OwnerToken();
        var property = await NewProperty(owner);
        int room = await NewRoom(owner, property, "101", 3, 1000);
        int asha = await NewResident(owner, room, 1, "Asha", "9000000001"), bina = await NewResident(owner, room, 2, "Bina", "9000000002");
        async Task<int> Pay(int who, decimal amount, string reference, string method = "UPI") => (int)(await Ok("POST", "receipts", owner, new { residentId = who, amount, method, receivedOn = today, reference }))["id"]!;
        int exact = await Pay(asha, 600, "433512345678"), vague = await Pay(bina, 250, ""), cash = await Pay(bina, 100, "", "Cash");
        // The same reference again is stopped, unless someone says it is right.
        Assert.Equal(409, await Status("POST", "receipts", owner, new { residentId = bina, amount = 600, method = "UPI", receivedOn = today, reference = "433512345678" }));

        var sheet = Sheet(["Txn Date", "Description", "Credit", "UTR"], [Day(0).ToDateTime(default), "UPI/433512345678/ASHA", 600, "433512345678"], [Day(0).ToDateTime(default), "NEFT BINA", 250, "N0001"], [Day(0).ToDateTime(default), "UNKNOWN SENDER", 75, "X9"], [Day(0).ToDateTime(default), "Interest", 3.5, "INT"], ["soon", "Broken", "abc", ""]);
        var preview = await Preview(owner, "statement", sheet);
        Assert.Equal((4, 1), ((int)preview["ready"]!, (int)preview["errors"]!));
        Assert.Equal(0, Database(db => db.StatementLines.IgnoreQueryFilters().Count()));
        var done = await Ok("POST", $"imports/{preview["id"]}/confirm", owner, new { skipErrors = true });
        Assert.Equal((4, 1), ((int)done["imported"]!, (int)done["matched"]!));
        // The next download overlaps the last one. Known lines are not added again.
        var later = await Preview(owner, "statement", Sheet(["Txn Date", "Description", "Credit", "UTR"], [Day(0).ToDateTime(default), "NEFT BINA", 250, "N0001"], [Day(0).ToDateTime(default), "New", 40, "N0002"]));
        Assert.Equal((1, 1), ((int)later["ready"]!, (int)later["duplicates"]!));

        var accountant = (await Staff(owner, "Accountant", property)).Token;
        Assert.Equal(403, (int)(await Import(accountant, "statement", sheet)).StatusCode);
        async Task<JsonNode> Line(string text) => (await Ok("GET", $"reconciliation/lines?page=1&search={text}", accountant))["items"]!.AsArray().Single()!;
        Assert.Equal(("Matched", exact), ((await Line("433512345678"))["status"]!.ToString(), (int)(await Line("433512345678"))["receiptId"]!));
        var neft = (int)(await Line("NEFT"))["id"]!;
        Assert.Equal([vague], (await Ok("GET", $"reconciliation/lines/{neft}/suggestions", accountant)).AsArray().Select(r => (int)r!["id"]!));
        Assert.Equal(400, await Status("POST", $"reconciliation/lines/{neft}/match", accountant, new { receiptId = cash }));
        await Once(3, 204, 409, () => Send("POST", $"reconciliation/lines/{neft}/match", accountant, new { receiptId = vague }));
        // Money that came in and was never recorded.
        var unknown = (int)(await Line("UNKNOWN"))["id"]!;
        await Once(3, 200, 409, () => Send("POST", $"reconciliation/lines/{unknown}/record", accountant, new { residentId = asha, method = "Bank transfer" }));
        Assert.Equal(325m, (await Owes(owner, asha)).Due);
        var interest = (int)(await Line("Interest"))["id"]!;
        await Ok("POST", $"reconciliation/lines/{interest}/ignore", accountant, new { reason = "Bank interest" });
        Assert.Equal(403, await Status("POST", $"reconciliation/lines/{interest}/reopen", accountant));
        await Ok("POST", $"reconciliation/lines/{interest}/reopen", owner);
        Assert.Equal("Unmatched", (await Line("Interest"))["status"]!.ToString());
        await Ok("POST", "reconciliation/receipts", accountant, new { receiptIds = new[] { cash } });
        Assert.Equal(409, await Status("POST", "reconciliation/receipts", accountant, new { receiptIds = new[] { cash } }));

        await Ok("POST", "receipts", owner, new { residentId = bina, amount = 250, method = "UPI", receivedOn = today });
        var overview = await Ok("GET", "reconciliation", accountant);
        Assert.Equal((1275m, 1025m, 1, 1), ((decimal)overview["received"]!, (decimal)overview["reconciled"]!, (int)overview["waiting"]!["count"]!, overview["duplicates"]!.AsArray().Count));
        // None of this is visible to, or usable by, anyone else.
        var stranger = await OwnerToken();
        Assert.Equal(0, (int)(await Ok("GET", "reconciliation/lines?page=1", stranger))["total"]!);
        Assert.Equal((404, 404), (await Status("GET", $"reconciliation/lines/{neft}/suggestions", stranger), await Status("POST", $"reconciliation/lines/{interest}/ignore", stranger, new { reason = "Mine" })));
        // Staff of another property do not see whose payment a line was.
        var outsider = (await Staff(owner, "Accountant", await NewProperty(owner))).Token;
        Assert.DoesNotContain("Asha", (await Ok("GET", "reconciliation/lines?page=1&pageSize=100", outsider)).ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(404, await Status("POST", $"reconciliation/lines/{interest}/record", outsider, new { residentId = asha, method = "UPI" }));
    }

    [Fact]
    public async Task ReportsAreAddedUpFromTheRecords()
    {
        var owner = await OwnerToken();
        int one = await NewProperty(owner, "Palm"), two = await NewProperty(owner, "Lake");
        int a = await NewResident(owner, await NewRoom(owner, one, "101", 2, 3000), 1, "Asha", "9000000001", 1000), b = await NewResident(owner, await NewRoom(owner, two, "201", 2, 2000), 1, "Bina", "9000000002", 500);
        await Ok("POST", "receipts", owner, new { residentId = a, amount = 2000, method = "UPI", receivedOn = today, reference = "REF-000001" });
        await Ok("POST", "receipts", owner, new { residentId = b, amount = 2000, method = "Cash", receivedOn = today });
        var invoice = (int)(await Ok("GET", $"invoices?residentId={a}", owner))[0]!["id"]!;
        await Ok("POST", $"billing/invoices/{invoice}/credit", owner, new { amount = 250, reason = "No water for a day" });
        await Ok("POST", "records/expenses", owner, new { propertyId = one, data = new { category = "Food", subject = "Rice", amount = "700", date = today } });
        var late = Day(-45);
        Database(db => db.Invoices.IgnoreQueryFilters().Where(i => i.Id == invoice).ExecuteUpdate(s => s.SetProperty(i => i.DueDate, late)));

        async Task<JsonNode> Report(string key, string query = "", string? token = null) => await Ok("GET", $"finance/reports/{key}{query}", token ?? owner);
        static string Cells(JsonNode? row) => string.Join("|", row!.AsArray().Select(v => v?.ToString() ?? ""));
        decimal Total(JsonNode report, string column) => (decimal)report["totals"]![report["columns"]!.AsArray().Select(c => c!["key"]!.ToString()).ToList().IndexOf(column)]!;
        Assert.Equal(13, (await Ok("GET", "finance/reports", owner)).AsArray().Count);

        foreach (var group in new[] { "day", "week", "month" }) Assert.Equal((1, 4000m, 2000m), ((int)(await Report("collections", "?group=" + group))["total"]!, Total(await Report("collections", "?group=" + group), "net"), Total(await Report("collections", "?group=" + group), "upi")));
        Assert.Equal(400, await Status("GET", "finance/reports/collections?group=year", owner));
        Assert.Equal(4000m, Total(await Report("methods"), "amount"));
        Assert.Equal((750m, 1), (Total(await Report("outstanding"), "balance"), (int)(await Report("outstanding"))["total"]!));
        Assert.Equal((750m, 750m), (Total(await Report("ageing"), "d60"), Total(await Report("ageing"), "total")));
        var revenue = await Report("property-revenue");
        Assert.Equal((5000m, -250m, 4750m, 4000m, 700m, 4050m), (Total(revenue, "rent"), Total(revenue, "reductions"), Total(revenue, "revenue"), Total(revenue, "collected"), Total(revenue, "expenses"), Total(revenue, "result")));
        Assert.Equal(4050m, Total(await Report("profit-loss"), "profit"));
        Assert.Equal(4050m, Total(await Report("income-expense"), "net"));
        Assert.Equal((1500m, 1000m), (Total(await Report("deposits"), "held"), Total(await Report("deposits", $"?propertyId={one}"), "held")));
        Assert.Equal(250m, Total(await Report("discounts"), "amount"));
        Assert.Equal((4750m, 4000m, 750m), (Total(await Report("efficiency"), "billed"), Total(await Report("efficiency"), "paid"), Total(await Report("efficiency"), "balance")));
        Assert.Equal("Overdue|750.00|0|750.00", Cells((await Report("expected"))["rows"]![0]));
        foreach (var key in new[] { "refunds", "electricity" }) Assert.Equal(0, (int)(await Report(key))["total"]!);
        // Searching narrows the rows and the totals together.
        Assert.Equal((1, 500m), ((int)(await Report("deposits", "?search=bina"))["total"]!, Total(await Report("deposits", "?search=bina"), "held")));
        Assert.Equal((1, 2), ((await Report("deposits", "?page=2&pageSize=1"))["rows"]!.AsArray().Count, (int)(await Report("deposits", "?page=2&pageSize=1"))["total"]!));

        foreach (var key in (await Ok("GET", "finance/reports", owner)).AsArray().Select(r => r!["key"]!.ToString()))
            foreach (var (format, start) in new[] { ("csv", ""), ("xlsx", "PK"), ("pdf", "%PDF-") })
                Assert.StartsWith(start, Encoding.Latin1.GetString(await Bytes($"finance/reports/{key}?format={format}", owner)));
        Assert.Equal((404, 400, 400), (await Status("GET", "finance/reports/secrets", owner), await Status("GET", "finance/reports/deposits?format=exe", owner), await Status("GET", $"finance/reports/collections?from={On(1)}&to={On(0)}", owner)));

        // Only the assigned property is in any total, and another workspace has nothing.
        var accountant = (await Staff(owner, "Accountant", two)).Token;
        foreach (var key in new[] { "collections", "methods", "outstanding", "ageing", "property-revenue", "income-expense", "profit-loss", "deposits", "efficiency", "discounts", "expected" }) Assert.DoesNotContain("Asha", (await Report(key, "", accountant)).ToJsonString());
        Assert.Equal((2000m, 500m), (Total(await Report("methods", "", accountant), "amount"), Total(await Report("deposits", "", accountant), "held")));
        Assert.Equal(404, await Status("GET", $"finance/reports/methods?propertyId={one}", accountant));
        Assert.Equal(0, (int)(await Report("outstanding", "", await OwnerToken()))["total"]!);
    }

    [Fact]
    public async Task MoneyPagesStayInsideOneWorkspaceAndProperty()
    {
        var owner = await OwnerToken();
        int property = await NewProperty(owner, "Zebra House"), mine = await NewProperty(owner, "Mine");
        var room = await NewRoom(owner, property, "101", 3, 1000);
        var resident = await NewResident(owner, room, 1, "Zebra Person", "9000000001", 800);
        var leaving = await NewResident(owner, room, 2, "Zebra Leaving", "9000000002");
        await Ok("POST", "receipts", owner, new { residentId = resident, amount = 1500, method = "Cash", receivedOn = today });
        var receipt = (int)(await Ok("GET", "receipts?page=1", owner))["items"]![0]!["id"]!;
        var invoice = (int)(await Ok("GET", $"invoices?residentId={resident}", owner))[0]!["id"]!;
        await Ok("POST", "refunds", owner, new { residentId = resident, source = "Advance", amount = 100, reason = "Extra" });
        var refund = (int)(await Ok("GET", "refunds?page=1", owner))["items"]![0]!["id"]!;
        var meter = (int)(await Ok("POST", "meters", owner, new { propertyId = property, scope = "Room", roomId = room, name = "Zebra meter", rate = 10, fixedCharge = 0, startReading = 1, startOn = today, sharing = "Days" }))["id"]!;
        await Ok("POST", "meters/readings", owner, new { readings = new[] { new { meterId = meter, readOn = today, current = 5 } } });
        var reading = (int)(await Ok("GET", "meters/readings?page=1", owner))["items"]![0]!["id"]!;
        var settlement = (int)(await Ok("POST", "settlements", owner, new { residentId = leaving, checkoutOn = today }))["id"]!;
        var recurring = (int)(await Ok("POST", "cashbook/recurring", owner, new { propertyId = property, category = "Zebra", subject = "Zebra", amount = 1, method = "Cash", dayOfMonth = 1, startsOn = today }))["id"]!;
        var deposit = (int)(await Ok("GET", $"deposits/{resident}", owner))["entries"]![0]!["id"]!;
        int Count() => Database(db => db.Receipts.IgnoreQueryFilters().Count() + db.InvoiceLines.IgnoreQueryFilters().Count() + db.Ledger.IgnoreQueryFilters().Count() + db.Refunds.IgnoreQueryFilters().Count() + db.MeterReadings.IgnoreQueryFilters().Count() + db.Settlements.IgnoreQueryFilters().Count());
        var before = Count();

        (string, string, object?)[] tries =
        [
            ("GET", $"accounts/{resident}", null), ("GET", $"accounts/{resident}/statement?format=pdf", null), ("GET", $"billing/invoices/{invoice}", null), ("GET", $"invoices/{invoice}/pdf", null), ("GET", $"receipts/{receipt}", null), ("GET", $"receipts/{receipt}/pdf", null), ("GET", $"deposits/{resident}", null), ("GET", $"settlements/{settlement}", null),
            ("GET", $"settlements/{settlement}/pdf", null), ("GET", $"meters/readings/{reading}/photos", null),
            ("POST", "receipts", new { residentId = resident, amount = 1, method = "Cash", receivedOn = today }), ("POST", $"receipts/{receipt}/reverse", new { reason = "Taken" }), ("POST", $"billing/invoices/{invoice}/credit", new { amount = 1, reason = "Taken" }), ("POST", $"billing/invoices/{invoice}/cancel", new { reason = "Taken" }),
            ("POST", "refunds", new { residentId = resident, source = "Deposit", amount = 1, reason = "Taken" }), ("POST", $"refunds/{refund}/approve", new { }), ("POST", $"refunds/{refund}/pay", new { method = "Cash", paidOn = today }), ("POST", $"payment-gateway/refunds/{refund}", new { }),
            ("POST", $"deposits/entries/{deposit}/reverse", new { reason = "Taken" }), ("POST", "settlements/preview", new { residentId = resident, checkoutOn = today }), ("POST", $"settlements/{settlement}/approve", new { payable = 0, refundable = 0 }), ("POST", $"settlements/{settlement}/complete", new { }),
            ("POST", "meters/readings", new { readings = new[] { new { meterId = meter, readOn = today, current = 9 } } }), ("POST", $"meters/readings/{reading}/cancel", new { reason = "Taken" }), ("POST", $"cashbook/recurring/{recurring}/end", new { })
        ];
        var strangers = new[] { await OwnerToken(), (await Staff(owner, "Accountant", mine)).Token, (await Staff(owner, "Manager", mine)).Token };
        foreach (var token in strangers)
        {
            foreach (var (method, path, body) in tries) Assert.True(await Status(method, path, token, body) is 400 or 403 or 404 or 503, $"{method} {path}");
            foreach (var list in new[] { "accounts", "receipts", "refunds", "deposits", "settlements", "meters", "meters/readings", "cashbook", "cashbook/recurring", "reconciliation", "online-payments", "finance/overview" })
            {
                var response = await Send("GET", list + "?page=1", token);
                Assert.DoesNotContain("zebra", await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
            }
        }
        Assert.Equal(before, Count());
    }

    [Fact]
    public async Task MoneyAutomationsWriteOnceAndEmailWhenAsked()
    {
        var mailbox = new TestMailbox();
        using var server = Host(mailbox);
        bare = server.CreateClient();
        var owner = await OwnerToken();
        var property = await NewProperty(owner);
        await Ok("PUT", $"billing/settings/{property}", owner, Billing(lateFee: "Fixed", fee: 50));
        int room = await NewRoom(owner, property, "101", 3, 1000), resident = await NewResident(owner, room, 1);
        await Ok("PATCH", $"admin/residents/{resident}", owner, new { name = "Asha", phone = "9123456780", email = "asha@example.test" });
        var invoice = (int)(await Ok("GET", $"invoices?residentId={resident}", owner))[0]!["id"]!;
        async Task<string> Run(string key)
        {
            Assert.Equal(204, await Status("PUT", $"automations/{key}", owner, new { enabled = true, runHour = 0, email = true }));
            await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Send("POST", $"automations/{key}/run", owner)));
            return (await Ok("GET", $"automations/runs?page=1&search={key}", owner))["items"]![0]!["summary"]!.ToString();
        }
        void Due(int days) { var day = Day(days); Database(db => db.Invoices.IgnoreQueryFilters().Where(i => i.Id == invoice).ExecuteUpdate(s => s.SetProperty(i => i.DueDate, day))); }
        Due(2);
        Assert.Equal("1 invoice(s) due in 3 days, 1 email(s) queued", await Run("payment-due-soon"));
        await Ok("POST", "receipts", owner, new { residentId = resident, amount = 400, method = "Cash", receivedOn = On(-1) });
        Assert.Equal("1 receipt email(s) queued", await Run("payment-receipts"));
        Assert.Equal($"INR 400.00 on {On(-1)}", await Run("collection-summary"));
        Due(-3);
        // The fee applies from the day it was switched on, so an older date has to be allowed by the owner's own setting.
        var longAgo = Day(-30);
        Database(db => db.Properties.IgnoreQueryFilters().Where(p => p.Id == property).ExecuteUpdate(s => s.SetProperty(p => p.LateFeeFrom, longAgo)));
        Assert.Equal("1 late fee(s) added", await Run("late-fees"));
        Assert.Equal(650m, (await Owes(owner, resident)).Due);
        var emails = Database(db => db.NotificationDeliveries.IgnoreQueryFilters().Where(d => d.Recipient == "asha@example.test").Select(d => d.Subject).ToList());
        Assert.Equal(2, emails.Count);
    }
}
