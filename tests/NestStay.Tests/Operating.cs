using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NestStay.Api.Common;
using NestStay.Api.Modules.Automation;
using NestStay.Domain;
using NestStay.Infrastructure;

public partial class Workflows
{
    [Fact]
    public async Task MaintenanceIsAssignedEscalatedResolvedAndReopened()
    {
        var owner = await OwnerToken();
        var (property, _, _, _) = await Tenancy(owner);
        var busy = await Staff(owner, "MaintenanceStaff", property);
        var free = await Staff(owner, "MaintenanceStaff", property);
        var elsewhere = await Staff(owner, "MaintenanceStaff");
        async Task<int> Raise(string subject, string priority) => (int)(await Ok("POST", "records/complaints", owner, new { propertyId = property, data = new { subject, priority, details = "x" } }))["id"]!;
        var first = await Raise("Tap", "High");
        // Only people who work at the property can be chosen.
        Assert.Equal(400, await Status("POST", $"maintenance/{first}/assign", owner, new { userId = elsewhere.Id }));
        Assert.DoesNotContain(elsewhere.Id, (await Ok("GET", $"maintenance/{first}/assignees", owner)).AsArray().Select(x => (int)x!["id"]!));
        var assigned = await Ok("POST", $"maintenance/{first}/assign", owner, new { userId = busy.Id });
        Assert.Equal("Assigned", assigned["status"]!.ToString());
        Assert.Equal(1, (int)(await Ok("GET", "staff-work", busy.Token))["assignedToMe"]!);

        // With the automation on, a new request goes to whoever has less open work.
        Assert.Equal(204, await Status("PUT", "automations/maintenance-assignment", owner, new { enabled = true }));
        var second = await Raise("Fan", "Low");
        Assert.Equal(free.Id, (int)(await Ok("GET", $"maintenance/{second}", owner))["assigneeUserId"]!);

        // Targets follow priority: four hours for High unless the owner changes it.
        double Hours(int record) => Database(db => db.MaintenanceTickets.IgnoreQueryFilters().Where(t => t.RecordId == record).Select(t => new { t.DueAt, t.CreatedAt }).ToList()).Select(t => (t.DueAt - t.CreatedAt).TotalHours).Single();
        Assert.Equal(4, Hours(first), 1);
        Assert.Equal(400, await Status("PUT", "automations/maintenance-escalation", owner, new { enabled = true, targets = new { high = 0, medium = 1, low = 1 } }));
        Assert.Equal(204, await Status("PUT", "automations/maintenance-escalation", owner, new { enabled = true, targets = new { high = 2, medium = 8, low = 30 } }));
        var third = await Raise("Gas", "High");
        Assert.Equal(2, Hours(third), 1);

        var late = DateTimeOffset.UtcNow.AddHours(-1);
        Database(db => db.MaintenanceTickets.IgnoreQueryFilters().Where(t => t.RecordId == third).ExecuteUpdate(s => s.SetProperty(t => t.DueAt, late)));
        Assert.Equal(204, await Status("POST", "automations/maintenance-escalation/run", owner));
        var detail = await Ok("GET", $"maintenance/{third}", owner);
        Assert.NotNull(detail["escalatedAt"]);
        Assert.Contains("Gas", (await Ok("GET", "notifications", owner))["items"]![0]!["body"]!.ToString());
        // The next window finds nothing new, so the owner is told once.
        Database(db => db.AutomationRuns.IgnoreQueryFilters().Where(r => r.Key == "maintenance-escalation").ExecuteUpdate(s => s.SetProperty(r => r.PeriodKey, "earlier")));
        Assert.Equal(204, await Status("POST", "automations/maintenance-escalation/run", owner));
        Assert.Equal("0 request(s) escalated", (await Ok("GET", "automations/runs?page=1", owner))["items"]![0]!["summary"]!.ToString());

        // The assigned worker resolves it with a note; the owner reopens it and it gets a fresh target.
        var worker = (int)detail["assigneeUserId"]! == busy.Id ? busy : free;
        await Ok("PATCH", $"records/complaints/{third}", worker.Token, new { status = "Resolved", note = "Replaced valve" });
        detail = await Ok("GET", $"maintenance/{third}", owner);
        Assert.Equal("Replaced valve", detail["resolutionNote"]!.ToString());
        Assert.NotNull(detail["resolvedAt"]);
        Assert.Equal(409, await Status("POST", $"maintenance/{third}/assign", owner, new { userId = busy.Id }));
        var reopened = await Ok("PATCH", $"records/complaints/{third}", owner, new { status = "Reopened" });
        Assert.Equal(["Assigned", "In progress", "Resolved"], reopened["allowedStatuses"]!.AsArray().Select(x => x!.ToString()));
        detail = await Ok("GET", $"maintenance/{third}", owner);
        Assert.Null(detail["resolvedAt"]);
        Assert.Null(detail["escalatedAt"]);
        Assert.Equal(1, (int)detail["reopenedCount"]!);
        Assert.Equal(["Opened", "Assigned automatically", "Escalated", "Resolved", "Reopened"], detail["events"]!.AsArray().Select(e => e!["kind"]!.ToString()));
    }

