using System.IO.Compression;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NestStay.Api.Common;
using NestStay.Api.Modules.Saas;
using NestStay.Domain;

// Plans, limits and payments for NestStay itself, and the people who run it. Every payment provider here is a double.
public partial class Workflows
{
    static readonly string[] EveryModule = [.. PlanCatalog.Modules.Select(m => m.Key)];
    static object Terms(decimal? monthly = null, decimal? annual = null, int? properties = null, int? beds = null, int? staff = null, int? storageMb = null, int? notifications = null, int? automations = null, string[]? modules = null, string[]? features = null) =>
        new { plan = "", monthlyPrice = monthly, annualPrice = annual, properties, beds, staff, storageMb, notifications, automations, modules = modules ?? EveryModule, features = features ?? [], support = "Standard" };
    static object PlanBody(string key, string name, object terms, int? version = null, int? forTenantId = null, bool published = true) => new { key, name, tagline = "For tests", terms, published, version, forTenantId };
    async Task<int> NewPlan(string platform, string key, object terms) => (int)(await Ok("POST", "super-admin/plans", platform, PlanBody(key, "Plan " + key, terms)))["id"]!;

    static object Profile(string name) => new { name, phone = "9123456780" };
    int TenantOf(string token) => Database(db => db.Users.Single(u => u.Id == (int)Ok("GET", "auth/me", token).Result["id"]!).TenantId);
    Subscription PlanOf(int tenant) => Database(db => db.Subscriptions.IgnoreQueryFilters().AsNoTracking().Single(s => s.TenantId == tenant));

    WebApplicationFactory<Program> Selling(TestBank bank, params (string Key, string Value)[] settings)
    {
        var server = api.WithWebHostBuilder(b =>
        {
            b.UseSetting("Platform:Payments:KeyId", TestBank.KeyId).UseSetting("Platform:Payments:Secret", TestBank.Secret).UseSetting("Platform:Payments:WebhookSecret", TestBank.MessageSecret);
            foreach (var (key, value) in settings) b.UseSetting(key, value);
            b.ConfigureServices(s => s.AddHttpClient("payments").ConfigurePrimaryHttpMessageHandler(() => bank));
        });
        bare = server.CreateClient();
        return server;
    }

    // As the scheduler does it, on a day that the test chooses.
    static async Task OnDay(WebApplicationFactory<Program> server, DateOnly day)
    {
        using var scope = server.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<PlatformPass>().Plans(day, default);
    }
    static async Task Pass(WebApplicationFactory<Program> server)
    {
        using var scope = server.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<PlatformPass>().RunAll(default, everything: true);
    }

    // Chooses a plan and pays for it the way the owner's browser does.
    async Task<JsonNode> Buy(TestBank bank, string owner, int plan, string cycle = "Monthly", string? promoCode = null)
    {
        var invoice = await Ok("POST", "subscription/order", owner, new { planId = plan, cycle, promoCode });
        if ((decimal)invoice["total"]! > 0) await PayInvoice(bank, owner, (int)invoice["id"]!);
        return invoice;
    }
    async Task<(int Payment, string Provider)> PayInvoice(TestBank bank, string owner, int invoice)
    {
        var order = await Ok("POST", $"subscription/invoices/{invoice}/pay", owner);
        var (id, provider) = (order["providerOrderId"]!.ToString(), bank.PayFor(order["providerOrderId"]!.ToString()));
        Assert.Equal("Paid", (await Ok("POST", $"subscription/payments/{order["id"]}/verify", owner, Proof(id, provider)))["status"]!.ToString());
        return ((int)order["id"]!, provider);
    }

    // ---- Who may do what ----

    [Fact]
    public async Task PlatformAccountsNeedTwoStepVerificationAndReachOnlyWhatTheyWereGiven()
    {
        var platform = await PlatformToken();
        var support = await PlatformStaff(platform, "support");
        Assert.Equal(200, await Status("GET", "super-admin/tickets", support));
        foreach (var path in new[] { "super-admin/dashboard", "super-admin/businesses", "super-admin/invoices", "super-admin/plans", "super-admin/health", "super-admin/audit", "super-admin/team", "super-admin/settings", "super-admin/leads" }) Assert.Equal(403, await Status("GET", path, support));
        // Nobody gives themselves more, and the protection cannot be taken off again.
        Assert.Equal(403, await Status("POST", "super-admin/team", support, new { name = "Friend", email = "f@example.test", temporaryPassword = "NestStay@123", permissions = new[] { "billing" } }));
        Assert.Equal(409, await Status("POST", "auth/mfa/disable", support, new { password = "Changed@12345" }));
        // No hostel's pages for anyone on the platform, and no platform pages for a hostel's owner.
        foreach (var token in new[] { platform, support }) foreach (var path in new[] { "residents", "invoices", "dashboard", "properties", "subscription", "account", "records/complaints", "analytics" }) Assert.Equal(403, await Status("GET", path, token));
        var owner = await OwnerToken();
        foreach (var path in new[] { "super-admin/overview", "super-admin/businesses", "super-admin/plans", "super-admin/health" }) Assert.Equal(403, await Status("GET", path, owner));
        // What they may do is shown to the page that draws the menu.
        Assert.Equal(["support"], (await Ok("GET", "auth/me", support))["permissions"]!.AsArray().Select(p => p!.ToString()));
        // Taken away: it works at once, and the session ends.
        var id = (int)(await Ok("GET", "auth/me", support))["id"]!;
        Assert.Equal(204, await Status("PUT", $"super-admin/team/{id}", platform, new { permissions = new[] { "audit" }, enabled = false }));
        Assert.Equal(401, await Status("GET", "super-admin/tickets", support));
        Assert.Contains("Disabled", (await Ok("GET", "super-admin/audit", platform)).ToJsonString());
    }

    // ---- Registration ----

    [Fact]
    public async Task ANewBusinessStartsItsTrialAtOnceAndFinishesSetupInItsOwnTime()
    {
        var email = $"new-{Guid.NewGuid():N}@example.test";
        Assert.Equal(204, await Status("POST", "auth/signup", null, new { name = "Meera", workspace = "Meera Stays", email, password = "NestStay@123", phone = "9876501234", plan = "trial" }));
        var owner = await TokenFor(email);
        var tenant = TenantOf(owner);
        var view = await Ok("GET", "subscription", owner);
        Assert.Equal(("Trialing", "Free trial", 14), (view["status"]!.ToString(), view["plan"]!.ToString(), (int)view["daysLeft"]!));
        var profile = Database(db => db.TenantProfiles.IgnoreQueryFilters().AsNoTracking().Single(p => p.TenantId == tenant));
        Assert.Equal(("Active", "trial", "9876501234"), (profile.Status, profile.PlanKey, profile.Phone));
        Assert.StartsWith("NS-", profile.PublicId);

        async Task<(string? Next, bool Completed)> Where() { var g = await Ok("GET", "setup", owner); return (g["next"]?.ToString(), (bool)g["completed"]!); }
        Assert.Equal(("business", false), await Where());
        await Refused(409, "Finish these steps first", "POST", "setup/finish", owner);
        Assert.Equal(204, await Status("PUT", "account", owner, new { name = "Meera Stays", ownerName = "Meera", email, phone = "9876501234", city = "Pune", address = "1 Hill Road", state = "Maharashtra", pincode = "411001" }));
        // No email provider here. Text messages are in development mode, where the answer carries the code.
        Assert.Equal(503, await Status("POST", "setup/contact/code", owner, new { channel = "Email" }));
        Assert.Equal(("contact", false), await Where());
        var code = (await Ok("POST", "setup/contact/code", owner, new { channel = "Phone" }))["developmentCode"]!.ToString();
        Assert.Equal(400, await Status("POST", "setup/contact/confirm", owner, new { channel = "Phone", code = code == "111111" ? "222222" : "111111" }));
        Assert.Equal(204, await Status("POST", "setup/contact/confirm", owner, new { channel = "Phone", code }));
        Assert.Equal(("plan", false), await Where());
        Assert.Equal(204, await Status("POST", "setup/steps", owner, new { step = "plan" }));
        Assert.Equal(400, await Status("POST", "setup/steps", owner, new { step = "property" }));
        Assert.Equal(("property", false), await Where());
        await Tenancy(owner);
        // Work done on the ordinary pages counts.
        Assert.Equal(("billing", false), await Where());
        Assert.Equal(204, await Status("POST", "setup/steps", owner, new { step = "billing" }));
        Assert.Equal(204, await Status("POST", "setup/finish", owner));
        Assert.Equal((null, true), await Where());
        // One trial for each business.
        Assert.Equal(1, Database(db => db.Subscriptions.IgnoreQueryFilters().Count(s => s.TenantId == tenant)));
    }

