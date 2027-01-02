using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NestStay.Api.Common;
using NestStay.Api.Modules.Automation;
using NestStay.Domain;

// The automation engine, the message queue and the reports that providers send back. Every provider here is a double.
public partial class Workflows
{
    // Stands in for a provider. Keeps what it was sent and answers as the test says.
    sealed class Provider(Func<HttpRequestMessage, string, HttpResponseMessage>? answer = null) : HttpMessageHandler
    {
        int number;
        public Func<HttpRequestMessage, string, HttpResponseMessage>? Answer { get; set; } = answer;
        public System.Collections.Concurrent.ConcurrentQueue<(string Method, string Url, string? Auth, string Body)> Calls { get; } = new();
        public static HttpResponseMessage Json(object value, HttpStatusCode status = HttpStatusCode.OK) => new(status) { Content = System.Net.Http.Json.JsonContent.Create(value) };
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Calls.Enqueue((request.Method.Method, request.RequestUri!.ToString(), request.Headers.Authorization?.ToString(), body));
            return Answer?.Invoke(request, body) ?? Json(new { id = $"mail_{Interlocked.Increment(ref number)}" });
        }
    }

    const string MetaSecret = "meta-app-secret-for-tests", MetaToken = "meta-access-token-for-tests", VerifyToken = "meta-verify-token-for-tests", MailKey = "re_test_key_for_tests";
    static readonly string MailHook = "whsec_" + Convert.ToBase64String("a-mail-webhook-secret-for-tests!"u8.ToArray());
    static (string, string)[] WhatsAppSettings =>
    [
        ("WhatsApp:Approved", "true"), ("WhatsApp:AccessToken", MetaToken), ("WhatsApp:VerifyToken", VerifyToken), ("WhatsApp:AppSecret", MetaSecret), ("WhatsApp:PhoneNumberId", "1002003004"), ("WhatsApp:GraphVersion", "v21.0"),
        ("WhatsApp:Templates:announcement:Name", "hostel_notice"), ("WhatsApp:Templates:announcement:Language", "en"), ("WhatsApp:Templates:announcement:Variables", "name,property,detail"),
        ("WhatsApp:Templates:invitation:Name", "registration_link"), ("WhatsApp:Templates:invitation:Language", "en"), ("WhatsApp:Templates:invitation:Variables", "name,property,link")
    ];
    WebApplicationFactory<Program> Connected(Provider? mail = null, Provider? whatsApp = null, params (string Key, string Value)[] settings) => api.WithWebHostBuilder(b =>
    {
        b.UseSetting("Cors:AllowedOrigin", "https://portal.example.com");
        if (mail != null) b.UseSetting("Mail:ApiKey", MailKey).UseSetting("Mail:From", "test@example.com").UseSetting("Mail:WebhookSecret", MailHook);
        if (whatsApp != null) foreach (var (key, value) in WhatsAppSettings) b.UseSetting(key, value);
        foreach (var (key, value) in settings) b.UseSetting(key, value);
        b.ConfigureServices(s =>
        {
            if (mail != null) s.AddHttpClient("mail").ConfigurePrimaryHttpMessageHandler(() => mail);
            if (whatsApp != null) s.AddHttpClient("whatsapp").ConfigurePrimaryHttpMessageHandler(() => whatsApp);
        });
    });
    static async Task Dispatch(WebApplicationFactory<Program> server)
    {
        using var scope = server.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<DeliveryService>().DispatchDue(default);
    }
    static async Task Scheduled(WebApplicationFactory<Program> server)
    {
        using var scope = server.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<AutomationService>().RunAlways(default);
    }
    List<NotificationDelivery> Queue(int? user = null) => Database(db => db.NotificationDeliveries.IgnoreQueryFilters().AsNoTracking().Where(d => user == null || d.UserId == user).OrderBy(d => d.Id).ToList());
    int UserOf(string email) => Database(db => db.Users.IgnoreQueryFilters().Single(u => u.Email == email).Id);
    static object Notice(int property, string detail, string[] channels, Guid? request = null, DateTimeOffset? scheduled = null) => new { propertyId = property, template = "announcement", detail, channels, requestId = request ?? Guid.NewGuid(), scheduled };

    [Fact]
    public async Task AnAutomationCanBelongToOnePropertyAndNeverOverlaps()
    {
        string owner = await OwnerToken(), other = await OwnerToken();
        var (mine, second) = (await Tenancy(owner), await Tenancy(owner));
        var theirs = await NewProperty(other);
        object Settings(bool enabled = true, string zone = "Asia/Kolkata", int lead = 3) => new { enabled, runHour = 7, runMinute = 30, timeZone = zone, leadDays = lead, channels = new[] { "InApp" }, recipients = "Owners" };
        Assert.Equal(404, await Status("PUT", $"automations/payment-due-soon?propertyId={theirs}", owner, Settings()));
        Assert.Equal(400, await Status("PUT", $"automations/payment-due-soon?propertyId={mine.Property}", owner, Settings(zone: "Mars/Olympus")));
        Assert.Equal(400, await Status("PUT", $"automations/payment-due-soon?propertyId={mine.Property}", owner, Settings(lead: 91)));
        Assert.Equal(400, await Status("PUT", $"automations/collection-summary?propertyId={mine.Property}", owner, Settings()));
        Assert.Equal(400, await Status("PUT", "automations/payment-due-soon", owner, new { enabled = true, channels = new[] { "Fax" } }));
        Assert.Equal(400, await Status("PUT", "automations/daily-summary", owner, new { enabled = true, channels = new[] { "InApp" }, recipients = "Residents" }));

        Assert.Equal(204, await Status("PUT", $"automations/payment-due-soon?propertyId={mine.Property}", owner, Settings(zone: "Europe/London")));
        // The whole workspace would announce the same invoices a second time.
        Assert.Equal(409, await Status("PUT", "automations/payment-due-soon", owner, Settings()));
        Assert.Equal(204, await Status("PUT", $"automations/payment-due-soon?propertyId={second.Property}", owner, Settings(enabled: false)));
        var row = (await Ok("GET", $"automations?propertyId={mine.Property}", owner))["automations"]!.AsArray().Single(a => a!["key"]!.ToString() == "payment-due-soon")!;
        Assert.Equal((true, "Europe/London", 7, 30), ((bool)row["enabled"]!, row["timeZone"]!.ToString(), (int)row["runHour"]!, (int)row["runMinute"]!));
        // Either the next half past seven in London, or now when today's has passed and has not run.
        var next = TimeZoneInfo.ConvertTime(DateTimeOffset.Parse(row["nextAt"]!.ToString()), TimeZoneInfo.FindSystemTimeZoneById("Europe/London"));
        Assert.True((next.Hour, next.Minute) == (7, 30) || (next - DateTimeOffset.UtcNow).Duration() < TimeSpan.FromMinutes(1), next.ToString());

        Database(db => db.Invoices.IgnoreQueryFilters().Where(i => i.Id == mine.Invoice || i.Id == second.Invoice).ExecuteUpdate(s => s.SetProperty(i => i.DueDate, Day(1))));
        Assert.Equal(204, await Status("POST", $"automations/payment-due-soon/run?propertyId={mine.Property}", owner));
        var run = Database(db => db.AutomationRuns.IgnoreQueryFilters().Single(r => r.Key == "payment-due-soon"));
        Assert.Equal(("Succeeded", mine.Property, 1, true), (run.Status, run.ScopeId, run.Handled, run.Manual));
        var note = Assert.Single(Queue(), d => d.Template == "rent-due");
        Assert.Equal((mine.Property, "InApp", "Sent"), (note.PropertyId!.Value, note.Channel, note.Status));
        Assert.Single(note.Body.Split('\n'), line => line.Contains("Asha: INR 1,000.00"));
        // The next day's run has nothing new to say about the same invoice at the same stage.
        NextWindow("payment-due-soon");
        Assert.Contains((await Ok("GET", "admin/audit?page=1&pageSize=50", owner))["items"]!.AsArray(), e => e!["details"]!.ToString().Contains($"payment-due-soon, scope {mine.Property}, enabled, 07:30 Europe/London"));
        Assert.Empty((await Ok("GET", "automations/runs?page=1", other))["items"]!.AsArray());
        Assert.Equal(404, await Status("GET", $"automations?propertyId={mine.Property}", other));
    }

    [Fact]
    public void SchedulesKeepLocalTimeAcrossClockChanges()
    {
        var daily = AutomationService.Definitions.Single(d => d.Key == "daily-summary");
        var london = new AutomationSetting { TimeZone = "Europe/London", RunHour = 1, RunMinute = 30 };
        // On 29 March 2026 half past one does not exist in London. The next minute that does is two o'clock.
        Assert.Equal(new DateTimeOffset(2026, 3, 29, 1, 0, 0, TimeSpan.Zero), Schedule.Next(daily, london, new DateTimeOffset(2026, 3, 29, 0, 15, 0, TimeSpan.Zero), false));
        // In October the hour happens twice, and both belong to the same day's run.
        Assert.Equal(AutomationService.Period(Cadence.Daily, Schedule.Local(london, new DateTimeOffset(2026, 10, 25, 0, 30, 0, TimeSpan.Zero))), AutomationService.Period(Cadence.Daily, Schedule.Local(london, new DateTimeOffset(2026, 10, 25, 1, 30, 0, TimeSpan.Zero))));
        var india = new AutomationSetting { RunHour = 6, RunMinute = 45 };
        Assert.Equal(new DateTimeOffset(2026, 5, 5, 1, 15, 0, TimeSpan.Zero), Schedule.Next(daily, india, new DateTimeOffset(2026, 5, 4, 10, 0, 0, TimeSpan.Zero), true));
        Assert.Equal(new DateTimeOffset(2026, 6, 1, 1, 15, 0, TimeSpan.Zero), Schedule.Next(AutomationService.Definitions.Single(d => d.Key == "monthly-summary"), india, new DateTimeOffset(2026, 5, 4, 10, 0, 0, TimeSpan.Zero), true));
        Assert.Equal((0, 0, 12, 1, 1), (AutomationService.Handled("Nothing due in 3 days"), AutomationService.Handled("0 task(s) created"), AutomationService.Handled("12 invoice(s) created"), AutomationService.Handled("Summary posted"), AutomationService.Handled("May 2026 reported")));
    }

    [Fact]
    public async Task AFailedRunIsRetriedThenWaitsForAPersonAndIsNeverDoneTwice()
    {
        var (owner, other) = (await OwnerToken(), await OwnerToken());
        var world = await Tenancy(owner);
        var tenant = TenantOf(world.Property);
        Assert.Equal(204, await Status("PUT", "automations/weekly-summary", owner, new { enabled = true, channels = new[] { "InApp" } }));
        // A stored template with an unknown variable cannot be filled in, so the run fails.
        Insert(new CommunicationTemplate { TenantId = tenant, Key = "summary", Subject = "Summary", Body = "{nonsense}" });
        Assert.Equal(204, await Status("POST", "automations/weekly-summary/run", owner));
        AutomationRun Run() => Database(db => db.AutomationRuns.IgnoreQueryFilters().AsNoTracking().Single(r => r.Key == "weekly-summary"));
        var first = Run();
        Assert.Equal(("Failed", 1), (first.Status, first.Attempts));
        Assert.InRange(first.NextAttemptAt!.Value, DateTimeOffset.UtcNow.AddMinutes(4), DateTimeOffset.UtcNow.AddMinutes(6));
        Assert.DoesNotContain("nonsense", first.Summary);
        await Scheduled(api);
        Assert.Equal(1, Run().Attempts);
        async Task Pass()
        {
            var due = DateTimeOffset.UtcNow.AddMinutes(-1);
            Database(db => db.AutomationRuns.IgnoreQueryFilters().Where(r => r.Status == "Failed").ExecuteUpdate(s => s.SetProperty(r => r.NextAttemptAt, due)));
            await Scheduled(api);
        }
        for (var i = 0; i < 4; i++) await Pass();
        Assert.Equal(("DeadLetter", AutomationService.MaxAttempts, null), (Run().Status, Run().Attempts, Run().NextAttemptAt));
        // The owner is told when it first fails and when it gives up, not on every attempt.
        Assert.Equal(2, Database(db => db.Notifications.IgnoreQueryFilters().Count(n => n.TenantId == tenant && n.Category == "automation-failure")));
        Assert.Equal(1, (int)(await Ok("GET", "automations", owner))["failed"]!);
        Assert.Equal(1, (int)(await Ok("GET", "automations/runs?page=1&status=Problem", owner))["total"]!);
        Assert.Contains((await Ok("GET", "notifications/summary", owner))["alerts"]!.AsArray(), a => a!["page"]!.ToString() == "Automations");

        Assert.Equal(404, await Status("POST", $"automations/runs/{first.Id}/retry", other));
        Database(db => db.Set<CommunicationTemplate>().IgnoreQueryFilters().Where(t => t.TenantId == tenant).ExecuteDelete());
        Assert.Equal(202, await Status("POST", $"automations/runs/{first.Id}/retry", owner));
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Scheduled(api)));
        Assert.Equal(("Succeeded", 1, 1), (Run().Status, Run().Attempts, Run().Handled));
        Assert.Single(Queue(), d => d.Template == "summary");
        Assert.Equal(409, await Status("POST", $"automations/runs/{first.Id}/retry", owner));
        // Done by hand is not counted as done automatically.
        Assert.Equal((0, 0), ((int)(await Ok("GET", "automations", owner))["completedToday"]!, (int)(await Ok("GET", "automations", owner))["minutesSaved"]!));
    }

    [Fact]
    public async Task OneWindowRunsOnceHoweverManyWorkersTryAndSurvivesAStoppedWorker()
    {
        var owner = await OwnerToken();
        var world = await Tenancy(owner);
        var tenant = TenantOf(world.Property);
        Assert.Equal(204, await Status("PUT", "automations/daily-summary", owner, new { enabled = true, runHour = 0, channels = new[] { "InApp" } }));
        await Task.WhenAll(Enumerable.Range(0, 6).Select(async _ => { using var scope = api.Services.CreateScope(); await scope.ServiceProvider.GetRequiredService<AutomationService>().RunDue(tenant, default); }));
        Assert.Equal((1, 1), (Database(db => db.AutomationRuns.IgnoreQueryFilters().Count(r => r.TenantId == tenant)), Queue().Count(d => d.Template == "summary")));
        var overview = await Ok("GET", "automations", owner);
        Assert.Equal((1, 1, AutomationService.Minutes("daily-summary")), ((int)overview["completedToday"]!, (int)overview["handledToday"]!, (int)overview["minutesSaved"]!));

        // A worker that stopped half way left "Running" behind. A recent one is still working; an old one is taken over.
        Database(db => { db.NotificationDeliveries.IgnoreQueryFilters().Where(d => d.TenantId == tenant).ExecuteDelete(); return 0; });
        void Stopped(int minutes, int attempts) { var at = DateTimeOffset.UtcNow.AddMinutes(-minutes); Database(db => db.AutomationRuns.IgnoreQueryFilters().Where(r => r.TenantId == tenant).ExecuteUpdate(s => s.SetProperty(r => r.Status, "Running").SetProperty(r => r.StartedAt, at).SetProperty(r => r.Attempts, attempts))); }
        string State() => Database(db => db.AutomationRuns.IgnoreQueryFilters().Single(r => r.TenantId == tenant).Status);
        Stopped(5, 1); await Scheduled(api);
        Assert.Equal(("Running", 0), (State(), Queue().Count));
        Stopped(11, 1); await Task.WhenAll(Scheduled(api), Scheduled(api), Scheduled(api));
        Assert.Equal(("Succeeded", 1), (State(), Queue().Count));
        Stopped(11, AutomationService.MaxAttempts); await Scheduled(api);
        Assert.Equal("DeadLetter", State());
    }

    [Fact]
    public async Task EventsReachTheRightPeopleOnce()
    {
        var (owner, resident, id, property, _) = await House();
        var me = UserOf("resident@neststay.local");
        async Task<int> Request(string module, object data) => (int)(await Ok("POST", $"resident/requests/{module}", resident, new { data }))["id"]!;
        await Request("complaints", new { subject = "Reported before this was on", priority = "Low", details = "x" });
        string[] keys = ["registration-notices", "booking-confirmations", "invoice-notices", "failed-payment-notices", "maintenance-notices", "transfer-notices", "notice-notifications"];
        foreach (var key in keys) Assert.Equal(204, await Status("PUT", $"automations/{key}", owner, new { enabled = true, channels = new[] { "InApp", "Email" }, recipients = "OwnersAndResidents" }));
        Assert.Equal(204, await Status("PUT", "automations/settlement-notices", owner, new { enabled = true, channels = new[] { "InApp" }, recipients = "Residents" }));
        // Guests have no account, so email is the only way to reach them.
        Assert.Equal(400, await Status("PUT", "automations/booking-confirmations", owner, new { enabled = true, channels = new[] { "InApp" }, recipients = "Residents" }));

        var complaint = await Request("complaints", new { subject = "Tap leak", priority = "High", details = "Bathroom" });
        await Request("vacating", new { date = On(40), details = "Moving" });
        await Ok("POST", "billing/charges", owner, new { residentId = id, kind = "Service", description = "Deep clean", amount = 450, dueDate = On(5) });
        var booking = await NewLead(owner, property, "Guest Person", "9000012121", new { email = "guest@example.test" });
        Database(db => { var b = db.Records.IgnoreQueryFilters().Single(r => r.Id == booking); b.Status = "Confirmed"; db.Add(new RecordEvent { TenantId = b.TenantId, RecordId = b.Id, FromStatus = "New", ToStatus = "Confirmed" }); return db.SaveChanges(); });
        Insert(new PaymentOrder { TenantId = TenantOf(property), ResidentId = id, Amount = 75, Status = "Failed", ProviderOrderId = "order_failed" });

        async Task RunAll() { foreach (var key in keys) Assert.Equal(204, await Status("POST", $"automations/{key}/run", owner)); }
        await RunAll();
        Assert.All(Database(db => db.AutomationRuns.IgnoreQueryFilters().Where(r => keys.Contains(r.Key)).ToList()), r => Assert.Equal("Succeeded", r.Status));
        var all = Queue();
        var mine = all.Where(d => d.UserId == me && d.Channel == "InApp").ToList();
        Assert.Equal(["Complaints", "Rent & Payments", "Rent & Payments", "Vacating Requests"], mine.Select(d => d.Page!).Order());
        Assert.Contains(mine, d => d.Body.Contains("Tap leak: opened"));
        Assert.Contains(mine, d => d.Body.Contains("INR 450.00"));
        Assert.Contains(mine, d => d.Body.Contains("INR 75.00 did not go through"));
        Assert.DoesNotContain(all, d => d.Body.Contains("Reported before this was on"));
        var guest = Assert.Single(all, d => d.Recipient == "guest@example.test");
        Assert.Equal(("Email", "booking", null), (guest.Channel, guest.Template, guest.UserId));
        // Staff get one list for each run, however many things happened.
        Assert.Equal(5, all.Count(d => d.UserId != me && d.UserId != null && d.Channel == "InApp"));
        Assert.Contains("Tap leak", (await NoticesAndBodies(resident)));

        var before = all.Count;
        foreach (var key in keys) NextWindow(key);
        await RunAll();
        Assert.Equal(before, Queue().Count);
        // Work that moves on is news again, but an internal note is not.
        await Ok("PATCH", $"records/complaints/{complaint}", owner, new { status = "Resolved" });
        foreach (var key in keys) NextWindow(key);
        await RunAll();
        Assert.Contains(Queue(me), d => d.Body.Contains("Tap leak: resolved"));
    }
    async Task<string> NoticesAndBodies(string token) => (await Ok("GET", "notifications/mine", token)).ToJsonString();

    [Fact]
    public async Task TemplatesConsentAndQuietHoursDecideWhatIsSent()
    {
        var (owner, resident, _, property, _) = await House();
        var me = UserOf("resident@neststay.local");
        object Template(string body, string subject = "Notice from {property}", string[]? channels = null, string fallback = "") => new { subject, body, channels = channels ?? ["InApp", "Email", "WhatsApp", "SMS", "Push"], fallback };
        foreach (var bad in new[] { Template("Hello {password}"), Template("Hello {name"), Template("x", ""), Template("x", channels: []), Template("x", channels: ["InApp"], fallback: "Email") }) Assert.Equal(400, await Status("PUT", "communications/templates/announcement", owner, bad));
        Assert.Equal(400, await Status("PUT", "communications/templates/otp", owner, Template("x")));
        await Ok("PUT", "communications/templates/announcement", owner, Template("Workspace: {detail}"));
        await Ok("PUT", $"communications/templates/announcement?propertyId={property}", owner, Template("Hi {name}, {detail}"));
        Assert.Equal(403, await Status("PUT", "communications/templates/announcement", resident, Template("x")));

        async Task<int> Say(string detail, string[] channels, Guid? request = null, DateTimeOffset? at = null) => (int)(await Ok("POST", "communications/broadcast", owner, Notice(property, detail, channels, request, at)))["queued"]!;
        var once = Guid.NewGuid();
        var sent = await Say("Water is off {link} at ten.", ["InApp", "WhatsApp", "SMS"], once);
        // Text and WhatsApp need the person's own agreement first.
        Assert.Equal(1, sent);
        Assert.Equal("Hi Demo Resident, Water is off {link} at ten.", Queue(me).Single().Body);
        Assert.Equal(0, await Say("Water is off {link} at ten.", ["InApp"], once));
        Assert.Equal("Demo Resident", (await Ok("GET", "automations/deliveries?page=1&search=demo%20resident", owner))["items"]![0]!["person"]!.ToString());

        Database(db => db.Users.IgnoreQueryFilters().Where(u => u.Id == me).ExecuteUpdate(s => s.SetProperty(u => u.PhoneNumberConfirmed, false)));
        Assert.Equal(409, await Status("PUT", "communications/preferences", resident, new { whatsApp = true }));
        Database(db => db.Users.IgnoreQueryFilters().Where(u => u.Id == me).ExecuteUpdate(s => s.SetProperty(u => u.PhoneNumberConfirmed, true).SetProperty(u => u.PhoneNumber, "9000000001")));
        Assert.Equal(400, await Status("PUT", "communications/preferences", resident, new { quietStart = 22 }));
        Assert.Equal(204, await Status("PUT", "communications/preferences", resident, new { email = false, whatsApp = true, sms = false }));
        Assert.Equal(1, await Say("Lift service", ["Email", "WhatsApp", "SMS"]));
        var message = Queue(me)[^1];
        Assert.Equal(("WhatsApp", "+919000000001"), (message.Channel, message.Recipient));
        // Changing the number ends the agreement given for the old one, also for messages already waiting.
        Database(db => db.Users.IgnoreQueryFilters().Where(u => u.Id == me).ExecuteUpdate(s => s.SetProperty(u => u.PhoneNumber, "9000000009")));
        await Dispatch(api);
        Assert.Equal("Suppressed", Queue(me).Single(d => d.Id == message.Id).Status);
        Assert.Equal(0, await Say("Lift service again", ["WhatsApp"]));

        // Quiet all day except for the hour that has just passed.
        var hour = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata")).Hour;
        Assert.Equal(204, await Status("PUT", "communications/preferences", resident, new { quietStart = hour, quietEnd = (hour + 3) % 24 }));
        Assert.Equal(1, await Say("Not now", ["InApp"]));
        var quiet = Queue(me)[^1];
        Assert.True(quiet.NextAttemptAt > DateTimeOffset.UtcNow.AddHours(1.9));
        await Dispatch(api);
        Assert.Equal("Queued", Queue(me)[^1].Status);
        Assert.Equal(204, await Status("PUT", "communications/preferences", resident, new { email = true }));
        // A message with a date waits for it.
        Assert.Equal(1, await Say("Tomorrow", ["InApp"], at: DateTimeOffset.UtcNow.AddDays(1)));
        await Dispatch(api);
        Assert.Equal("Queued", Queue(me)[^1].Status);
        Assert.Equal(400, await Status("POST", "communications/broadcast", owner, Notice(property, "x", ["InApp"], scheduled: DateTimeOffset.UtcNow.AddDays(400))));
        var read = await Ok("GET", "notifications/mine", resident);
        Assert.Contains("Water is off", read.ToJsonString());

        var night = new CommunicationPreference { QuietStart = 22, QuietEnd = 7, TimeZone = "Asia/Kolkata" };
        Assert.Equal(new DateTimeOffset(2026, 5, 5, 1, 30, 0, TimeSpan.Zero), MessageTemplates.NextAllowed(night, new DateTimeOffset(2026, 5, 4, 18, 0, 0, TimeSpan.Zero)).ToUniversalTime());
        Assert.Equal(new DateTimeOffset(2026, 5, 4, 8, 0, 0, TimeSpan.Zero), MessageTemplates.NextAllowed(night, new DateTimeOffset(2026, 5, 4, 8, 0, 0, TimeSpan.Zero)));
        Assert.Equal(("+919876543210", "+919876543210", null, null), (MessageTemplates.Phone("98765 43210"), MessageTemplates.Phone("+91-98765-43210"), MessageTemplates.Phone("12345"), MessageTemplates.Phone("9876543210 ext 4")));
    }

    static string MetaSignature(string body, string secret = MetaSecret) => "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(body)));
    static string MetaReport(string id, string status, DateTimeOffset at, string number = "1002003004") => new JsonObject { ["entry"] = new JsonArray(new JsonObject { ["changes"] = new JsonArray(new JsonObject { ["value"] = new JsonObject {
        ["metadata"] = new JsonObject { ["phone_number_id"] = number }, ["statuses"] = new JsonArray(new JsonObject { ["id"] = id, ["status"] = status, ["timestamp"] = at.ToUnixTimeSeconds().ToString() }) } }) }) }.ToJsonString();
    async Task<int> Deliver(string path, string body, params (string Name, string Value)[] headers)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/public/delivery/" + path) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        foreach (var (name, value) in headers) request.Headers.TryAddWithoutValidation(name, value);
        return (int)(await bare!.SendAsync(request)).StatusCode;
    }

    [Fact]
    public async Task WhatsAppSendsOnlyAnApprovedTemplateAndBelievesOnlySignedReports()
    {
        var meta = new Provider((_, _) => Provider.Json(new { messages = new[] { new { id = "wamid.ONE" } } }));
        using var server = Connected(whatsApp: meta);
        bare = server.CreateClient();
        var (owner, resident, _, property, _) = await House();
        var me = UserOf("resident@neststay.local");
        Database(db => db.Users.IgnoreQueryFilters().Where(u => u.Id == me).ExecuteUpdate(s => s.SetProperty(u => u.PhoneNumberConfirmed, true).SetProperty(u => u.PhoneNumber, "9000000001")));
        Assert.Equal(204, await Status("PUT", "communications/preferences", resident, new { whatsApp = true }));
        await Ok("POST", "communications/broadcast", owner, Notice(property, "Water is off.\nUse the tank.", ["WhatsApp"]));
        await Ok("POST", "communications/broadcast", owner, new { propertyId = property, template = "food", detail = "Dosa", channels = new[] { "WhatsApp" }, requestId = Guid.NewGuid() });
        await Dispatch(server);
        var call = Assert.Single(meta.Calls);
        Assert.Equal(("POST", "https://graph.facebook.com/v21.0/1002003004/messages", "Bearer " + MetaToken), (call.Method, call.Url, call.Auth));
        var json = JsonNode.Parse(call.Body)!;
        Assert.Equal(("919000000001", "template", "hostel_notice", "en"), (json["to"]!.ToString(), json["type"]!.ToString(), json["template"]!["name"]!.ToString(), json["template"]!["language"]!["code"]!.ToString()));
        var values = json["template"]!["components"]![0]!["parameters"]!.AsArray().Select(p => p!["text"]!.ToString()).ToArray();
        Assert.Equal(("Demo Resident", "Water is off. Use the tank."), (values[0], values[2]));
        NotificationDelivery Item() => Queue(me).Single(d => d.Template == "announcement");
        Assert.Equal(("Sent", "wamid.ONE"), (Item().Status, Item().ProviderId));
        // No template was approved for the menu, so it stays here and says so.
        Assert.Equal("Blocked", Queue(me).Single(d => d.Template == "food").Status);

        var now = DateTimeOffset.UtcNow;
        var delivered = MetaReport("wamid.ONE", "delivered", now);
        Assert.Equal(401, await Deliver("whatsapp", delivered));
        Assert.Equal(401, await Deliver("whatsapp", delivered, ("X-Hub-Signature-256", MetaSignature(delivered, "another secret"))));
        Assert.Equal(401, await Deliver("whatsapp", delivered.Replace("delivered", "read"), ("X-Hub-Signature-256", MetaSignature(delivered))));
        Assert.Equal("Sent", Item().Status);
        async Task<int> Signed(string body) => await Deliver("whatsapp", body, ("X-Hub-Signature-256", MetaSignature(body)));
        Assert.Equal(200, await Signed(MetaReport("wamid.ONE", "read", now, "999")));
        Assert.Equal(200, await Signed(MetaReport("wamid.UNKNOWN", "read", now)));
        Assert.Equal(200, await Signed(MetaReport("wamid.ONE", "read", now.AddHours(2))));
        Assert.Equal("Sent", Item().Status);
        Assert.Equal(200, await Signed(delivered));
        Assert.Equal("Delivered", Item().Status);
        Assert.Equal(200, await Signed(MetaReport("wamid.ONE", "read", now.AddSeconds(5))));
        // The first report again, as a replay, cannot take it back.
        Assert.Equal(200, await Signed(delivered));
        Assert.Equal("Read", Item().Status);
        Assert.Equal(400, await Signed("{\"entry\":[{}]}"));
        Assert.Equal(400, await Signed("not json"));

        string Ask(string token, string mode = "subscribe") => $"public/delivery/whatsapp?hub.mode={mode}&hub.verify_token={token}&hub.challenge=4217";
        Assert.Equal("4217", await (await Send("GET", Ask(VerifyToken), null)).Content.ReadAsStringAsync());
        Assert.Equal((403, 403), (await Status("GET", Ask("guess"), null), await Status("GET", Ask(VerifyToken, "other"), null)));
    }

    [Fact]
    public async Task ARegistrationLinkGoesByWhatsAppOnlyWithAgreementAndIsNotKept()
    {
        var meta = new Provider((_, _) => Provider.Json(new { messages = new[] { new { id = "wamid.LINK" } } }));
        using var server = Connected(whatsApp: meta);
        bare = server.CreateClient();
        var owner = await OwnerToken();
        var property = await NewProperty(owner);
        object Guest(bool agreed, string phone = "90000 13131") => new { propertyId = property, name = "Mina Roy", phone, days = 7, whatsAppConsent = agreed };
        Assert.False((bool)(await Ok("POST", "onboarding", owner, Guest(false)))["whatsAppSent"]!);
        Assert.False((bool)(await Ok("POST", "onboarding", owner, Guest(true, "123")))["whatsAppSent"]!);
        Assert.Empty(meta.Calls);
        var made = await Ok("POST", "onboarding", owner, Guest(true));
        Assert.True((bool)made["whatsAppSent"]!);
        var body = JsonNode.Parse(Assert.Single(meta.Calls).Body)!;
        Assert.Equal(("919000013131", "registration_link"), (body["to"]!.ToString(), body["template"]!["name"]!.ToString()));
        var link = body["template"]!["components"]![0]!["parameters"]![2]!["text"]!.ToString();
        Assert.Equal(made["link"]!.ToString(), link);
        Assert.Empty(Queue());
        // A provider that fails does not undo the invitation.
        meta.Answer = (_, _) => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        Assert.False((bool)(await Ok("POST", "onboarding", owner, Guest(true, "9000014141")))["whatsAppSent"]!);
        Assert.Equal(4, Database(db => db.Onboardings.IgnoreQueryFilters().Count(o => o.PropertyId == property)));
    }

    [Fact]
    public async Task EmailIsBrandedTrackedAndASecondChannelStepsInWhenItBounces()
    {
        var mail = new Provider();
        using var server = Connected(mail);
        bare = server.CreateClient();
        var (owner, _, _, property, _) = await House();
        var me = UserOf("resident@neststay.local");
        await Ok("PUT", "communications/templates/announcement", owner, new { subject = "Notice", body = "{detail}\n{link}", channels = new[] { "InApp", "Email" }, fallback = "InApp" });
        await Ok("POST", "communications/broadcast", owner, Notice(property, "<script>alert(1)</script> https://elsewhere.example", ["Email"]));
        // The second channel waits until the first has really failed.
        Assert.Equal(["Queued", "Standby"], Queue(me).Select(d => d.Status));
        await Dispatch(server); await Dispatch(server);
        var body = JsonNode.Parse(Assert.Single(mail.Calls).Body)!;
        var html = body["html"]!.ToString();
        Assert.Contains(">" + WebUtility.HtmlEncode(Database(db => db.Tenants.Single(t => t.Id == TenantOf(property)).Name)) + "</div>", html);
        Assert.DoesNotContain("<script>", html);
        Assert.DoesNotContain("href=\"https://elsewhere", html);
        Assert.Contains("href=\"https://portal.example.com\"", html);
        Assert.Contains("width=device-width", html);
        Assert.Equal(["Sent", "Standby"], Queue(me).Select(d => d.Status));

        string Event(string id, string type) => new JsonObject { ["type"] = "email." + type, ["created_at"] = DateTimeOffset.UtcNow.ToString("O"), ["data"] = new JsonObject { ["email_id"] = id } }.ToJsonString();
        (string, string)[] Headers(string text, DateTimeOffset at, string id = "msg_1") => [("svix-id", id), ("svix-timestamp", at.ToUnixTimeSeconds().ToString()),
            ("svix-signature", "v1,AAAA v1," + Convert.ToBase64String(HMACSHA256.HashData(Convert.FromBase64String(MailHook[6..]), Encoding.UTF8.GetBytes($"{id}.{at.ToUnixTimeSeconds()}.{text}"))))];
        var bounce = Event("mail_1", "bounced");
        Assert.Equal(401, await Deliver("email", bounce));
        Assert.Equal(401, await Deliver("email", bounce, Headers(bounce, DateTimeOffset.UtcNow.AddMinutes(-6))));
        Assert.Equal(401, await Deliver("email", bounce + " ", Headers(bounce, DateTimeOffset.UtcNow)));
        Assert.Equal(["Sent", "Standby"], Queue(me).Select(d => d.Status));
        Assert.Equal(200, await Deliver("email", bounce, Headers(bounce, DateTimeOffset.UtcNow)));
        Assert.Equal(["Bounced", "Queued"], Queue(me).Select(d => d.Status));
        await Dispatch(server);
        Assert.Equal(["Bounced", "Sent"], Queue(me).Select(d => d.Status));
        Assert.Equal(1, (int)(await Ok("GET", "automations/deliveries?page=1&status=Email%20problems", owner))["total"]!);
        var alert = (await Ok("GET", "notifications/summary", owner))["alerts"]!.AsArray().Single(a => a!["status"]?.ToString() == "Email problems")!;
        Assert.Equal("Communications", alert["page"]!.ToString());
    }

    [Fact]
    public async Task AnUnreachableProviderNeverUndoesAPayment()
    {
        var mail = new Provider((_, _) => throw new HttpRequestException("down"));
        using var server = Connected(mail);
        bare = server.CreateClient();
        var (owner, _, id, _, _) = await House();
        Assert.Equal(204, await Status("PUT", "automations/payment-receipts", owner, new { enabled = true, channels = new[] { "Email" }, recipients = "Residents" }));
        await Ok("POST", "billing/charges", owner, new { residentId = id, kind = "Service", description = "Deep clean", amount = 300, dueDate = today });
        var receipt = await Ok("POST", "receipts", owner, new { residentId = id, amount = 300, method = "Cash", receivedOn = today });
        Assert.Equal(204, await Status("POST", "automations/payment-receipts/run", owner));
        Assert.NotEmpty(mail.Calls);
        Assert.Equal("Failed", Queue().Single(d => d.Template == "receipt").Status);
        Assert.Equal(("Completed", 300m), Database(db => db.Receipts.IgnoreQueryFilters().OrderByDescending(r => r.Id).Select(r => new ValueTuple<string, decimal>(r.Status, r.Amount)).First()));
        Assert.Equal("Succeeded", Database(db => db.AutomationRuns.IgnoreQueryFilters().Single(r => r.Key == "payment-receipts").Status));
        mail.Answer = null;
        Assert.Equal(1, (int)(await Ok("POST", "automations/deliveries/retry", owner))["sent"]!);
        Assert.Equal("Sent", Queue().Single(d => d.Template == "receipt").Status);
    }

    [Fact]
    public async Task SettingsFromBeforeChannelsDoNotAnnounceOldReceiptsAgain()
    {
        var (owner, _, id, property, _) = await House();
        // As an earlier version left it: on for a month, with no channels and no starting date.
        var month = DateTimeOffset.UtcNow.AddDays(-30);
        Insert(new AutomationSetting { TenantId = TenantOf(property), Key = "payment-receipts", Enabled = true, OptionsJson = "{\"email\":true}", CreatedAt = month });
        async Task Pay() { await Ok("POST", "billing/charges", owner, new { residentId = id, kind = "Service", description = "Deep clean", amount = 300, dueDate = today }); await Ok("POST", "receipts", owner, new { residentId = id, amount = 300, method = "Cash", receivedOn = today }); }
        await Pay();
        Assert.Equal(204, await Status("PUT", "automations/payment-receipts", owner, new { enabled = true, channels = new[] { "InApp" }, recipients = "Residents" }));
        Assert.Equal(204, await Status("POST", "automations/payment-receipts/run", owner));
        Assert.DoesNotContain(Queue(), d => d.Template == "receipt");
        await Pay();
        // Saving again does not move the start, so nothing in between is lost.
        Assert.Equal(204, await Status("PUT", "automations/payment-receipts", owner, new { enabled = true, channels = new[] { "InApp", "Email" }, recipients = "Residents" }));
        NextWindow("payment-receipts");
        Assert.Equal(204, await Status("POST", "automations/payment-receipts/run", owner));
        Assert.Single(Queue(), d => d.Template == "receipt" && d.Channel == "InApp");
    }
}