    [Fact]
    public async Task ServerOffersOnlyStatusesItAccepts()
    {
        var owner = await OwnerToken();
        var (property, room, resident, _) = await Tenancy(owner);
        foreach (var (module, spec) in NestStay.Api.Modules.Operations.RecordCatalog.Modules)
        {
            var data = spec.Fields.ToDictionary(f => f, f => f switch { "date" => today, "amount" or "quantity" or "previous" or "current" or "rate" or "salary" => "1", "priority" => "Low", "roomId" => room.ToString(), "bed" => "3", _ => "Test" });
            async Task<JsonNode> Create() => await Ok("POST", "records/" + module, owner, new { propertyId = property, residentId = module is "vacating" or "transfers" ? resident : (int?)null, data });
            foreach (var status in (await Create())["allowedStatuses"]!.AsArray().Select(x => x!.ToString()))
            {
                var fresh = await Create();
                var moved = await Ok("PATCH", $"records/{module}/{fresh["id"]}", owner, new { status });
                Assert.Equal(status, moved["status"]!.ToString());
                if (module == "transfers" && status == "Approved") await Ok("POST", $"residents/{resident}/transfer", owner, new { roomId = room, bed = 1, rent = 1000 });
            }
            var last = await Create();
            Assert.Equal(400, await Status("PATCH", $"records/{module}/{last["id"]}", owner, new { status = "Nonsense" }));
        }
        // A reading typed on the electricity screen, which used to be refused. The charge is calculated here, not trusted.
        var reading = await Ok("POST", "records/electricity", owner, new { propertyId = property, data = new { room = "1", roomId = room.ToString(), previous = "100", current = "136.5", rate = "8", date = today, units = "9999", amount = "1" } });
        Assert.Equal("36.5", reading["data"]!["units"]!.ToString());
        Assert.Equal(292m, decimal.Parse(reading["data"]!["amount"]!.ToString()));
    }

    [Theory]
    [InlineData("Local"), InlineData("Database"), S3Data]
    public async Task EveryKindOfFileSurvivesARoundTrip(string provider)
    {
        var s3 = Environment.GetEnvironmentVariable("NESTSTAY_TEST_S3");
        using var server = api.WithWebHostBuilder(b => b.UseSetting("Storage:Provider", provider).UseSetting("Storage:S3:ServiceUrl", s3 ?? "").UseSetting("Storage:S3:Bucket", "neststay").UseSetting("Storage:S3:AccessKey", "test").UseSetting("Storage:S3:SecretKey", "test"));
        bare = server.CreateClient();
        var owner = await OwnerToken();
        var world = await Populate(owner, "Heron");
        async Task<byte[]> Get(string path) => await (await Send("GET", path, owner)).Content.ReadAsByteArrayAsync();
        Assert.Equal(RoomPhoto, await Get($"maintenance/{world.Complaint}/photos/{world.Attachment}"));
        Assert.Equal(RoomPhoto, await Get($"property-photos/{world.Photo}"));
        Assert.Equal("%PDF-1.7\nx"u8.ToArray(), await Get($"resident-documents/{world.Document}/download"));
        var receipt = await Get($"payments/{world.Payment}/receipt");
        Assert.Equal(receipt, await Get($"payments/{world.Payment}/receipt"));
        var keys = Database(db => new[]
        {
            db.Attachments.IgnoreQueryFilters().Single(x => x.Id == world.Attachment).StorageKey, db.PropertyPhotos.IgnoreQueryFilters().Single(x => x.Id == world.Photo).StorageKey,
            db.ResidentDocuments.IgnoreQueryFilters().Single(x => x.Id == world.Document).StorageKey, db.Attachments.IgnoreQueryFilters().Single(x => x.OwnerType == "receipt" && x.OwnerId == world.Payment).StorageKey
        });
        var tenant = TenantOf(world.Property);
        if (provider == "Database") Assert.All(keys, Assert.Null);
        else Assert.All(keys, k => Assert.StartsWith($"tenant-{tenant}/", k));
        // A new process with the same storage still finds the files.
        using var restarted = api.WithWebHostBuilder(b => b.UseSetting("Storage:Provider", provider).UseSetting("Storage:S3:ServiceUrl", s3 ?? "").UseSetting("Storage:S3:Bucket", "neststay").UseSetting("Storage:S3:AccessKey", "test").UseSetting("Storage:S3:SecretKey", "test"));
        bare = restarted.CreateClient();
        Assert.Equal(RoomPhoto, await Get($"maintenance/{world.Complaint}/photos/{world.Attachment}"));
        Assert.Equal(204, await Status("DELETE", $"property-photos/{world.Photo}", owner));
        Assert.Equal(404, await Status("GET", $"property-photos/{world.Photo}", owner));
    }