    [Fact]
    public async Task ApprovalIsAskedForOnlyWhenThePlatformWantsIt()
    {
        var platform = await PlatformToken();
        var rules = (await Ok("GET", "super-admin/settings", platform)).AsObject();
        rules["approvalRequired"] = true;
        Assert.Equal(204, await Status("PUT", "super-admin/settings", platform, rules));
        var owner = await OwnerToken();
        var tenant = TenantOf(owner);
        Assert.Equal("Closed", (await Ok("GET", "account-state", owner))["mode"]!.ToString());
        await Refused(403, "waiting for approval", "GET", "properties", owner);
        await Refused(403, "waiting for approval", "POST", "properties", owner, new { name = "P", location = "City", gender = "Men" });
        // They can still see their account and ask for help.
        Assert.Equal(200, await Status("GET", "account", owner));
        Assert.Equal(201, await Status("POST", "support", owner, new { subject = "When?", category = "Getting started", priority = "Normal", message = "Please approve us." }));
        // Time spent waiting is not taken from the trial.
        Database(db => db.Subscriptions.IgnoreQueryFilters().Where(s => s.TenantId == tenant).ExecuteUpdate(u => u.SetProperty(s => s.StartsOn, Clock.Today.AddDays(-5)).SetProperty(s => s.EndsOn, Clock.Today.AddDays(9))));
        Assert.Equal(204, await Status("POST", $"super-admin/businesses/{tenant}/approve", platform));
        Assert.Equal(Clock.Today.AddDays(14), PlanOf(tenant).EndsOn);
        Assert.Equal(200, await Status("GET", "properties", owner));
        Assert.Equal(409, await Status("POST", $"super-admin/businesses/{tenant}/approve", platform));
        Assert.Contains(Database(db => db.Notifications.IgnoreQueryFilters().Where(n => n.TenantId == tenant).Select(n => n.Title).ToList()), t => t.Contains("approved"));
        // The owner's own log says who did it, without naming the person.
        Assert.Contains("Approve business by NestStay", (await Ok("GET", "admin/audit", owner)).ToJsonString());
    }

    [Fact]
    public async Task ReferralsAreCountedOnceAndNotForOneself()
    {
        var first = $"ref-{Guid.NewGuid():N}@example.test";
        Assert.Equal(204, await Status("POST", "auth/signup", null, new { name = "A", workspace = "First", email = first, password = "NestStay@123", phone = "9811111111" }));
        var owner = await TokenFor(first);
        var (tenant, code) = (TenantOf(owner), (await Ok("GET", "account", owner))["referralCode"]!.ToString());
        async Task Join(string email, string phone, string with) => Assert.Equal(204, await Status("POST", "auth/signup", null, new { name = "B", workspace = "Second", email, password = "NestStay@123", phone, referral = with }));
        await Join("friend@example.test", "9822222222", code.ToLowerInvariant());
        await Join(first.Replace("@", "+again@"), "9833333333", code);
        await Join("samephone@example.test", "9811111111", code);
        await Join("unknown@example.test", "9844444444", "NOSUCHCD");
        var rows = Database(db => db.Referrals.IgnoreQueryFilters().AsNoTracking().Where(r => r.ReferrerTenantId == tenant).OrderBy(r => r.Id).Select(r => r.Status).ToList());
        Assert.Equal(["Registered", "Refused", "Refused"], rows);
        Assert.Single((await Ok("GET", "account", owner))["referrals"]!.AsArray());
        // Nothing is paid or credited for a referral: that needs rules the business has not set.
        Assert.Empty(Database(db => db.SubscriptionCredits.IgnoreQueryFilters().ToList()));
    }

    // ---- The life of a subscription ----

    [Fact]
    public async Task AnEndedTrialKeepsEveryRecordAndAPaymentOpensTheWorkspaceAgain()
    {
        var bank = new TestBank();
        using var server = Selling(bank);
        var platform = await PlatformToken();
        var plan = await NewPlan(platform, "grow", Terms(monthly: 999, annual: 9990));
        var owner = await OwnerToken();
        var (tenant, home) = (TenantOf(owner), await Tenancy(owner));
        var end = PlanOf(tenant).EndsOn!.Value;
        await OnDay(server, end);
        Assert.Equal("Trialing", PlanOf(tenant).Status);
        await OnDay(server, end.AddDays(1));
        await OnDay(server, end.AddDays(1));
        Assert.Equal("Expired", PlanOf(tenant).Status);
        Assert.Single(Database(db => db.SubscriptionEvents.IgnoreQueryFilters().Where(e => e.TenantId == tenant && e.Kind == "Trial ended").ToList()));

        // Seen and taken away, but not changed.
        Assert.Equal("ReadOnly", (await Ok("GET", "account-state", owner))["mode"]!.ToString());
        Assert.Single((await Ok("GET", "residents", owner)).AsArray());
        Assert.Equal(200, await Status("GET", "finance/reports/collections?format=csv", owner));
        await Refused(402, "records are safe", "POST", "properties", owner, new { name = "P", location = "City", gender = "Men" });
        await Refused(402, "records are safe", "PATCH", $"admin/residents/{home.Resident}", owner, Profile("Other"));
        var export = await Send("GET", "account/export", owner);
        using (var zip = new ZipArchive(await export.Content.ReadAsStreamAsync())) Assert.Contains("Asha", string.Concat(zip.Entries.Select(e => { using var r = new StreamReader(e.Open()); return r.ReadToEnd(); })));

        await Buy(bank, owner, plan);
        var s = PlanOf(tenant);
        Assert.Equal(("Active", 999m, "Monthly", Clock.Today), (s.Status, s.Price, s.Cycle, s.StartsOn));
        Assert.Equal(200, await Status("PATCH", $"admin/residents/{home.Resident}", owner, Profile("Asha Rao")));
        Assert.Equal(1, Database(db => db.Residents.IgnoreQueryFilters().Count(r => r.TenantId == tenant)));
    }