    [Fact]
    public async Task UploadsThatAreNotWhatTheyClaimAreRefused()
    {
        var owner = await OwnerToken();
        var world = await Populate(owner, "Heron");
        byte[] script = "<script>alert(1)</script>"u8.ToArray(), exe = [0x4D, 0x5A, 0x90, 0x00];
        foreach (var (name, type, bytes) in new[] { ("a.jpg", "image/jpeg", script), ("a.png", "image/png", exe), ("a.svg", "image/svg+xml", script), ("a.html", "text/html", script), ("a.pdf", "application/pdf", "%PDF-1.7"u8.ToArray()), ("a.jpg", "image/jpeg", Array.Empty<byte>()) })
            Assert.Equal(400, await Status("POST", $"maintenance/{world.Complaint}/photos", owner, Upload(name, type, bytes)));
        Assert.True(await Status("POST", $"maintenance/{world.Complaint}/photos", owner, Upload("big.jpg", "image/jpeg", new byte[6 * 1024 * 1024])) is 400 or 413);
        foreach (var (type, bytes) in new[] { ("application/pdf", script), ("image/png", RoomPhoto), ("text/plain", script) })
            Assert.Equal(400, await Status("POST", $"resident-documents/resident/{world.Resident}", owner, Upload("a", type, bytes, ("documentType", "Identity"))));
        Assert.Equal(400, await Status("POST", $"resident-documents/resident/{world.Resident}", owner, Upload("a.pdf", "application/pdf", "%PDF-1.7"u8.ToArray(), ("documentType", "../../etc"))));
        for (var i = 1; i < 5; i++) Assert.Equal(201, await Status("POST", $"maintenance/{world.Complaint}/photos", owner, Upload("p.jpg", "image/jpeg", RoomPhoto)));
        Assert.Equal(409, await Status("POST", $"maintenance/{world.Complaint}/photos", owner, Upload("p.jpg", "image/jpeg", RoomPhoto)));
    }

    [Fact]
    public async Task ResidentPhotosAreStoredAsFilesAndOldEmbeddedOnesStillOpen()
    {
        var resident = await ResidentToken();
        var created = (int)(await Ok("POST", "resident/requests/complaints", resident, new { data = new { subject = "Leak", priority = "Medium", details = "x", category = "Plumbing", attachment = Convert.ToBase64String(RoomPhoto), attachmentType = "image/jpeg", attachmentName = "leak.jpg" } }))["id"]!;
        await Ok("POST", $"resident/complaints/{created}/photos", resident, Upload("two.jpg", "image/jpeg", RoomPhoto));
        var complaint = (await Ok("GET", "resident/dashboard", resident))["complaints"]!.AsArray().Single(c => (int)c!["id"]! == created)!;
        Assert.Equal(2, complaint["photos"]!.AsArray().Count);
        Assert.DoesNotContain("attachment", complaint["dataJson"]!.ToString());
        Assert.Equal(RoomPhoto, await (await Send("GET", $"resident/complaints/{created}/photos/{complaint["photos"]![0]!["id"]}", resident)).Content.ReadAsByteArrayAsync());
        // A record written before files had their own storage.
        var json = $$"""{"subject":"Old","priority":"Low","details":"x","attachment":"{{Convert.ToBase64String(RoomPhoto)}}","attachmentType":"image/jpeg","attachmentName":"old.jpg"}""";
        Database(db => db.Records.IgnoreQueryFilters().Where(r => r.Id == created).ExecuteUpdate(s => s.SetProperty(r => r.DataJson, json)));
        Assert.Equal(RoomPhoto, await (await Send("GET", $"resident/complaints/{created}/attachment", resident)).Content.ReadAsByteArrayAsync());
        var owner = await TokenFor("owner@neststay.local");
        var listed = (await Ok("GET", "records/complaints?page=1", owner))["items"]![0]!;
        Assert.True((bool)listed["hasEmbeddedAttachment"]!);
        Assert.True(listed.ToJsonString().Length < 2000);
        // A departure asked for by a resident is dated when they leave, not when they asked.
        await Ok("POST", "resident/requests/vacating", resident, new { data = new { date = Day(30), details = "Moving" } });
        Assert.Equal(Day(30).ToString("yyyy-MM-dd"), (await Ok("GET", "records/vacating", owner))[0]!["recordDate"]!.ToString());
        Assert.Equal(409, await Status("POST", "resident/requests/vacating", resident, new { data = new { date = Day(31), details = "Again" } }));
    }

    [Fact]
    public async Task AllAutomationsRunOncePerWindowWithOwnerPreferences()
    {
        // This asks far more in a minute than a person could.
        using var server = Host(settings: ("RateLimits:Integrations", "5000"));
        bare = server.CreateClient();
        var owner = await OwnerToken();
        var (_, _, resident, invoice) = await Tenancy(owner);
        await Ok("PATCH", $"admin/residents/{resident}", owner, new { name = "Asha", phone = "9", email = "asha@example.test" });
        var past = Day(-10);
        Database(db => db.Invoices.IgnoreQueryFilters().Where(i => i.Id == invoice).ExecuteUpdate(s => s.SetProperty(i => i.DueDate, past).SetProperty(i => i.Month, "2025-01").SetProperty(i => i.PeriodKey, "rent:2025-01").SetProperty(i => i.PeriodStart, (DateOnly?)null).SetProperty(i => i.PeriodEnd, (DateOnly?)null)));
        var expected = new Dictionary<string, string>
        {
            ["rent-invoices"] = "1 invoice(s) created", ["payment-reminders"] = "1 overdue invoice(s), 1 email(s) queued", ["daily-summary"] = "Summary posted", ["vacancy-alert"] = "3 vacant bed(s)",
            ["maintenance-assignment"] = "0 request(s) assigned", ["maintenance-escalation"] = "0 request(s) escalated", ["booking-follow-ups"] = "0 follow-up(s) due", ["check-in-reminders"] = "0 check-in(s) in 3 days", ["onboarding-alerts"] = "0 registration(s) open",
            ["document-alerts"] = "0 document(s) waiting", ["checkout-reminders"] = "0 check-out(s) in 7 days", ["vacancy-forecast"] = "0 confirmed vacancy(ies) in 30 days", ["waitlist-matches"] = "0 new match(es), 0 email(s) queued",
            ["late-fees"] = "0 late fee(s) added", ["payment-due-soon"] = "Nothing due in 3 days", ["payment-receipts"] = "0 receipt email(s) queued", ["electricity-reminders"] = "0 meter(s) to read, INR 0.00 to bill", ["refund-alerts"] = "0 to approve, 0 to pay",
            ["collection-summary"] = $"INR 0.00 on {Day(-1):yyyy-MM-dd}", ["monthly-finance"] = $"{new DateOnly(Day(0).Year, Day(0).Month, 1).AddDays(-1):MMMM yyyy} reported", ["monthly-analytics"] = "Sent", ["failed-payments"] = "0 payment(s) to check",
            ["service-schedules"] = "0 task(s) created, 0 overdue", ["housekeeping-tasks"] = "0 task(s) created, 0 missed", ["complaint-closing"] = "0 complaint(s) closed", ["meal-reminders"] = "0 resident(s) reminded", ["kitchen-summary"] = "0 kitchen(s) planned", ["laundry-reminders"] = "0 request(s) to return",
            ["low-stock"] = "0 item(s) low", ["stock-expiry"] = "0 item(s) expiring", ["warranty-expiry"] = "0 asset(s)", ["amc-expiry"] = "0 asset(s)", ["visitor-overstay"] = "0 pass(es) expired, 0 overstaying", ["task-reminders"] = "0 person(s) reminded", ["operations-summary"] = "Summary posted",
            ["weekly-summary"] = "1 notification(s) queued", ["monthly-summary"] = "1 notification(s) queued", ["agreement-expiry"] = "0 notification(s) queued", ["registration-notices"] = "0 notification(s) queued", ["booking-confirmations"] = "0 notification(s) queued",
            ["invoice-notices"] = "0 notification(s) queued", ["failed-payment-notices"] = "0 notification(s) queued", ["maintenance-notices"] = "0 notification(s) queued", ["transfer-notices"] = "0 notification(s) queued", ["notice-notifications"] = "0 notification(s) queued", ["settlement-notices"] = "0 notification(s) queued"
        };
        // Part of how the product works, so they cannot be switched off.
        string[] always = ["reservation-expiry", "scheduled-moves", "recurring-expenses"];
        Assert.Equal(expected.Keys.Concat(always).Order(), (await Ok("GET", "automations", owner))["automations"]!.AsArray().Select(a => a!["key"]!.ToString()).Order());
        Assert.All((await Ok("GET", "automations", owner))["automations"]!.AsArray(), a => Assert.Equal(always.Contains(a!["key"]!.ToString()), (bool)a["enabled"]!));
        foreach (var key in always) Assert.Equal((409, 204), (await Status("PUT", $"automations/{key}", owner, new { enabled = false }), await Status("POST", $"automations/{key}/run", owner)));
        foreach (var (key, summary) in expected)
        {
            Assert.Equal(409, await Status("POST", $"automations/{key}/run", owner));
            Assert.Equal(204, await Status("PUT", $"automations/{key}", owner, new { enabled = true, dueDay = 28, runHour = 9, email = true }));
            await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Send("POST", $"automations/{key}/run", owner)));
            var runs = (await Ok("GET", $"automations/runs?page=1&search={key}", owner))["items"]!.AsArray();
            // The frequent ones may cross a quarter hour while this test runs.
            Assert.InRange(runs.Count, 1, key.StartsWith("maintenance") || key is "service-schedules" or "housekeeping-tasks" or "visitor-overstay" || EventNotices.IsEvent(key) ? 2 : 1);
            Assert.Equal(("Succeeded", 1, summary), (runs[^1]!["status"]!.ToString(), (int)runs[^1]!["attempts"]!, runs[^1]!["summary"]!.ToString()));
        }
        Assert.Equal(9, (int)(await Ok("GET", "automations", owner))["automations"]!.AsArray().First(a => a!["key"]!.ToString() == "daily-summary")!["runHour"]!);
        // Without a mail provider nothing leaves, and the queue says why.
        var queue = (await Ok("GET", "automations/deliveries?page=1", owner))["items"]!.AsArray();
        // The overdue reminder, and the summaries sent to the owner: today, yesterday's collections, last month, last month's analysis and operations.
        Assert.Equal(6, queue.Count(d => d!["channel"]!.ToString() == "Email"));
        // The weekly and monthly summaries are read in the app, which needs no provider.
        Assert.Equal(["Sent", "Sent"], queue.Where(d => d!["channel"]!.ToString() == "InApp").Select(d => d!["status"]!.ToString()));
        Assert.All(queue.Where(d => d!["channel"]!.ToString() == "Email"), d => Assert.Equal(("Blocked", 0), (d!["status"]!.ToString(), (int)d["attempts"]!)));
        Assert.Contains("3 beds can be allocated", (await Ok("GET", "notifications", owner)).ToJsonString());
    }

    [Fact]
    public void AutomationWindowsAndRetryDelaysFollowTheSchedule()
    {
        var time = new DateTime(2026, 3, 9, 14, 38, 0);
        Assert.Equal(("2026-03", "2026-03-09", "2026-03-09T14:30"), (AutomationService.Period(Cadence.Monthly, time), AutomationService.Period(Cadence.Daily, time), AutomationService.Period(Cadence.Frequent, time)));
        var daily = AutomationService.Definitions.Single(d => d.Key == "daily-summary");
        Assert.False(AutomationService.IsDue(daily, new AutomationSetting { RunHour = 15 }, time));
        Assert.True(AutomationService.IsDue(daily, new AutomationSetting { RunHour = 14 }, time));
        Assert.True(AutomationService.IsDue(AutomationService.Definitions.Single(d => d.Cadence == Cadence.Frequent && d.Key.EndsWith("escalation")), new AutomationSetting { RunHour = 23 }, time));
        Assert.Equal([5, 10, 20], new[] { 1, 2, 3 }.Select(a => AutomationService.Backoff(a).TotalMinutes));
    }

    [Fact]
    public async Task QueuedMessagesRetryAndAreDeliveredOnce()
    {
        var gateway = new FakeGateway(HttpStatusCode.ServiceUnavailable);
        var mailbox = new TestMailbox();
        HttpMessageHandler current = gateway;
        using var server = api.WithWebHostBuilder(b => b.UseSetting("Mail:ApiKey", "fake").UseSetting("Mail:From", "test@example.com").UseSetting("Cors:AllowedOrigin", "https://portal.example.com")
            .ConfigureServices(s => s.AddHttpClient("mail").ConfigurePrimaryHttpMessageHandler(() => new Relay(() => current))));
        bare = server.CreateClient();
        var owner = await OwnerToken();
        await Tenancy(owner);
        Assert.Equal(204, await Status("PUT", "automations/daily-summary", owner, new { enabled = true, email = true }));
        Assert.Equal(204, await Status("POST", "automations/daily-summary/run", owner));
        async Task<JsonNode> Message() => (await Ok("GET", "automations/deliveries?page=1", owner))["items"]![0]!;
        Assert.Equal(("Failed", 1), ((await Message())["status"]!.ToString(), (int)(await Message())["attempts"]!));
        async Task Pass()
        {
            var due = DateTimeOffset.UtcNow.AddMinutes(-1);
            Database(db => db.NotificationDeliveries.IgnoreQueryFilters().Where(d => d.Status == "Failed").ExecuteUpdate(s => s.SetProperty(d => d.NextAttemptAt, due)));
            using var scope = server.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<DeliveryService>().DispatchDue(default);
        }
        // Not due yet, so an immediate pass leaves it alone.
        using (var scope = server.Services.CreateScope()) await scope.ServiceProvider.GetRequiredService<DeliveryService>().DispatchDue(default);
        Assert.Single(gateway.Calls);
        for (var i = 0; i < 8; i++) await Pass();
        Assert.Equal(DeliveryService.MaxAttempts, gateway.Calls.Count); // gives up
        current = mailbox;
        Assert.Equal(1, (int)(await Ok("POST", "automations/deliveries/retry", owner))["sent"]!);
        await Pass();
        await Task.WhenAll(Pass(), Pass());
        Assert.Single(mailbox.Texts);
        Assert.Contains("Occupied beds: 1 of 4", mailbox.Text);
        Assert.Equal("Sent", (await Message())["status"]!.ToString());
    }

    sealed class Relay(Func<HttpMessageHandler> target) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => new HttpMessageInvoker(target(), false).SendAsync(request, cancellationToken);
    }

    [Fact]
    public async Task ThePublicPageShowsOnlyFreeBedsAndFeedsBookings()
    {
        var owner = await TokenFor("owner@neststay.local");
        var page = await Ok("GET", "public/properties/neststay-demo", "");
        int Free(JsonNode p) => p["properties"]![0]!["rooms"]!.AsArray().Sum(r => (int)r!["available"]!);
        var before = Free(page);
        await Ok("PUT", "rooms/2/beds/1", owner, new { status = "Maintenance", note = "", previousStatus = "Available", previousNote = "" });
        Assert.Equal(before - 1, Free(await Ok("GET", "public/properties/neststay-demo", "")));
        Assert.DoesNotContain("Demo Resident", page.ToJsonString());
        var property = (int)page["properties"]![0]!["id"]!;
        Assert.Equal(400, await Status("POST", "public/properties/neststay-demo/enquiries", null, new { name = "Ila", phone = "9", propertyId = property + 999 }));
        Assert.Equal(400, await Status("POST", "public/properties/neststay-demo/enquiries", null, new { name = "Ila", phone = "9", propertyId = property, expectedJoiningDate = "2020-01-01" }));
        await Ok("POST", "public/properties/neststay-demo/enquiries", "", new { name = "Ila", phone = "9", propertyId = property, sharing = "Single", expectedJoiningDate = Day(4), seconds = 12 });
        // A form filled in by a program: too fast, or with the field that people never see.
        Assert.Equal(400, await Status("POST", "public/properties/neststay-demo/enquiries", null, new { name = "Bot", phone = "9", propertyId = property, seconds = 0 }));
        await Ok("POST", "public/properties/neststay-demo/enquiries", "", new { name = "Bot", phone = "9", propertyId = property, seconds = 12, website = "https://spam.example.test" });
        Assert.DoesNotContain("Bot", (await Ok("GET", "records/bookings?page=1&status=New", owner)).ToJsonString());
        Assert.DoesNotContain("\"number\"", page.ToJsonString());
        Assert.Equal("Ila", (await Ok("GET", "records/bookings?page=1&status=New", owner))["items"]![0]!["data"]!["name"]!.ToString());
        Assert.Equal(404, await Status("GET", "public/properties/platform", null));
    }

    // The last released schema, with data in it, brought up to date.
    [Fact]
    public async Task UpgradingAReleasedDatabaseKeepsItsData()
    {
        using var scope = api.Services.CreateScope();
        var source = scope.ServiceProvider.GetRequiredService<NestStayDbContext>();
        var name = "neststay_release_" + Guid.NewGuid().ToString("N");
        var options = new DbContextOptionsBuilder<NestStayDbContext>();
        if (source.Database.IsNpgsql()) options.UseNpgsql(new Npgsql.NpgsqlConnectionStringBuilder(source.Database.GetConnectionString()) { Database = name }.ConnectionString, n => n.MigrationsAssembly("NestStay.PostgresMigrations"));
        else options.UseSqlServer(new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(source.Database.GetConnectionString()) { InitialCatalog = name }.ConnectionString);
        await using var db = new NestStayDbContext(options.Options, scope.ServiceProvider.GetRequiredService<NestStay.Application.ITenantContext>());
        try
        {
            await db.Database.MigrateAsync("PerformanceIndexes");
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "Tenants" ("Name", "Slug") VALUES ('Live', 'live');
                INSERT INTO "Properties" ("Name", "Location", "Gender", "TenantId", "IsArchived") VALUES ('Court', 'City', 'Men', 1, {false});
                INSERT INTO "Rooms" ("Number", "Floor", "PropertyId", "Capacity", "Rent", "IsAc", "TenantId", "IsArchived", "Position", "Amenities") VALUES ('101', 1, 1, 3, 9000, {true}, 1, {false}, 0, '');
                INSERT INTO "Residents" ("Name", "Phone", "RoomId", "Bed", "JoinedOn", "Rent", "Deposit", "Status", "Organization", "EmergencyContact", "Damage", "ApplyRent", "Refund", "TenantId")
                    VALUES ('Current resident', '9000000000', 1, 2, '2025-01-01', 9000, 15000, 'Active', '', '', 0, 0, 0, 1);
                INSERT INTO "Invoices" ("ResidentId", "Month", "DueDate", "Amount", "TenantId") VALUES (1, '2025-01', '2025-01-05', 9000, 1);
                INSERT INTO "Payments" ("InvoiceId", "Amount", "Method", "PaidOn", "Reference", "TenantId") VALUES (1, 4000, 'UPI', '2025-01-05', 'UTR1', 1);
                INSERT INTO "Payments" ("InvoiceId", "Amount", "Method", "PaidOn", "Reference", "TenantId") VALUES (1, 1000, 'UPI', '2025-01-06', '', 1);
                INSERT INTO "Records" ("Module", "DataJson", "Status", "RecordDate", "TenantId") VALUES ('complaints', {"{\"subject\":\"Leaking TAP\",\"priority\":\"High\",\"attachment\":\"QUJD\",\"attachmentType\":\"image/jpeg\",\"none\":null}"}, 'Open', '2025-01-01', 1);
                INSERT INTO "Records" ("Module", "DataJson", "Status", "RecordDate", "TenantId") VALUES ('menu', {"{}"}, 'Draft', '2025-01-01', 1);
                INSERT INTO "Residents" ("Name", "Phone", "RoomId", "Bed", "JoinedOn", "Rent", "Deposit", "Status", "Organization", "EmergencyContact", "Damage", "ApplyRent", "Refund", "TenantId", "CheckoutDate")
                    VALUES ('Past resident', '9000000001', 1, 2, '2024-01-01', 8000, 0, 'Checked out', '', '', 0, 0, 0, 1, '2024-06-30');
                INSERT INTO "Records" ("Module", "ResidentId", "PropertyId", "DataJson", "Status", "RecordDate", "TenantId") VALUES ('vacating', 1, 1, {"{}"}, 'Approved', '2030-03-04', 1);
                INSERT INTO "Payments" ("InvoiceId", "Amount", "Method", "PaidOn", "Reference", "TenantId") VALUES (1, 500, 'Deposit', '2025-01-07', '', 1);
                INSERT INTO "Ledger" ("ResidentId", "Kind", "Amount", "TenantId") VALUES (1, 'Collection', 15000, 1);
                INSERT INTO "Records" ("Module", "DataJson", "Status", "RecordDate", "TenantId") VALUES ('expenses', {"{\"category\":\"Food\",\"subject\":\"Rice\",\"amount\":\"1200.50\",\"date\":\"2025-01-09\"}"}, 'Recorded', '2025-01-09', 1);
                INSERT INTO "Records" ("Module", "DataJson", "Status", "RecordDate", "TenantId") VALUES ('expenses', 'not json', 'Recorded', '2025-01-09', 1);
                INSERT INTO "ResidentDocuments" ("ResidentId", "DocumentType", "FileName", "ContentType", "SizeBytes", "Content", "Status", "VerificationNotes", "IsCurrent", "TenantId")
                    VALUES (1, 'Identity', 'id.pdf', 'application/pdf', 3, {new byte[] { 1, 2, 3 }}, 'Verified', '', {true}, 1);
                """);
            await db.Database.MigrateAsync();
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
            // Every model change has a migration for this provider.
            Assert.False(db.Database.HasPendingModelChanges());
            var resident = await db.Residents.IgnoreQueryFilters().SingleAsync(r => r.Status == "Active");
            Assert.Equal((2, 15000m, "Active"), (resident.Bed!.Value, resident.Deposit, resident.Status));
            // Everyone who has had a bed gets a history row, and an approved notice sets the expected departure.
            Assert.Equal([(2, new DateOnly(2024, 6, 30), 8000m), (1, null, 9000m)], (await db.Occupancies.IgnoreQueryFilters().OrderBy(o => o.FromDate).ToListAsync()).Select(o => (o.ResidentId, o.ToDate, o.Rent)));
            Assert.Equal(new DateOnly(2030, 3, 4), resident.ExpectedVacating);
            Assert.Equal((30, "[]", false), await db.Properties.IgnoreQueryFilters().Select(p => new ValueTuple<int, string, bool>(p.NoticeDays, p.FaqJson, p.IsPublished)).SingleAsync());
            // Two payments without keys must not collide on the new unique index.
            Assert.Equal(5500m, await db.Payments.IgnoreQueryFilters().SumAsync(p => p.Amount));
            // Finance: one line for each invoice, one receipt for each payment of real money, one book entry for each readable expense.
            var invoice = await db.Invoices.IgnoreQueryFilters().Include(i => i.Lines).SingleAsync();
            Assert.Equal(("Rent", "rent:2025-01", 9000m, "Rent for 2025-01"), (invoice.Kind, invoice.PeriodKey, invoice.Lines.Single().Amount, invoice.Lines.Single().Description));
            Assert.Equal([(4000m, "UTR1", 1), (1000m, "", 1)], (await db.Receipts.IgnoreQueryFilters().OrderBy(r => r.Id).ToListAsync()).Select(r => (r.Amount, r.Reference, r.ResidentId)));
            Assert.Equal([true, true, false], (await db.Payments.IgnoreQueryFilters().OrderBy(p => p.Id).ToListAsync()).Select(p => p.ReceiptId != null));
            Assert.Equal(("Expense", "Food", 1200.50m), await db.BookEntries.IgnoreQueryFilters().Select(e => new ValueTuple<string, string, decimal>(e.Direction, e.Category, e.Amount)).SingleAsync());
            Assert.NotNull((await db.Ledger.IgnoreQueryFilters().SingleAsync()).OccurredOn);
            Assert.Equal(["leaking tap high", "", ""], (await db.Records.IgnoreQueryFilters().Where(r => r.Module != "expenses").OrderBy(r => r.Id).ToListAsync()).Select(r => r.SearchText));
            var document = await db.ResidentDocuments.IgnoreQueryFilters().SingleAsync();
            Assert.Equal((null, 3), (document.StorageKey, document.Content.Length));
            // The bed safeguard survived the column changes.
            db.Residents.Add(new Resident { TenantId = 1, Name = "Second", Phone = "9", RoomId = 1, Bed = 2, JoinedOn = new DateOnly(2025, 1, 1), Status = "Active" });
            Assert.True(DatabaseErrors.IsConflict(await Assert.ThrowsAnyAsync<DbUpdateException>(() => db.SaveChangesAsync())));
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }
}

/// <summary>The S3 case. Without a stand-in server it is reported as skipped, never as passed.</summary>
public sealed class S3DataAttribute : Xunit.Sdk.DataAttribute
{
    public S3DataAttribute() { if (Environment.GetEnvironmentVariable("NESTSTAY_TEST_S3") == null) Skip = "Set NESTSTAY_TEST_S3 to run this. See docs/TESTING.md."; }
    public override IEnumerable<object[]> GetData(System.Reflection.MethodInfo testMethod) => [["S3"]];
}