    [Fact]
    public async Task ASubscriptionPaymentIsRecordedOnceAndNeverTouchesRent()
    {
        var bank = new TestBank();
        using var server = Selling(bank);
        var platform = await PlatformToken();
        var plan = await NewPlan(platform, "grow", Terms(monthly: 999));
        var owner = await OwnerToken();
        var (tenant, home) = (TenantOf(owner), await Tenancy(owner));
        var before = await Owes(owner, home.Resident);

        var ordered = await Ok("POST", "subscription/order", owner, new { planId = plan, cycle = "Monthly", expectedTotal = 999 });
        var invoice = (int)ordered["id"]!;
        await Refused(409, "total changed", "POST", "subscription/order", owner, new { planId = plan, cycle = "Monthly", expectedTotal = 1 });
        // That refusal took nothing: the order is still open.
        Assert.Equal("Open", Database(db => db.SubscriptionInvoices.IgnoreQueryFilters().Single(i => i.Id == invoice).Status));
        var order = await Ok("POST", $"subscription/invoices/{invoice}/pay", owner);
        var (orderId, payment) = (order["providerOrderId"]!.ToString(), (int)order["id"]!);
        var paid = bank.PayFor(orderId);
        // A made-up proof is refused, and a message with the wrong signature is not even acknowledged.
        Assert.Equal(400, await Status("POST", $"subscription/payments/{payment}/verify", owner, Proof(orderId, paid, "wrong")));
        var message = bank.Message("payment.captured", paid);
        Assert.Equal(404, (int)(await Hook("public/platform-gateway", message, "00", "evt_bad")).StatusCode);
        Assert.Equal("Trialing", PlanOf(tenant).Status);

        // The browser and the provider report the same payment at the same moment, several times.
        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => i % 2 == 0 ? Hook("public/platform-gateway", message, eventId: "evt_" + i / 4) : Send("POST", $"subscription/payments/{payment}/verify", owner, Proof(orderId, paid))));
        Assert.All(answers, a => Assert.Equal(200, (int)a.StatusCode));
        Assert.Equal(1, Database(db => db.SubscriptionPayments.IgnoreQueryFilters().Count(p => p.TenantId == tenant && p.Status == "Paid")));
        Assert.Equal(1, Database(db => db.SubscriptionEvents.IgnoreQueryFilters().Count(e => e.TenantId == tenant && e.Kind == "Started")));
        Assert.Empty(Database(db => db.SubscriptionCredits.IgnoreQueryFilters().ToList()));
        // A customer who pays during the trial keeps the days that are left.
        Assert.Equal((Clock.Today.AddDays(14), "Active"), (PlanOf(tenant).StartsOn, PlanOf(tenant).Status));

        // Not one thing about the resident's account or the property's books changed.
        Assert.Equal(before, await Owes(owner, home.Resident));
        Assert.Equal((0, 0, 0), Database(db => (db.Receipts.IgnoreQueryFilters().Count(r => r.TenantId == tenant), db.Payments.IgnoreQueryFilters().Count(r => r.TenantId == tenant), db.Set<BookEntry>().IgnoreQueryFilters().Count(r => r.TenantId == tenant))));
        foreach (var path in new[] { $"subscription/invoices/{invoice}/pdf", $"subscription/payments/{payment}/receipt" }) Assert.StartsWith("%PDF", await (await Send("GET", path, owner)).Content.ReadAsStringAsync());
        // Another business finds none of it.
        var stranger = await OwnerToken();
        foreach (var path in new[] { $"subscription/invoices/{invoice}/pdf", $"subscription/payments/{payment}/receipt" }) Assert.Equal(404, await Status("GET", path, stranger));
        Assert.Equal(404, await Status("POST", $"subscription/invoices/{invoice}/pay", stranger));
    }

    [Fact]
    public async Task UpgradesCreditTheUnusedPartAndSmallerPlansWaitForTheNextPeriod()
    {
        var bank = new TestBank();
        using var server = Selling(bank);
        var platform = await PlatformToken();
        int small = await NewPlan(platform, "small", Terms(monthly: 600, beds: 5)), large = await NewPlan(platform, "large", Terms(monthly: 1500, annual: 15000, beds: 50));
        var owner = await OwnerToken();
        var tenant = TenantOf(owner);
        await Tenancy(owner, capacity: 4);
        await Buy(bank, owner, small);
        // Half way through the month.
        var (start, end) = (Clock.Today.AddDays(-15), Clock.Today.AddDays(14));
        Database(db => db.Subscriptions.IgnoreQueryFilters().Where(s => s.TenantId == tenant).ExecuteUpdate(u => u.SetProperty(s => s.StartsOn, start).SetProperty(s => s.EndsOn, end)));
        Database(db => db.SubscriptionInvoices.IgnoreQueryFilters().Where(i => i.TenantId == tenant).ExecuteUpdate(u => u.SetProperty(i => i.PeriodStart, start).SetProperty(i => i.PeriodEnd, end)));
        // 14 of 30 days are left after today.
        var quote = await Ok("GET", $"subscription/quote?planId={large}&cycle=Monthly", owner);
        Assert.Equal(("Now", "Upgrade", 280m, 1220m), (quote["timing"]!.ToString(), quote["purpose"]!.ToString(), (decimal)quote["unused"]!, (decimal)quote["total"]!));
        await Buy(bank, owner, large);
        Assert.Equal((1500m, Clock.Today), (PlanOf(tenant).Price, PlanOf(tenant).StartsOn));

        // Down again: refused while more is used than it allows, and then only from the next period.
        await Ok("POST", "rooms", owner, new { propertyId = Database(db => db.Properties.IgnoreQueryFilters().Single(p => p.TenantId == tenant).Id), number = "2", floor = 1, capacity = 4, rent = 1, isAc = false });
        await Refused(409, "too small", "POST", "subscription/next", owner, new { planId = small, cycle = "Monthly" });
        var spare = Database(db => db.Rooms.IgnoreQueryFilters().Single(r => r.TenantId == tenant && r.Number == "2").Id);
        Assert.Equal(204, await Status("DELETE", $"admin/rooms/{spare}", owner));
        Assert.Equal(409, await Status("POST", "subscription/order", owner, new { planId = small, cycle = "Monthly" }));
        Assert.Equal(204, await Status("POST", "subscription/next", owner, new { planId = small, cycle = "Monthly" }));
        Assert.Equal(1500m, PlanOf(tenant).Price);
        var until = PlanOf(tenant).EndsOn!.Value;
        await OnDay(server, until.AddDays(-2));
        var renewal = Database(db => db.SubscriptionInvoices.IgnoreQueryFilters().AsNoTracking().Single(i => i.TenantId == tenant && i.Status == "Open"));
        Assert.Equal((600m, "Renewal", until.AddDays(1)), (renewal.Total, renewal.Purpose, renewal.PeriodStart));
        await PayInvoice(bank, owner, renewal.Id);
        // Paid early, and the larger plan still runs to its last day.
        Assert.Equal(1500m, PlanOf(tenant).Price);
        await OnDay(server, until.AddDays(1));
        Assert.Equal((600m, "Active", until.AddDays(1)), (PlanOf(tenant).Price, PlanOf(tenant).Status, PlanOf(tenant).StartsOn));
    }

    [Fact]
    public async Task APlanThatIsNotRenewedGetsDaysOfGraceAndThenOnlyCloses()
    {
        var bank = new TestBank();
        using var server = Selling(bank);
        var platform = await PlatformToken();
        var plan = await NewPlan(platform, "grow", Terms(monthly: 999));
        var owner = await OwnerToken();
        var (tenant, home) = (TenantOf(owner), await Tenancy(owner));
        await Buy(bank, owner, plan);
        var end = PlanOf(tenant).EndsOn!.Value;
        foreach (var day in new[] { -10, -7, -7, -3, -1, 0 }) await OnDay(server, end.AddDays(day));
        List<string> Titles() => Database(db => db.Notifications.IgnoreQueryFilters().Where(n => n.TenantId == tenant).OrderBy(n => n.Id).Select(n => n.Title).ToList());
        Assert.Equal(3, Titles().Count(t => t.StartsWith("Your plan renews")));
        Assert.Single(Database(db => db.SubscriptionInvoices.IgnoreQueryFilters().Where(i => i.TenantId == tenant && i.Status == "Open").ToList()));

        // A card that fails is reported, and can be tried again.
        var open = Database(db => db.SubscriptionInvoices.IgnoreQueryFilters().Single(i => i.TenantId == tenant && i.Status == "Open").Id);
        var order = await Ok("POST", $"subscription/invoices/{open}/pay", owner);
        await Hook("public/platform-gateway", bank.Message("payment.failed", bank.PayFor(order["providerOrderId"]!.ToString(), "failed")), eventId: "evt_failed");
        Assert.Contains("A subscription payment failed", Titles());

        await OnDay(server, end.AddDays(1));
        Assert.Equal(("PastDue", end.AddDays(7)), (PlanOf(tenant).Status, PlanOf(tenant).GraceUntil!.Value));
        Assert.Equal(200, await Status("PATCH", $"admin/residents/{home.Resident}", owner, Profile("Still works")));
        await OnDay(server, end.AddDays(7));
        Assert.Equal("PastDue", PlanOf(tenant).Status);
        await OnDay(server, end.AddDays(8));
        Assert.Equal("Expired", PlanOf(tenant).Status);
        Assert.Equal(402, await Status("PATCH", $"admin/residents/{home.Resident}", owner, Profile("No")));
        Assert.Equal(("Still works", 1), Database(db => (db.Residents.IgnoreQueryFilters().Single(r => r.Id == home.Resident).Name, db.Invoices.IgnoreQueryFilters().Count(i => i.TenantId == tenant))));
    }

    [Fact]
    public async Task ACancelledPlanRunsToItsEndAndCanBeTakenBack()
    {
        var bank = new TestBank();
        using var server = Selling(bank);
        var plan = await NewPlan(await PlatformToken(), "grow", Terms(monthly: 999));
        var owner = await OwnerToken();
        var tenant = TenantOf(owner);
        await Buy(bank, owner, plan);
        Assert.Equal(204, await Status("POST", "subscription/cancel", owner, new { reason = "Closing" }));
        Assert.Equal(409, await Status("POST", "subscription/cancel", owner, new { reason = "Again" }));
        Assert.Equal(204, await Status("POST", "subscription/resume", owner));
        Assert.Equal(204, await Status("POST", "subscription/cancel", owner, new { reason = "Closing" }));
        var end = PlanOf(tenant).EndsOn!.Value;
        await OnDay(server, end);
        Assert.Equal("Active", PlanOf(tenant).Status);
        Assert.Empty(Database(db => db.SubscriptionInvoices.IgnoreQueryFilters().Where(i => i.TenantId == tenant && i.Status == "Open").ToList()));
        await OnDay(server, end.AddDays(1));
        Assert.Equal("Cancelled", PlanOf(tenant).Status);
    }

    [Fact]
    public async Task AChangedPlanAppliesToACustomerOnlyAfterTheyAcceptIt()
    {
        var bank = new TestBank();
        using var server = Selling(bank);
        var platform = await PlatformToken();
        var plan = await NewPlan(platform, "grow", Terms(monthly: 999, beds: 50));
        var owner = await OwnerToken();
        var tenant = TenantOf(owner);
        await Buy(bank, owner, plan);
        await Ok("PUT", $"super-admin/plans/{plan}", platform, PlanBody("grow", "Plan grow", Terms(monthly: 1999, beds: 20), version: 1));
        Assert.Equal(409, await Status("PUT", $"super-admin/plans/{plan}", platform, PlanBody("grow", "Plan grow", Terms(monthly: 5, beds: 20), version: 1)));
        var view = await Ok("GET", "subscription", owner);
        Assert.Equal((999m, 50, 20), ((decimal)view["price"]!, (int)view["terms"]!["beds"]!, (int)view["newTerms"]!["beds"]!));
        // Renewed without accepting: the old price and the old limits.
        var end = PlanOf(tenant).EndsOn!.Value;
        await OnDay(server, end.AddDays(-1));
        var renewal = Database(db => db.SubscriptionInvoices.IgnoreQueryFilters().AsNoTracking().Single(i => i.TenantId == tenant && i.Status == "Open"));
        Assert.Equal(999m, renewal.Total);
        Assert.Equal(50, PlanCatalog.Read(renewal.TermsJson).Beds);
        Assert.Equal(204, await Status("POST", "subscription/next", owner, new { planId = plan, cycle = "Monthly" }));
        await OnDay(server, end);
        Assert.Equal(1999m, Database(db => db.SubscriptionInvoices.IgnoreQueryFilters().Single(i => i.TenantId == tenant && i.Status == "Open").Total));
    }

    [Fact]
    public async Task CodesCreditsAndRefundsAddUp()
    {
        var bank = new TestBank();
        using var server = Selling(bank);
        var platform = await PlatformToken();
        var plan = await NewPlan(platform, "grow", Terms(monthly: 1000));
        await Ok("POST", "super-admin/promos", platform, new { code = "WELCOME", kind = "Percent", value = 20, maxRedemptions = 1 });
        var owners = await Task.WhenAll(OwnerToken(), OwnerToken(), OwnerToken());
        // One use is left and three businesses ask for it together.
        var orders = await Task.WhenAll(owners.Select(o => Send("POST", "subscription/order", o, new { planId = plan, cycle = "Monthly", promoCode = "welcome" })));
        var won = orders.ToList().FindIndex(o => o.IsSuccessStatusCode);
        Assert.Equal(1, orders.Count(o => o.IsSuccessStatusCode));
        var (owner, tenant) = (owners[won], TenantOf(owners[won]));
        var invoice = await Body(orders[won]);
        Assert.Equal((200m, 800m), ((decimal)invoice["discount"]!, (decimal)invoice["total"]!));
        // An order that is given up gives the code back.
        Assert.Equal(204, await Status("POST", $"super-admin/businesses/{tenant}/invoices/{invoice["id"]}/void", platform));
        Assert.Equal(0, Database(db => db.PromoCodes.Single().Redeemed));

        Assert.Equal(204, await Status("POST", $"super-admin/businesses/{tenant}/credit", platform, new { amount = 300, reason = "Goodwill" }));
        Assert.Equal(409, await Status("POST", $"super-admin/businesses/{tenant}/credit", platform, new { amount = -301, reason = "Too much" }));
        invoice = await Ok("POST", "subscription/order", owner, new { planId = plan, cycle = "Monthly" });
        Assert.Equal((300m, 700m), ((decimal)invoice["credit"]!, (decimal)invoice["total"]!));
        var (payment, _) = await PayInvoice(bank, owner, (int)invoice["id"]!);

        // Two people click refund at once, and one of them clicks twice.
        var path = $"super-admin/businesses/{tenant}/payments/{payment}/refund";
        Assert.Equal(400, await Status("POST", path, platform, new { amount = 701, reason = "More than was paid" }));
        var refunds = await Task.WhenAll(Send("POST", path, platform, new { amount = 500, reason = "Agreed" }, "key-1"), Send("POST", path, platform, new { amount = 500, reason = "Agreed" }, "key-1"), Send("POST", path, platform, new { amount = 500, reason = "Agreed" }, "key-2"));
        // Whoever is first is paid. The repeated click then gets the same answer, or is refused like the other.
        Assert.Equal(Database(db => db.SubscriptionRefunds.IgnoreQueryFilters().Single().IdempotencyKey) == "key-1" ? [200, 200, 400] : [200, 400, 400], Codes(refunds));
        Assert.Single(bank.Refunds);
        Assert.Equal("Paid", Database(db => db.SubscriptionRefunds.IgnoreQueryFilters().Single().Status));
        // The right to give money back is its own permission.
        Assert.Equal(403, await Status("POST", path, await PlatformStaff(platform, "businesses", "support"), new { amount = 1, reason = "No" }));
    }

    [Fact]
    public async Task ABankTransferIsRecordedByHandAndOnlyOnce()
    {
        var platform = await PlatformToken();
        var plan = await NewPlan(platform, "grow", Terms(annual: 12000));
        var owner = await OwnerToken();
        var tenant = TenantOf(owner);
        var invoice = (int)(await Ok("POST", "subscription/order", owner, new { planId = plan, cycle = "Annual" }))["id"]!;
        // No provider is connected, and the app says so instead of pretending.
        Assert.Equal(503, await Status("POST", $"subscription/invoices/{invoice}/pay", owner));
        var path = $"super-admin/businesses/{tenant}/invoices/{invoice}/payment";
        await Once(3, 204, 409, () => Send("POST", path, platform, new { method = "Bank transfer", reference = "UTR12345" }));
        Assert.Equal(("Active", 12000m), (PlanOf(tenant).Status, PlanOf(tenant).Price));
        // 12,000 a year is 1,000 a month.
        Assert.Equal(1000m, (decimal)(await Ok("GET", "super-admin/dashboard", platform))["mrr"]!);
    }

    // ---- Limits ----

    [Fact]
    public async Task RequestsSentTogetherCannotPassAPlansLimits()
    {
        var platform = await PlatformToken();
        var owner = await OwnerToken();
        var tenant = TenantOf(owner);
        var plan = await NewPlan(platform, "tiny", Terms(monthly: 100, properties: 2, beds: 10, staff: 2));
        Assert.Equal(204, await Status("POST", $"super-admin/businesses/{tenant}/give-plan", platform, new { planId = plan, reason = "For a test" }));
        var added = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Send("POST", "properties", owner, new { name = "P" + i, location = "City", gender = "Men" })));
        Assert.Equal((2, 6), (added.Count(a => (int)a.StatusCode == 201), added.Count(a => (int)a.StatusCode == 402)));
        var property = Database(db => db.Properties.IgnoreQueryFilters().First(p => p.TenantId == tenant).Id);
        var rooms = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Send("POST", "rooms", owner, new { propertyId = property, number = "R" + i, floor = 1, capacity = 3, rent = 1, isAc = false })));
        Assert.Equal((3, 5), (rooms.Count(a => (int)a.StatusCode == 201), rooms.Count(a => (int)a.StatusCode == 402)));
        Assert.Equal(9, Database(db => db.Rooms.IgnoreQueryFilters().Where(r => r.TenantId == tenant).Sum(r => r.Capacity)));
        var people = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => Send("POST", "staff-access", owner, new { name = "S", email = $"s{i}-{tenant}@example.test", temporaryPassword = "NestStay@123", role = "Manager" })));
        Assert.Equal((2, 4), (people.Count(a => (int)a.StatusCode == 201), people.Count(a => (int)a.StatusCode == 402)));
        // The answer says what the plan includes and where to go.
        await Refused(402, "includes 2 properties", "POST", "properties", owner, new { name = "P9", location = "City", gender = "Men" });
        // Room for more after something is put away.
        Assert.Equal(204, await Status("DELETE", $"admin/properties/{Database(db => db.Properties.IgnoreQueryFilters().Where(p => p.TenantId == tenant && p.Id != property).Single().Id)}", owner));
        Assert.Equal(201, await Status("POST", "properties", owner, new { name = "P10", location = "City", gender = "Men" }));
        var usage = (await Ok("GET", "usage", owner))["limits"]!.AsArray().ToDictionary(l => l!["key"]!.ToString(), l => ((int)l!["used"]!, (int?)l["limit"]));
        Assert.Equal(((2, 2), (9, 10), (2, 2)), (usage["Properties"], usage["Beds"], usage["Staff"]));
    }

    [Fact]
    public async Task AModuleOutsideThePlanCanBeReadButNotUsed()
    {
        var platform = await PlatformToken();
        var owner = await OwnerToken();
        var (tenant, home) = (TenantOf(owner), await Tenancy(owner));
        var ticket = new { propertyId = home.Property, name = "Rice", unit = "kg", category = "Food" };
        Assert.True(await Status("POST", "stock", owner, ticket) is 200 or 201 or 400);
        var plan = await NewPlan(platform, "basic", Terms(monthly: 100, modules: ["bookings"]));
        Assert.Equal(204, await Status("POST", $"super-admin/businesses/{tenant}/give-plan", platform, new { planId = plan, reason = "For a test" }));
        Assert.Equal(200, await Status("GET", "stock", owner));
        await Refused(402, "not part of your Plan basic plan", "POST", "stock", owner, ticket);
        await Refused(402, "not part of your Plan basic plan", "GET", "analytics", owner);
        Assert.Equal(402, await Status("PUT", "branding", owner, new { name = "Mine", color = "#123D32" }));
        Assert.Equal(402, await Status("PUT", "automations/late-fees", owner, new { enabled = true }));
        // What belongs to every plan goes on working.
        Assert.Equal(200, await Status("GET", "finance/reports/collections", owner));
        Assert.Equal(201, await Status("POST", "receipts", owner, new { residentId = home.Resident, amount = 10, method = "Cash", receivedOn = today }));
    }

    [Fact]
    public async Task MessagesAndFilesStopAtThePlansAllowance()
    {
        var mail = new Provider();
        using var server = Connected(mail);
        bare = server.CreateClient();
        var platform = await PlatformToken();
        var owner = await OwnerToken();
        var (tenant, home) = (TenantOf(owner), await Tenancy(owner));
        var plan = await NewPlan(platform, "few", Terms(monthly: 100, storageMb: 0, notifications: 3));
        Assert.Equal(204, await Status("POST", $"super-admin/businesses/{tenant}/give-plan", platform, new { planId = plan, reason = "For a test" }));
        await Dispatch(server);
        var platformMail = mail.Calls.Count;
        // What NestStay writes to its customer is not counted against them.
        Assert.True(platformMail > 0);
        Database(db =>
        {
            for (var i = 0; i < 6; i++) db.NotificationDeliveries.Add(new NotificationDelivery { TenantId = tenant, Channel = "Email", Recipient = $"r{i}@example.test", Subject = "Hello", Body = "Text", GroupKey = Guid.NewGuid().ToString("N"), DedupeKey = Guid.NewGuid().ToString("N") });
            db.SaveAcrossWorkspaces().Wait(); return 0;
        });
        await Task.WhenAll(Dispatch(server), Dispatch(server), Dispatch(server));
        Assert.Equal(3, mail.Calls.Count - platformMail);
        Assert.Equal((3, 3), Database(db => (db.NotificationDeliveries.IgnoreQueryFilters().Count(d => d.TenantId == tenant && d.Template == null && d.SentAt != null), db.NotificationDeliveries.IgnoreQueryFilters().Count(d => d.TenantId == tenant && d.Status == "Blocked"))));
        var form = new MultipartFormDataContent { { new StringContent("Aadhaar"), "type" }, { new ByteArrayContent(Encoding.ASCII.GetBytes("%PDF-1.4 test")) { Headers = { ContentType = new("application/pdf") } }, "file", "id.pdf" } };
        var refused = await Send("POST", $"resident-documents/resident/{home.Resident}", owner, form);
        Assert.Equal(402, (int)refused.StatusCode);
        Assert.Contains("storage", await refused.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task OwnersHearAboutALimitBeforeTheyReachItAndOnlyOnce()
    {
        var platform = await PlatformToken();
        var owner = await OwnerToken();
        var tenant = TenantOf(owner);
        var plan = await NewPlan(platform, "tiny", Terms(monthly: 100, beds: 5));
        Assert.Equal(204, await Status("POST", $"super-admin/businesses/{tenant}/give-plan", platform, new { planId = plan, reason = "For a test" }));
        await Tenancy(owner, capacity: 4);
        await Pass(api);
        await Pass(api);
        Assert.Single(Database(db => db.Notifications.IgnoreQueryFilters().Where(n => n.TenantId == tenant && n.Title.Contains("nearly at your limit")).ToList()));
        var month = Database(db => db.UsageMonths.IgnoreQueryFilters().AsNoTracking().Single(u => u.TenantId == tenant));
        Assert.Equal((1, 4, 1), (month.Properties, month.Beds, month.Residents));
        Assert.True(month.ApiCalls > 0);
    }

    // ---- Stopping and starting a customer ----

    [Fact]
    public async Task ASuspendedBusinessKeepsItsRecordsAndReachesItsAccount()
    {
        var platform = await PlatformToken();
        string owner = await OwnerToken(), other = await OwnerToken();
        var (tenant, home) = (TenantOf(owner), await Tenancy(owner));
        var counts = Database(db => (db.Residents.IgnoreQueryFilters().Count(r => r.TenantId == tenant), db.Invoices.IgnoreQueryFilters().Count(r => r.TenantId == tenant)));
        Assert.Equal(400, await Status("POST", $"super-admin/businesses/{tenant}/suspend", platform, new { reason = "" }));
        Assert.Equal(204, await Status("POST", $"super-admin/businesses/{tenant}/suspend", platform, new { reason = "Unpaid for a long time" }));
        foreach (var path in new[] { "residents", "dashboard", "invoices" }) Assert.Equal(403, await Status("GET", path, owner));
        foreach (var path in new[] { "subscription", "account", "support", "usage", "account/export", "auth/me" }) Assert.Equal(200, await Status("GET", path, owner));
        // The owner is told why.
        Assert.Contains("Unpaid for a long time", (string)(await Ok("GET", "account-state", owner))["message"]!);
        Assert.Equal(200, await Status("GET", "residents", other));
        Assert.Equal(counts, Database(db => (db.Residents.IgnoreQueryFilters().Count(r => r.TenantId == tenant), db.Invoices.IgnoreQueryFilters().Count(r => r.TenantId == tenant))));
        Assert.Equal(204, await Status("POST", $"super-admin/businesses/{tenant}/reactivate", platform, new { reason = "Solved" }));
        Assert.Single((await Ok("GET", "residents", owner)).AsArray());
        Assert.Equal(204, await Status("POST", $"super-admin/businesses/{tenant}/sign-out", platform, new { reason = "Lost phone" }));
        Assert.Equal(401, await Status("GET", "residents", owner));
        Assert.Equal(200, await Status("GET", "residents", other));
        Assert.Equal(404, await Status("POST", $"super-admin/businesses/{Database(db => db.Tenants.Single(t => t.Slug == "platform").Id)}/suspend", platform, new { reason = "Itself" }));
    }

    [Fact]
    public async Task ACustomersRecordsAreSeenOnlyWithTheirPermission()
    {
        var platform = await PlatformToken();
        var owner = await OwnerToken();
        var (tenant, home) = (TenantOf(owner), await Tenancy(owner));
        var path = $"super-admin/businesses/{tenant}/records/residents";
        // What is always visible has totals and no names.
        Assert.DoesNotContain("Asha", (await Ok("GET", $"super-admin/businesses/{tenant}", platform)).ToJsonString());
        Assert.Equal(403, await Status("GET", path, platform));
        await Ok("POST", "account/support-access", owner, new { hours = 2, reason = "Help with an import" });
        var seen = (await Ok("GET", path, platform)).ToJsonString();
        Assert.Contains("Asha", seen);
        Assert.DoesNotContain("9123456780", seen);
        Assert.Contains("View records by NestStay", (await Ok("GET", "admin/audit", owner)).ToJsonString());
        Assert.Contains("View records", (await Ok("GET", "super-admin/audit", platform)).ToJsonString());
        Assert.Equal(403, await Status("GET", path, await PlatformStaff(platform, "businesses")));
        Assert.Equal(204, await Status("DELETE", "account/support-access", owner));
        Assert.Equal(403, await Status("GET", path, platform));
        await Ok("POST", "account/support-access", owner, new { hours = 1, reason = "Again" });
        Database(db => db.SupportAccess.IgnoreQueryFilters().ExecuteUpdate(u => u.SetProperty(a => a.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1))));
        Assert.Equal(403, await Status("GET", path, platform));
    }

    // ---- Support ----

    [Fact]
    public async Task ATicketGoesFromOpenToClosedAndStaysWithItsOwner()
    {
        var platform = await PlatformToken();
        string owner = await OwnerToken(), stranger = await OwnerToken();
        var tenant = TenantOf(owner);
        var id = (int)(await Ok("POST", "support", owner, new { subject = "Import stops", category = "Data and import", priority = "High", message = "It stops at row 4." }))["id"]!;
        async Task<string> State() => (await Ok("GET", $"support/{id}", owner))["status"]!.ToString();
        var desk = $"super-admin/tickets/{tenant}/{id}";
        Assert.Equal("Open", await State());
        var me = (int)(await Ok("GET", "auth/me", platform))["id"]!;
        Assert.Equal(204, await Status("PUT", desk, platform, new { assigneeUserId = me }));
        Assert.Equal("Assigned", await State());
        // An owner is not a member of the support team.
        Assert.Equal(400, await Status("PUT", desk, platform, new { assigneeUserId = (int)(await Ok("GET", "auth/me", owner))["id"]! }));
        await Ok("POST", $"{desk}/messages", platform, new { message = "Private thought", @internal = true });
        Assert.Equal("Assigned", await State());
        await Ok("POST", $"{desk}/messages", platform, new { message = "Send us the file, please.", waiting = true });
        Assert.Equal("Waiting for customer", await State());
        Assert.DoesNotContain("Private thought", (await Ok("GET", $"support/{id}", owner)).ToJsonString());
        Assert.DoesNotContain("internal", (await Ok("GET", "admin/audit", owner)).ToJsonString());
        Assert.Contains("Private thought", (await Ok("GET", desk, platform)).ToJsonString());

        var reply = (int)(await Ok("POST", $"support/{id}/messages", owner, new { message = "Here it is." }))["id"]!;
        Assert.Equal("In progress", await State());
        static MultipartFormDataContent Pdf() => new() { { new ByteArrayContent(Encoding.ASCII.GetBytes("%PDF-1.4 test")) { Headers = { ContentType = new("application/pdf") } }, "file", "rows.pdf" } };
        var file = (int)(await Body(await Send("POST", $"support/{id}/messages/{reply}/files", owner, Pdf())))["id"]!;
        Assert.Equal(200, await Status("GET", $"{desk}/files/{file}", platform));
        Assert.Equal(200, await Status("GET", $"support/{id}/files/{file}", owner));
        // Nobody else: not by its number, and not through a ticket of their own.
        var theirs = (int)(await Ok("POST", "support", stranger, new { subject = "Mine", category = "Other", priority = "Low", message = "Hello" }))["id"]!;
        foreach (var path in new[] { $"support/{id}", $"support/{id}/files/{file}", $"support/{theirs}/files/{file}" }) Assert.Equal(404, await Status("GET", path, stranger));
        Assert.Equal(404, await Status("POST", $"support/{id}/messages", stranger, new { message = "Hi" }));
        Assert.Equal(404, await Status("GET", $"super-admin/tickets/{TenantOf(stranger)}/{id}", platform));

        Assert.Equal(409, await Status("PUT", desk, platform, new { status = "Closed" }));
        Assert.Equal(204, await Status("PUT", desk, platform, new { status = "Resolved" }));
        Assert.Equal(204, await Status("POST", $"support/{id}/rating", owner, new { rating = 5, feedback = "Quick" }));
        Assert.Equal(204, await Status("POST", $"support/{id}/open", owner));
        Assert.Equal("In progress", await State());
        Assert.Equal(204, await Status("PUT", desk, platform, new { status = "Resolved" }));
        // It closes by itself after a week without a word.
        Database(db => db.SupportTickets.IgnoreQueryFilters().Where(t => t.Id == id).ExecuteUpdate(u => u.SetProperty(t => t.ResolvedAt, DateTimeOffset.UtcNow.AddDays(-8))));
        Database(db => db.SupportTickets.IgnoreQueryFilters().Where(t => t.Id == theirs).ExecuteUpdate(u => u.SetProperty(t => t.DueAt, DateTimeOffset.UtcNow.AddHours(-1))));
        await Pass(api);
        Assert.Equal("Closed", await State());
        Assert.NotNull(Database(db => db.SupportTickets.IgnoreQueryFilters().Single(t => t.Id == theirs).EscalatedAt));
        Assert.Equal(409, await Status("POST", $"support/{id}/messages", owner, new { message = "Too late" }));
    }

    // ---- Branding ----

    [Fact]
    public async Task ABrandIsReadableSafeAndSeenOnlyByItsOwnResidents()
    {
        var platform = await PlatformToken();
        string owner = await OwnerToken(), other = await OwnerToken();
        var (tenant, home) = (TenantOf(owner), await Tenancy(owner));
        var plan = await NewPlan(platform, "brand", Terms(monthly: 100, features: ["white-label", "custom-domain"]));
        Assert.Equal(204, await Status("POST", $"super-admin/businesses/{tenant}/give-plan", platform, new { planId = plan, reason = "For a test" }));
        // White text on yellow cannot be read, and a name is not a place for markup.
        Assert.Equal(400, await Status("PUT", "branding", owner, new { name = "Lake House", color = "#FFEE88", accent = "#FFFFFF" }));
        foreach (var bad in new[] { "<script>alert(1)</script>", "{{name}}" }) Assert.Equal(400, await Status("PUT", "branding", owner, new { name = bad, color = "#1B3A5C", accent = "#F0C987" }));
        Assert.Equal(400, await Status("PUT", "branding", owner, new { name = "Lake House", color = "red;}", accent = "#F0C987" }));
        Assert.Equal(204, await Status("PUT", "branding", owner, new { name = "Lake House", color = "#1B3A5C", accent = "#F0C987", footer = "Lake House, Pune", supportEmail = "hello@lakehouse.test" }));
        Assert.Equal("Lake House", (await Ok("GET", "branding", owner))["name"]!.ToString());
        Assert.DoesNotContain("Lake House", (await Ok("GET", "branding", other)).ToJsonString());

        static MultipartFormDataContent Logo(string type, byte[] bytes) => new() { { new ByteArrayContent(bytes) { Headers = { ContentType = new MediaTypeHeaderValue(type) } }, "file", "logo.png" } };
        byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
        Assert.Equal(400, (int)(await Send("PUT", "branding/logo", owner, Logo("image/svg+xml", "<svg onload='x'/>"u8.ToArray()))).StatusCode);
        Assert.Equal(400, (int)(await Send("PUT", "branding/logo", owner, Logo("image/png", "<svg/>"u8.ToArray()))).StatusCode);
        Assert.Equal(204, (int)(await Send("PUT", "branding/logo", owner, Logo("image/png", png))).StatusCode);
        Assert.Equal(200, await Status("GET", "branding/logo", owner));
        Assert.Equal(404, await Status("GET", "branding/logo", other));

        var invoice = await (await Send("GET", $"invoices/{home.Invoice}/pdf", owner)).Content.ReadAsStringAsync();
        Assert.Contains("Lake House", invoice);
        // A domain is only written down. Looking at its DNS and serving it are done by people.
        Assert.Equal(400, await Status("PUT", "branding/domain", owner, new { domain = "not a domain" }));
        Assert.Equal(204, await Status("PUT", "branding/domain", owner, new { domain = "stay.lakehouse.test" }));
        Assert.Null(Database(db => db.TenantProfiles.IgnoreQueryFilters().Single(p => p.TenantId == tenant).DomainVerifiedAt));
        // Without the plan the documents say NestStay again, and the brand is kept for later.
        var basic = await NewPlan(platform, "plain", Terms(monthly: 100));
        Assert.Equal(204, await Status("POST", $"super-admin/businesses/{tenant}/give-plan", platform, new { planId = basic, reason = "For a test" }));
        var payment = (await Ok("POST", "payments", owner, new { invoiceId = home.Invoice, amount = 1, method = "Cash", paidOn = today, reference = "" }))["id"];
        Assert.DoesNotContain("Lake House", await (await Send("GET", $"payments/{payment}/receipt", owner)).Content.ReadAsStringAsync());
        // What was already issued stays as it was issued.
        Assert.Equal(invoice, await (await Send("GET", $"invoices/{home.Invoice}/pdf", owner)).Content.ReadAsStringAsync());
        Assert.Equal("Lake House", Database(db => db.TenantProfiles.IgnoreQueryFilters().Single(p => p.TenantId == tenant).BrandName));
    }

    // ---- Figures ----

    [Fact]
    public async Task BusinessAnalyticsAgreeWithTheRecords()
    {
        var owner = await OwnerToken();
        var tenant = TenantOf(owner);
        int Property(string name) => (int)Ok("POST", "properties", owner, new { name, location = "City", gender = "Men" }).Result["id"]!;
        int Room(int property, int beds) => (int)Ok("POST", "rooms", owner, new { propertyId = property, number = "1", floor = 1, capacity = beds, rent = 3000, isAc = false }).Result["id"]!;
        var (a, b) = (Property("Alpha"), Property("Beta"));
        var (roomA, roomB) = (Room(a, 2), Room(b, 2));
        // One bed of four, for the last ten days including today.
        var joined = Clock.Today.AddDays(-9);
        var person = (int)(await Ok("POST", "residents", owner, new { name = "Asha", phone = "9123456780", roomId = roomA, bed = 1, joinedOn = joined.ToString("yyyy-MM-dd"), rent = 3000, deposit = 5000 }))["id"]!;
        await Ok("POST", "receipts", owner, new { residentId = person, amount = 1000, method = "Cash", receivedOn = today });
        var from = Clock.Today.AddDays(-9);
        // The rooms were there for the whole period.
        Database(db => db.Rooms.IgnoreQueryFilters().Where(r => r.TenantId == tenant).ExecuteUpdate(u => u.SetProperty(r => r.CreatedAt, DateTimeOffset.UtcNow.AddDays(-60))));
        var billed = Database(db => db.Invoices.IgnoreQueryFilters().Where(i => i.TenantId == tenant && i.Kind == "Rent").Sum(i => i.Amount));
        var all = await Ok("GET", $"analytics?from={from:yyyy-MM-dd}&to={today}", owner);
        decimal? Figure(JsonNode view, string key) => (decimal?)view["figures"]!.AsArray().Single(f => f!["key"]!.ToString() == key)!["value"];
        Assert.Equal((40, 10), ((int)all["now"]!["available"]!, (int)all["now"]!["occupied"]!));
        Assert.Equal((25m, 1000m, 0m), (Figure(all, "occupancy"), Figure(all, "collected"), Figure(all, "expenses")));
        // A deposit is held for the resident. It is neither revenue nor collected rent.
        Assert.Equal(5000m, (decimal)all["deposits"]!);
        var revenue = Figure(all, "revenue")!.Value;
        Assert.Equal((decimal)(await Ok("GET", $"finance/reports/profit-loss?from={from:yyyy-MM-dd}&to={today}", owner))["totals"]!.AsArray()[4]!, revenue);
        Assert.Equal((Math.Round(revenue * 30 / 40, 2), Math.Round(revenue * 30 / 10, 2)), (Figure(all, "perAvailable")!.Value, Figure(all, "perOccupied")!.Value));
        Assert.Equal(billed - 1000m, (decimal)all["outstanding"]!);
        var one = await Ok("GET", $"analytics?from={from:yyyy-MM-dd}&to={today}&propertyId={b}", owner);
        Assert.Equal((0m, 0m, 0m), (Figure(one, "occupancy"), Figure(one, "revenue"), Figure(one, "collected")));
        Assert.Equal(["Alpha", "Beta"], all["properties"]!.AsArray().Select(p => p!["name"]!.ToString()).Order());
        // Comparisons, every section as a file, and nobody else's figures.
        foreach (var compare in new[] { "previous", "year", "none" }) await Ok("GET", $"analytics?compare={compare}", owner);
        foreach (var section in NestStay.Api.Modules.Insights.BusinessAnalytics.Sections) foreach (var format in new[] { "csv", "xlsx", "pdf" }) Assert.Equal(200, await Status("GET", $"analytics/{section}?format={format}", owner));
        Assert.Equal(404, await Status("GET", $"analytics?propertyId={a}", await OwnerToken()));
        Assert.Equal(400, await Status("GET", "analytics?from=2020-01-01&to=2026-01-01", owner));
    }

    [Fact]
    public async Task PlatformFiguresCountSubscriptionsAndNeverRent()
    {
        var bank = new TestBank();
        using var server = Selling(bank);
        var platform = await PlatformToken();
        var plan = await NewPlan(platform, "grow", Terms(monthly: 1000, annual: 9600));
        string monthly = await OwnerToken(), yearly = await OwnerToken(), leaving = await OwnerToken();
        await OwnerToken();
        await Buy(bank, monthly, plan);
        await Buy(bank, yearly, plan, "Annual");
        await Buy(bank, leaving, plan);
        var home = await Tenancy(monthly);
        await Ok("POST", "receipts", monthly, new { residentId = home.Resident, amount = 77777, method = "Cash", receivedOn = today });
        var board = await Ok("GET", "super-admin/dashboard", platform);
        Assert.Equal((2800m, 33600m, 3, 1, 11600m), ((decimal)board["mrr"]!, (decimal)board["arr"]!, (int)board["paying"]!, (int)board["trials"]!, (decimal)board["collectedThisMonth"]!));
        Assert.Equal(1, (int)board["founding"]!);
        var left = TenantOf(leaving);
        Assert.Equal(204, await Status("POST", "subscription/cancel", leaving, new { reason = "Closing" }));
        await OnDay(server, PlanOf(left).EndsOn!.Value.AddDays(1));
        var view = await Ok("GET", "super-admin/analytics", platform);
        Assert.Equal((1800m, 2, 1, 1000m, 11600m), ((decimal)view["mrr"]!, (int)view["paying"]!, (int)view["lostCustomers"]!, (decimal)view["lostMrr"]!, (decimal)view["collected"]!));
        Assert.Equal((4, 3, 75m), ((int)view["trialsStarted"]!, (int)view["trialsPaid"]!, (decimal)view["conversion"]!));
        Assert.DoesNotContain("77777", view.ToJsonString() + board.ToJsonString());
        Assert.Equal((decimal)view["mrr"]!, (decimal)view["months"]!.AsArray().Last()!["mrr"]!);
        Assert.Equal(11600m, (decimal)(await Ok("GET", "super-admin/analytics/revenue", platform))["totals"]!.AsArray()[9]!);
        foreach (var format in new[] { "csv", "xlsx", "pdf" }) Assert.Equal(200, await Status("GET", $"super-admin/analytics/revenue?format={format}", platform));
    }

    // ---- Health, news and the website ----

    [Fact]
    public async Task TheHealthPageTellsWhatWorksAndNoSecrets()
    {
        var mail = new Provider();
        using var server = Connected(mail);
        bare = server.CreateClient();
        var platform = await PlatformToken();
        var owner = await OwnerToken();
        var tenant = TenantOf(owner);
        var run = Database(db => { var r = new AutomationRun { TenantId = tenant, Key = "vacancy-alert", PeriodKey = "2026-01-01", Status = "DeadLetter", Attempts = 5, Summary = "Secret detail about Asha" }; db.AutomationRuns.Add(r); db.SaveAcrossWorkspaces().Wait(); return r.Id; });
        Assert.Equal(204, await Status("PUT", "automations/vacancy-alert", owner, new { enabled = true }));
        await Pass(server);
        var page = await Ok("GET", "super-admin/health", platform);
        var states = page["rows"]!.AsArray().ToDictionary(r => r!["key"]!.ToString(), r => r!["state"]!.ToString());
        Assert.Equal(("Good", "Good", "Good", "Off", "Off", "Unknown"), (states["api"], states["database"], states["email"], states["sms"], states["payments"], states["backup"]));
        var text = page.ToJsonString();
        var password = new Npgsql.NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("NESTSTAY_TEST_CONNECTION") ?? "Password=localtest").Password!;
        foreach (var secret in new[] { MailKey, "Secret detail about Asha", "Password=", "Host=", "   at " }.Concat(password.Length > 7 ? [password] : Array.Empty<string>())) Assert.DoesNotContain(secret, text);
        Assert.Contains("vacancy-alert", text);
        Assert.Equal(204, await Status("POST", $"super-admin/health/runs/{run}/retry", platform));
        Assert.Equal(409, await Status("POST", $"super-admin/health/runs/{run}/retry", platform));
        Assert.Equal(404, await Status("POST", "super-admin/health/runs/999999/retry", platform));
        Assert.Contains("Retry automation by NestStay", (await Ok("GET", "admin/audit", owner)).ToJsonString());
    }

    [Fact]
    public async Task AnAnnouncementReachesEachChosenOwnerOnce()
    {
        var platform = await PlatformToken();
        string owner = await OwnerToken(), other = await OwnerToken();
        var (mine, theirs) = (TenantOf(owner), TenantOf(other));
        object Note(string title, string audience, string[]? targets = null, DateTimeOffset? at = null, DateTimeOffset? until = null) => new { kind = "Maintenance", title, body = "Sunday, 2 am to 3 am.", audience, targets, publishAt = at, expiresAt = until };
        await Ok("POST", "super-admin/announcements", platform, Note("For one", "Tenants", [Database(db => db.TenantProfiles.IgnoreQueryFilters().Single(p => p.TenantId == mine).PublicId)]));
        await Ok("POST", "super-admin/announcements", platform, Note("For trials", "Plans", ["trial"]));
        var later = (int)(await Ok("POST", "super-admin/announcements", platform, Note("Later", "All", at: DateTimeOffset.UtcNow.AddDays(1))))["id"]!;
        Assert.Equal(400, await Status("POST", "super-admin/announcements", platform, Note("Nobody", "Tenants", ["999999"])));
        Assert.Equal(400, await Status("POST", "super-admin/announcements", platform, Note("Ends first", "All", until: DateTimeOffset.UtcNow.AddDays(-1))));
        await Task.WhenAll(Pass(api), Pass(api));
        await Pass(api);
        List<string> Seen(int tenant) => Database(db => db.Notifications.IgnoreQueryFilters().Where(n => n.TenantId == tenant && n.Page == "Support").Select(n => n.Title).Order().ToList());
        Assert.Equal(["For one", "For trials"], Seen(mine));
        Assert.Equal(["For trials"], Seen(theirs));
        Assert.DoesNotContain("For one", (await Ok("GET", "announcements", other)).ToJsonString());
        Assert.Equal(2, (await Ok("GET", "announcements", owner)).AsArray().Count);
        Assert.Equal(204, await Status("POST", $"super-admin/announcements/{later}/withdraw", platform));
        Assert.Equal(409, await Status("PUT", $"super-admin/announcements/{later}", platform, Note("Changed", "All")));
    }

    [Fact]
    public async Task TheWebsiteShowsPublishedPlansAndTakesEnquiries()
    {
        var platform = await PlatformToken();
        await NewPlan(platform, "seen", Terms(monthly: 499));
        var tenant = TenantOf(await OwnerToken());
        await Ok("POST", "super-admin/plans", platform, PlanBody("private", "For one customer", Terms(monthly: 1), forTenantId: tenant));
        var plans = (await Ok("GET", "public/plans", "")).ToJsonString();
        Assert.Contains("Plan seen", plans);
        Assert.Contains("Free trial", plans);
        // Neither drafts nor another customer's own plan.
        foreach (var hidden in new[] { "For one customer", "Starter", "Enterprise" }) Assert.DoesNotContain(hidden, plans);
        object Lead(string message, int seconds = 20, string website = "") => new { kind = "Demo", name = "Kiran", email = "kiran@example.test", phone = "9876543210", business = "Hill PG", beds = 40, message, seconds, website };
        Assert.Equal(202, await Status("POST", "public/leads", null, Lead("Please show us.")));
        Assert.Equal(202, await Status("POST", "public/leads", null, Lead("Buy now", website: "http://spam.test")));
        Assert.Equal(400, await Status("POST", "public/leads", null, Lead("Too quick", 0)));
        var leads = (await Ok("GET", "super-admin/leads", platform)).AsArray();
        Assert.Equal("Please show us.", Assert.Single(leads)!["message"]!.ToString());
        Assert.Equal(204, await Status("PUT", $"super-admin/leads/{leads[0]!["id"]}", platform, new { status = "Contacted", note = "Called" }));
    }
}
