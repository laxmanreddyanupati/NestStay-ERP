using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NestStay.Api.Modules.Agreements;
using NestStay.Domain;
using NestStay.Infrastructure;

// Integrations, private files, summaries, agreements, identity checks and web push.
public partial class Workflows
{
    WebApplicationFactory<Program> Stored(string root, params (string Key, string Value)[] settings) => Host(settings: [("Storage:Provider", "Local"), ("Storage:LocalRoot", root), .. settings]);
    static string NewFolder() => Directory.CreateTempSubdirectory("neststay-phase5-").FullName;
    static MultipartFormDataContent Identity(byte[]? bytes = null) => Upload("id.pdf", "application/pdf", bytes ?? "%PDF-1.7\nx"u8.ToArray(), ("documentType", "Identity"));

    [Fact]
    public async Task IntegrationsReportTheirStateAndNeverTheirKeys()
    {
        var mail = new Provider((r, _) => Provider.Json(new { data = Array.Empty<object>() }, r.Method == HttpMethod.Get ? HttpStatusCode.OK : HttpStatusCode.BadRequest));
        var meta = new Provider((_, _) => new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("token " + MetaToken + " is not valid") });
        using var server = Connected(mail, meta, ("Integrations:Email:Sandbox", "true"));
        bare = server.CreateClient();
        var (owner, other) = (await OwnerToken(), await OwnerToken());
        var property = await NewProperty(owner);
        var manager = await Staff(owner, "Manager", property);
        async Task<JsonNode> Row(string token, string key) => (await Ok("GET", "integrations", token)).AsArray().Single(r => r!["key"]!.ToString() == key)!;
        var list = (await Ok("GET", "integrations", owner)).AsArray();
        Assert.Equal(["Email", "WhatsApp", "SMS", "Push", "Payments", "Storage", "Identity", "Signature"], list.Select(r => r!["key"]!.ToString()));
        Assert.Equal(("Sandbox", "Production", "Not tested yet"), ((await Row(owner, "Email"))["mode"]!.ToString(), (await Row(owner, "WhatsApp"))["mode"]!.ToString(), (await Row(owner, "Email"))["connectivity"]!.ToString()));
        // The development sign-in code sender is never shown as a working SMS service.
        foreach (var key in new[] { "SMS", "Push", "Payments", "Identity", "Signature" }) Assert.False((bool)(await Row(owner, key))["configured"]!, key);

        Assert.True((bool)(await Ok("POST", "integrations/Email/test", owner))["ok"]!);
        var refused = await Ok("POST", "integrations/WhatsApp/test", owner);
        Assert.False((bool)refused["ok"]!);
        Assert.All(mail.Calls.Concat(meta.Calls), c => Assert.Equal(("GET", ""), (c.Method, c.Body)));
        Assert.Equal(("Answered the last test", "Did not answer the last test", "Not tested yet"), ((await Row(owner, "Email"))["connectivity"]!.ToString(), (await Row(owner, "WhatsApp"))["connectivity"]!.ToString(), (await Row(other, "WhatsApp"))["connectivity"]!.ToString()));
        Assert.Equal((409, 404), (await Status("POST", "integrations/SMS/test", owner), await Status("POST", "integrations/Nothing/test", owner)));
        Assert.Equal(new[] { 200, 200, 429 }, new[] { await Status("POST", "integrations/Email/test", owner), await Status("POST", "integrations/Email/test", owner), await Status("POST", "integrations/Email/test", owner) });
        Assert.Equal(200, await Status("POST", "integrations/Email/test", other));
        Assert.Equal((403, 403, 403), (await Status("GET", "integrations", manager.Token), await Status("POST", "integrations/Email/test", manager.Token), await Status("GET", "integrations/storage", manager.Token)));

        var everything = (await Ok("GET", "integrations", owner)).ToJsonString() + refused.ToJsonString() + (await Ok("GET", "admin/audit?page=1&pageSize=50", owner)).ToJsonString();
        foreach (var secret in new[] { MetaToken, MetaSecret, VerifyToken, MailKey, MailHook, "1002003004", "test@example.com" }) Assert.DoesNotContain(secret, everything);
    }

    // Everything the application writes to its log.
    sealed class Journal : ILoggerProvider, ILogger
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Lines { get; } = new();
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull { Lines.Enqueue(state.ToString() ?? ""); return null; }
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Lines.Enqueue(formatter(state, exception) + exception);
        public void Dispose() { }
    }

    [Fact]
    public async Task CodesKeysAndMessageTextStayOutOfTheLog()
    {
        var journal = new Journal();
        var sms = new FakeGateway(HttpStatusCode.InternalServerError);
        var mail = new Provider((_, _) => new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("refused " + MailKey) });
        using var server = api.WithWebHostBuilder(b => b.UseSetting("Otp:Provider", "Twilio").UseSetting("Otp:Twilio:Approved", "true").UseSetting("Otp:Twilio:AccountSid", "AC123").UseSetting("Otp:Twilio:AuthToken", "twilio-token-for-tests").UseSetting("Otp:Twilio:From", "+15550001111")
            .UseSetting("Mail:ApiKey", MailKey).UseSetting("Mail:From", "test@example.com").UseSetting("Cors:AllowedOrigin", "https://portal.example.com").UseSetting("Logging:LogLevel:Default", "Information")
            .ConfigureServices(s => { s.AddSingleton<ILoggerProvider>(journal); s.AddHttpClient("sms").ConfigurePrimaryHttpMessageHandler(() => sms); s.AddHttpClient("mail").ConfigurePrimaryHttpMessageHandler(() => mail); }));
        bare = server.CreateClient();
        var (owner, _, _, property, _) = await House();
        await Ok("POST", "auth/otp/request", "", new { phone = "9000000001" });
        await Ok("POST", "auth/forgot-password", "", new { email = "owner@neststay.local" });
        await Ok("POST", "communications/broadcast", owner, Notice(property, "A very private sentence", ["Email"]));
        await Dispatch(server);
        await Until(() => mail.Calls.Count >= 2 && sms.Calls.Count >= 1, "messages were attempted");
        var code = System.Text.RegularExpressions.Regex.Match(sms.Calls.First().Body, @"code is (\d{6})").Groups[1].Value;
        var link = System.Text.RegularExpressions.Regex.Match(string.Join("\n", mail.Calls.Select(c => JsonNode.Parse(c.Body)!["text"]!.ToString())), @"#reset=([^&\s]+)").Groups[1].Value;
        Assert.Equal((6, true), (code.Length, link.Length > 20));
        var log = string.Join("\n", journal.Lines);
        Assert.Contains("delivery failed", log);
        var password = new Npgsql.NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("NESTSTAY_TEST_CONNECTION") ?? "Password=localtest").Password!;
        foreach (var secret in new[] { code, link, MailKey, "twilio-token-for-tests", "A very private sentence", "NestStay@123", "Password=" + password, owner }) Assert.DoesNotContain(secret, log);
    }

    [Fact]
    public async Task AnUnexpectedErrorIsLoggedByPlaceAndNotByMessage()
    {
        var journal = new Journal();
        using var server = api.WithWebHostBuilder(b => b.ConfigureServices(s => s.AddSingleton<ILoggerProvider>(journal)));
        using var scope = server.Services.CreateScope();
        var handler = ActivatorUtilities.CreateInstance<NestStay.Api.Common.ErrorHandler>(scope.ServiceProvider);
        static void Break() => throw new InvalidOperationException("Asha Rao 9000000001");
        var context = new Microsoft.AspNetCore.Http.DefaultHttpContext { RequestServices = scope.ServiceProvider };
        context.Request.Method = "POST";
        try { Break(); } catch (Exception error) { await handler.TryHandleAsync(context, error, default); }
        var line = Assert.Single(journal.Lines, l => l.Contains("Unhandled"));
        Assert.Contains("InvalidOperationException", line);
        Assert.Contains(nameof(AnUnexpectedErrorIsLoggedByPlaceAndNotByMessage), line);
        Assert.DoesNotContain("Asha", line);
        Assert.Equal(500, context.Response.StatusCode);
    }

    [Fact]
    public async Task APrivateLinkOpensOneDocumentForAMoment()
    {
        var folder = NewFolder();
        using var server = Stored(folder);
        bare = server.CreateClient();
        var (owner, resident, id, _, _) = await House();
        var other = await OwnerToken();
        var document = (int)(await Ok("POST", $"resident-documents/resident/{id}", resident, Identity()))["id"]!;
        Assert.Equal((404, 401), (await Status("POST", $"resident-documents/{document}/link", other), await Status("POST", $"resident-documents/{document}/link", null)));
        var stranger = await Tenancy(owner);
        var theirs = (int)(await Ok("POST", $"resident-documents/resident/{stranger.Resident}", owner, Identity()))["id"]!;
        Assert.True(await Status("POST", $"resident-documents/{theirs}/link", resident) is 403 or 404);

        var url = (await Ok("POST", $"resident-documents/{document}/link", resident))["url"]!.ToString()["/api/".Length..];
        var opened = await Send("GET", url, null);
        Assert.Equal("%PDF-1.7\nx"u8.ToArray(), await opened.Content.ReadAsByteArrayAsync());
        Assert.Contains("no-store", opened.Headers.CacheControl!.ToString());
        Assert.Equal(("no-referrer", "application/pdf", "inline"), (opened.Headers.GetValues("Referrer-Policy").Single(), opened.Content.Headers.ContentType!.MediaType!, opened.Content.Headers.ContentDisposition!.DispositionType));
        Assert.Contains("default-src 'none'", opened.Headers.GetValues("Content-Security-Policy").Single());
        foreach (var bad in new[] { url[..^3] + "AAA", "public/files/" + new string('A', 120), "public/files/" + new string('A', 2000), "public/files/x" }) Assert.Equal(404, await Status("GET", bad, null));

        // The same kind of ticket, already past its time.
        var (user, tenant) = (UserOf("resident@neststay.local"), Database(db => db.Residents.IgnoreQueryFilters().Single(r => r.Id == id).TenantId));
        string Ticket(int workspace, DateTimeOffset until) => "public/files/" + WebEncoders.Base64UrlEncode(server.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("file-link-v1")
            .Protect(JsonSerializer.SerializeToUtf8Bytes(new { Tenant = workspace, Document = document, User = user, Until = until.ToUnixTimeSeconds() })));
        Assert.Equal((200, 404, 404), (await Status("GET", Ticket(tenant, DateTimeOffset.UtcNow.AddMinutes(1)), null), await Status("GET", Ticket(tenant, DateTimeOffset.UtcNow.AddSeconds(-2)), null), await Status("GET", Ticket(tenant + 1, DateTimeOffset.UtcNow.AddMinutes(1)), null)));
        // Ending every sign-in ends the links as well.
        var now = DateTimeOffset.UtcNow;
        Database(db => db.RefreshTokens.IgnoreQueryFilters().Where(t => t.UserId == user).ExecuteUpdate(s => s.SetProperty(t => t.RevokedAt, now)));
        Assert.Equal(404, await Status("GET", url, null));
        Directory.Delete(folder, true);
    }

    [Theory, S3Data]
    public async Task ABucketSignsItsOwnShortLinks(string provider)
    {
        using var server = Host(settings: [("Storage:Provider", provider), ("Storage:S3:ServiceUrl", Environment.GetEnvironmentVariable("NESTSTAY_TEST_S3")!), ("Storage:S3:Bucket", "neststay"), ("Storage:S3:AccessKey", "test"), ("Storage:S3:SecretKey", "test-secret-value")]);
        bare = server.CreateClient();
        var owner = await OwnerToken();
        var world = await Populate(owner, "Kestrel");
        var url = (await Ok("POST", $"resident-documents/{world.Document}/link", owner))["url"]!.ToString();
        Assert.StartsWith(Environment.GetEnvironmentVariable("NESTSTAY_TEST_S3")!, url);
        Assert.Contains($"/tenant-{TenantOf(world.Property)}/documents/", url);
        Assert.Equal("120", QueryHelpers.ParseQuery(new Uri(url).Query)["X-Amz-Expires"].ToString());
        Assert.DoesNotContain("test-secret-value", url);
        using var browser = new HttpClient();
        Assert.Equal("%PDF-1.7\nx"u8.ToArray(), await browser.GetByteArrayAsync(url));
        var report = await Ok("GET", "integrations/storage", owner);
        Assert.Equal(("S3", 0), (report["provider"]!.ToString(), (int)report["missing"]!["count"]!));
        Assert.True((int)report["stored"]!["files"]! >= 3);
        Assert.True((bool)(await Ok("POST", "integrations/Storage/test", owner))["ok"]!);
    }

    // The part of ClamAV that the application speaks to.
    sealed class Scanner : IDisposable
    {
        readonly TcpListener listener = new(IPAddress.Loopback, 0);
        public int Port { get; }
        public bool Silent { get; set; }
        public Scanner() { listener.Start(); Port = ((IPEndPoint)listener.LocalEndpoint).Port; _ = Serve(); }
        async Task Serve()
        {
            try
            {
                while (true)
                {
                    using var client = await listener.AcceptTcpClientAsync();
                    await using var stream = client.GetStream();
                    var command = new byte[10];
                    await stream.ReadExactlyAsync(command);
                    using var file = new MemoryStream();
                    var size = new byte[4];
                    while (true)
                    {
                        await stream.ReadExactlyAsync(size);
                        var length = BinaryPrimitives.ReadInt32BigEndian(size);
                        if (length == 0) break;
                        var part = new byte[length];
                        await stream.ReadExactlyAsync(part);
                        file.Write(part);
                    }
                    if (Silent || Encoding.ASCII.GetString(command) != "zINSTREAM\0") continue;
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(Encoding.ASCII.GetString(file.ToArray()).Contains("HARMFUL") ? "stream: Test.Signature FOUND\0" : "stream: OK\0"));
                }
            }
            catch (Exception) { }
        }
        public void Dispose() => listener.Stop();
    }

    [Fact]
    public async Task UploadsAreCheckedBeforeTheyAreStored()
    {
        var folder = NewFolder();
        using var scanner = new Scanner();
        using var server = Stored(folder, ("Scan:ClamAv:Host", "127.0.0.1"), ("Scan:ClamAv:Port", scanner.Port.ToString()), ("Storage:RequireScan", "true"));
        bare = server.CreateClient();
        var (owner, resident, id, _, _) = await House();
        Task<int> Send_(string text) => Status("POST", $"resident-documents/resident/{id}", resident, Identity(Encoding.ASCII.GetBytes("%PDF-1.7\n" + text)));
        Assert.Equal(400, await Send_("HARMFUL"));
        scanner.Silent = true;
        Assert.Equal(503, await Send_("fine"));
        Assert.Empty(Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories));
        scanner.Silent = false;
        Assert.InRange(await Send_(new string('x', 200_000)), 200, 201);
        Assert.Single(Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories));
        Assert.True((bool)(await Ok("GET", "integrations/storage", owner))["scanning"]!);
        using var unprotected = Stored(folder, ("Storage:RequireScan", "true"));
        Assert.Contains("RequireScan", Assert.ThrowsAny<Exception>(() => unprotected.CreateClient()).ToString());
        Directory.Delete(folder, true);
    }

    [Fact]
    public async Task StorageReportFindsFilesWithoutRecordsAndRecordsWithoutFiles()
    {
        var folder = NewFolder();
        using var server = Stored(folder);
        bare = server.CreateClient();
        var (owner, other) = (await OwnerToken(), await OwnerToken());
        var world = await Populate(owner, "Merlin");
        await Populate(other, "Falcon");
        var own = Path.Combine(folder, $"tenant-{TenantOf(world.Property)}", "documents");
        var clean = await Ok("GET", "integrations/storage", owner);
        Assert.Equal((0, 0, true), ((int)clean["orphans"]!["count"]!, (int)clean["missing"]!["count"]!, (bool)clean["stored"]!["complete"]!));
        // A file that was written a moment ago may still be waiting for its record.
        await File.WriteAllTextAsync(Path.Combine(own, "new.pdf"), "12345");
        await File.WriteAllTextAsync(Path.Combine(own, "old.pdf"), "1234567");
        File.SetLastWriteTimeUtc(Path.Combine(own, "old.pdf"), DateTime.UtcNow.AddHours(-3));
        var key = Database(db => db.ResidentDocuments.IgnoreQueryFilters().Single(d => d.Id == world.Document).StorageKey)!;
        File.Delete(Path.Combine(folder, key));
        var report = await Ok("GET", "integrations/storage", owner);
        Assert.Equal((1, 7L, 1), ((int)report["orphans"]!["count"]!, (long)report["orphans"]!["bytes"]!, (int)report["missing"]!["count"]!));
        Assert.EndsWith("documents/old.pdf", report["orphans"]!["examples"]![0]!.ToString());
        Assert.Equal(key, report["missing"]!["examples"]![0]!.ToString());
        Assert.True(File.Exists(Path.Combine(own, "old.pdf")));
        Assert.Equal(0, (int)(await Ok("GET", "integrations/storage", other))["missing"]!["count"]!);
        Directory.Delete(folder, true);
    }

    [Fact]
    public async Task ABusinessSummaryAddsUpRecordedFiguresForItsPeriod()
    {
        var owner = await OwnerToken();
        var (first, second) = (await Tenancy(owner, 1000), await Tenancy(owner, 2000));
        foreach (var (invoice, amount, offset) in new[] { (first.Invoice, 300m, 0), (first.Invoice, 200m, -3), (second.Invoice, 500m, 0) })
            Assert.Equal(201, await Status("POST", "payments", owner, new { invoiceId = invoice, amount, method = "Cash", paidOn = On(offset) }));
        await Ok("POST", "records/expenses", owner, new { propertyId = first.Property, data = new { category = "Food", subject = "Rice", amount = "120.50", date = today } });
        Database(db => db.Invoices.IgnoreQueryFilters().Where(i => i.Id == second.Invoice).ExecuteUpdate(s => s.SetProperty(i => i.DueDate, Day(-2))));
        async Task<Dictionary<string, string>> Get(string query, string? token = null) => (await Ok("GET", "reports/business-summary?" + query, token ?? owner))["rows"]!.AsArray().ToDictionary(r => r!["label"]!.ToString(), r => r!["value"]!.ToString());
        var day = await Get("period=Daily");
        Assert.Equal(("2 of 8", "6", "INR 800.00", "INR 1,500.00", "INR 120.50"), (day["Occupied beds"], day["Available beds"], day["Rent collected"], day["Overdue rent"], day["Expenses"]));
        Assert.Equal(("INR 1,000.00", "INR 0.00"), ((await Get("period=Weekly"))["Rent collected"], (await Get($"period=Daily&propertyId={second.Property}"))["Expenses"]));
        Assert.Equal(("1 of 4", "INR 300.00"), ((await Get($"period=Daily&propertyId={first.Property}"))["Occupied beds"], (await Get($"period=Daily&propertyId={first.Property}"))["Rent collected"]));
        var month = await Ok("GET", "reports/business-summary?period=Monthly", owner);
        Assert.Equal((new DateOnly(Day(0).Year, Day(0).Month, 1).AddMonths(-1), new DateOnly(Day(0).Year, Day(0).Month, 1).AddDays(-1)), (DateOnly.Parse(month["from"]!.ToString()), DateOnly.Parse(month["to"]!.ToString())));
        Assert.Equal(400, await Status("GET", "reports/business-summary?period=Hourly", owner));
        Assert.Equal(404, await Status("GET", $"reports/business-summary?propertyId={first.Property}", await OwnerToken()));
        // A manager sees the figures of the properties they look after.
        var manager = await Staff(owner, "Manager", first.Property);
        var seen = await Get("period=Daily", manager.Token);
        Assert.Equal(("1 of 4", false), (seen["Occupied beds"], seen.ContainsKey("Failed automations")));
        Assert.Equal(404, await Status("GET", $"reports/business-summary?propertyId={second.Property}", manager.Token));
        Assert.StartsWith("%PDF", await (await Send("GET", "reports/business-summary?format=pdf&period=Weekly", owner)).Content.ReadAsStringAsync());
        Assert.Contains("Rent collected,\"INR 800.00\"".Replace("\"", ""), (await (await Send("GET", "reports/business-summary?format=csv", owner)).Content.ReadAsStringAsync()).Replace("\"", ""));
        // The page includes today. What is sent covers the day that ended.
        Assert.Equal(204, await Status("PUT", "automations/daily-summary", owner, new { enabled = true, channels = new[] { "InApp" } }));
        Assert.Equal(204, await Status("POST", "automations/daily-summary/run", owner));
        var sent = Queue().Single(d => d.Template == "summary").Body;
        Assert.Contains($"{Day(-1):dd MMM yyyy}", sent);
        Assert.Contains("Rent collected: INR 0.00", sent);
    }

    [Fact]
    public async Task AnAgreementIsAcknowledgedApprovedRenewedAndKept()
    {
        var (owner, resident, id, property, _) = await House();
        var other = await OwnerToken();
        object Terms(int revision, string terms = "Rent is paid in advance.") => new { revision, terms, rules = "No smoking.", noticeDays = 30 };
        object Issue(int previous, int revision, int until = 300) => new { residentId = id, propertyId = property, previousVersion = previous, revision, startsOn = today, endsOn = On(until) };
        Assert.Equal(409, await Status("POST", "agreements", owner, Issue(0, 0)));
        Assert.Equal(400, await Status("PUT", $"agreements/templates/{property}", owner, Terms(0, "கட்டணம்")));
        Assert.Equal(204, await Status("PUT", $"agreements/templates/{property}", owner, Terms(0)));
        Assert.Equal(409, await Status("PUT", $"agreements/templates/{property}", owner, Terms(0, "Written by someone who had the old page open")));
        Assert.Equal((404, 403), (await Status("GET", $"agreements/templates/{property}", other), await Status("GET", $"agreements/templates/{property}", resident)));
        Assert.Equal(400, await Status("POST", "agreements", owner, Issue(0, 1, -1)));

        // Two clicks give one agreement.
        var issued = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Send("POST", "agreements", owner, Issue(0, 1))));
        Assert.Equal([200, 409], Codes(issued));
        var made = await Body(issued.Single(r => r.IsSuccessStatusCode));
        int first = (int)made["id"]!, document = (int)made["documentId"]!;
        async Task<JsonNode> Mine(int agreement) => (await Ok("GET", "resident/agreements", resident))["agreements"]!["items"]!.AsArray().Single(a => (int)a!["id"]! == agreement)!;
        Assert.Contains("Rent is paid in advance.", (await Mine(first))["text"]!.ToString());
        Assert.StartsWith("%PDF", await (await Send("GET", $"resident-documents/{document}/download", resident)).Content.ReadAsStringAsync());

        Assert.Equal(409, await Status("POST", $"agreements/{first}/approve", owner, new { confirmed = true }));
        Assert.Equal(400, await Status("POST", $"resident/agreements/{first}/acknowledge", resident, new { confirmed = false }));
        Assert.Equal(204, await Status("POST", $"resident/agreements/{first}/acknowledge", resident, new { confirmed = true }));
        Assert.Equal(409, await Status("POST", $"resident/agreements/{first}/acknowledge", resident, new { confirmed = true }));
        Assert.Contains((await Ok("GET", "notifications/summary", owner))["alerts"]!.AsArray(), a => a!["page"]!.ToString() == "Agreements");
        Assert.Equal(404, await Status("POST", $"agreements/{first}/approve", other, new { confirmed = true }));
        Assert.Equal(204, await Status("POST", $"agreements/{first}/approve", owner, new { confirmed = true }));
        Assert.Equal(("Approved", true), ((await Mine(first))["status"]!.ToString(), (bool)(await Mine(first))["isCurrent"]!));

        // It ends soon, so both people are told once. Then it is renewed.
        Database(db => db.Set<RentalAgreement>().IgnoreQueryFilters().Where(a => a.Id == first).ExecuteUpdate(s => s.SetProperty(a => a.EndsOn, Day(5))));
        Assert.Equal(204, await Status("PUT", "automations/agreement-expiry", owner, new { enabled = true, channels = new[] { "InApp" }, recipients = "OwnersAndResidents", leadDays = 30 }));
        Assert.Equal(204, await Status("POST", "automations/agreement-expiry/run", owner));
        Assert.Single(Queue(UserOf("resident@neststay.local")), d => d.Body.Contains("Your rental agreement ends on"));
        NextWindow("agreement-expiry");
        Assert.Equal(204, await Status("POST", "automations/agreement-expiry/run", owner));
        Assert.Single(Queue(UserOf("resident@neststay.local")), d => d.Body.Contains("Your rental agreement ends on"));
        Assert.Equal(1, (int)(await Ok("GET", "agreements?page=1&status=Expiring", owner))["total"]!);
        Assert.Equal(204, await Status("POST", $"resident/agreements/{first}/renew", resident, new { confirmed = true }));
        Assert.Equal(409, await Status("POST", $"resident/agreements/{first}/renew", resident, new { confirmed = true }));
        Assert.Equal(204, await Status("PUT", $"agreements/templates/{property}", owner, Terms(1, "Rent is paid by the fifth.")));
        var next = (int)(await Ok("POST", "agreements", owner, Issue(1, 2)))["id"]!;
        // The old one stays in force until the new one is approved.
        Assert.True((bool)(await Mine(first))["isCurrent"]!);
        Assert.Equal(204, await Status("POST", $"resident/agreements/{next}/acknowledge", resident, new { confirmed = true }));
        Assert.Equal(204, await Status("POST", $"agreements/{next}/approve", owner, new { confirmed = true }));
        Assert.Equal(("Superseded", false), ((await Mine(first))["status"]!.ToString(), (bool)(await Mine(first))["isCurrent"]!));
        // History keeps its own words.
        Assert.Contains("Rent is paid in advance.", (await Mine(first))["text"]!.ToString());
        Assert.Contains("Rent is paid by the fifth.", (await Mine(next))["text"]!.ToString());
        Assert.StartsWith("%PDF", await (await Send("GET", $"resident-documents/{document}/download", resident)).Content.ReadAsStringAsync());
        Assert.DoesNotContain("electronically signed", (await Mine(next)).ToJsonString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal((403, 0), (await Status("GET", "agreements", resident), (int)(await Ok("GET", "agreements", other))["total"]!));
    }

    sealed class IdentityProvider : IKycProvider
    {
        public CheckResult Result = CheckResult.Pending;
        public bool Fails;
        public List<(int Tenant, Guid Reference)> Asked { get; } = [];
        public bool Configured => true;
        public string Name => "Test registry";
        public Task<CheckResult> Check(int tenantId, Guid reference, CancellationToken cancellationToken)
        {
            Asked.Add((tenantId, reference));
            return Fails ? throw new HttpRequestException("down") : Task.FromResult(Result);
        }
    }

    [Fact]
    public async Task AnIdentityCheckNeedsConsentAndNeverInventsAResult()
    {
        var (owner, resident, id, _, _) = await House();
        var other = await OwnerToken();
        // Without a provider there is a person who looks at the document, and nothing else.
        Assert.Equal(503, await Status("POST", "resident/kyc", resident, new { consent = true, method = "Test registry" }));
        var document = (int)(await Ok("POST", $"resident-documents/resident/{id}", resident, Identity()))["id"]!;
        Assert.Equal(400, await Status("POST", "resident/kyc", resident, new { consent = false, method = "Manual", documentId = document }));
        Assert.Equal(409, await Status("POST", "resident/kyc", resident, new { consent = true, method = "Manual", documentId = document + 999 }));
        var check = (int)(await Ok("POST", "resident/kyc", resident, new { consent = true, method = "Manual", documentId = document }))["id"]!;
        Assert.Equal(409, await Status("POST", "resident/kyc", resident, new { consent = true, method = "Manual", documentId = document }));
        Assert.Equal((404, 403), (await Status("POST", $"kyc/{check}/review", other, new { documentId = document, decision = "accept" }), await Status("POST", $"kyc/{check}/review", resident, new { documentId = document, decision = "accept" })));
        Assert.Equal(204, await Status("POST", $"resident/kyc/{check}/withdraw", resident));
        Assert.Equal(409, await Status("POST", $"kyc/{check}/review", owner, new { documentId = document, decision = "accept" }));
        check = (int)(await Ok("POST", "resident/kyc", resident, new { consent = true, method = "Manual", documentId = document }))["id"]!;
        Assert.Equal(400, await Status("POST", $"kyc/{check}/review", owner, new { documentId = document, decision = "perhaps" }));
        Assert.Equal(204, await Status("POST", $"kyc/{check}/review", owner, new { documentId = document, decision = "accept" }));
        var row = (await Ok("GET", "kyc?page=1", owner))["items"]![0]!;
        Assert.Contains("I authorize the property owner", row["consent"]!.ToString());
        Assert.NotNull(row["completedAt"]);
        Assert.Empty((await Ok("GET", "kyc?page=1", other))["items"]!.AsArray());

        var registry = new IdentityProvider();
        using var server = api.WithWebHostBuilder(b => b.ConfigureServices(s => s.AddSingleton<IKycProvider>(registry)));
        bare = server.CreateClient();
        string Latest() => Database(db => db.Set<IdentityReview>().IgnoreQueryFilters().OrderByDescending(r => r.Id).First().Status);
        async Task<int> Ask() => (int)(await Ok("POST", "resident/kyc", resident, new { consent = true, method = "Test registry" }))["id"]!;
        var open = await Ask();
        Assert.Equal("Pending", Latest());
        registry.Fails = true;
        Assert.Equal(204, await Status("POST", $"resident/kyc/{open}/refresh", resident));
        // A provider that cannot answer has not confirmed anybody.
        Assert.Equal("Provider failed", Latest());
        registry.Fails = false;
        open = await Ask();
        Assert.Equal(204, await Status("POST", $"resident/kyc/{open}/withdraw", resident));
        registry.Result = CheckResult.Match;
        Assert.Equal(409, await Status("POST", $"resident/kyc/{open}/refresh", resident));
        Assert.Equal("Withdrawn", Latest());
        open = await Ask();
        Assert.Equal("Provider match", Latest());
        // It is given a reference that means nothing elsewhere, never a name or a document.
        Assert.Equal(registry.Asked.Select(a => a.Reference).Distinct().Count(), Database(db => db.Set<IdentityReview>().IgnoreQueryFilters().Count(r => r.Method == "Test registry")));
        Assert.Contains((await Ok("GET", "admin/audit?page=1&pageSize=50", owner))["items"]!.AsArray(), a => a!["entity"]!.ToString() == "kyc" && a["details"]!.ToString().Contains("Consent"));
    }

    [Fact]
    public async Task ADeviceIsWokenWithoutContentAndForgottenWhenItSignsOut()
    {
        using var pair = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var key = pair.ExportParameters(true);
        var publicKey = WebEncoders.Base64UrlEncode([4, .. key.Q.X!, .. key.Q.Y!]);
        var privateKey = WebEncoders.Base64UrlEncode(key.D!);
        var push = new Provider((_, _) => new HttpResponseMessage(HttpStatusCode.Created));
        using var server = api.WithWebHostBuilder(b => b.UseSetting("Push:Enabled", "true").UseSetting("Push:Subject", "mailto:push@example.test").UseSetting("Push:PublicKey", publicKey).UseSetting("Push:PrivateKey", privateKey)
            .ConfigureServices(s => s.AddHttpClient("push").ConfigurePrimaryHttpMessageHandler(() => push)));
        bare = server.CreateClient();
        var (owner, _, _, property, _) = await House();
        var phone = await Session("resident@neststay.local", "Changed@12345");
        var state = await Ok("GET", "push/subscription", phone.Access);
        Assert.Equal((true, publicKey, false), ((bool)state["configured"]!, state["publicKey"]!.ToString(), (bool)state["subscribed"]!));
        Assert.DoesNotContain(privateKey, state.ToJsonString());
        foreach (var bad in new[] { "http://fcm.googleapis.com/fcm/send/abc", "https://127.0.0.1/abc", "https://fcm.googleapis.com.example.test/abc", "https://user@fcm.googleapis.com/abc", "https://fcm.googleapis.com:8443/abc", "file:///etc/passwd" })
            Assert.Equal(400, await Status("PUT", "push/subscription", phone.Access, new { endpoint = bad }));
        const string address = "https://fcm.googleapis.com/fcm/send/private-capability";
        Assert.Equal(204, await Status("PUT", "push/subscription", phone.Access, new { endpoint = address }));
        Assert.DoesNotContain("private-capability", Database(db => db.Set<PushDevice>().IgnoreQueryFilters().Single().ProtectedEndpoint)!);

        async Task Tell(string text) { await Ok("POST", "communications/broadcast", owner, Notice(property, text, ["Push"])); await Dispatch(server); }
        await Tell("Water is off");
        var call = Assert.Single(push.Calls);
        Assert.Equal(("POST", address, ""), (call.Method, call.Url, call.Body));
        var token = call.Auth!["vapid t=".Length..].Split(',')[0].Split('.');
        using var verifier = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = key.Q });
        Assert.True(verifier.VerifyData(Encoding.ASCII.GetBytes(token[0] + "." + token[1]), WebEncoders.Base64UrlDecode(token[2]), HashAlgorithmName.SHA256));
        Assert.Equal("https://fcm.googleapis.com", JsonNode.Parse(WebEncoders.Base64UrlDecode(token[1]))!["aud"]!.ToString());

        // A device that the browser has dropped is not tried again.
        push.Answer = (_, _) => new HttpResponseMessage(HttpStatusCode.Gone);
        await Tell("Lift is off");
        await Tell("Power is off");
        Assert.Equal(2, push.Calls.Count);
        Assert.Null(Database(db => db.Set<PushDevice>().IgnoreQueryFilters().Single().ProtectedEndpoint));

        push.Answer = (_, _) => new HttpResponseMessage(HttpStatusCode.Created);
        Assert.Equal(204, await Status("PUT", "push/subscription", phone.Access, new { endpoint = address }));
        Assert.Equal(204, await Status("POST", "auth/logout", phone.Access, new { refreshToken = phone.Refresh }));
        Assert.Null(Database(db => db.Set<PushDevice>().IgnoreQueryFilters().Single().ProtectedEndpoint));
        await Tell("Gate is shut");
        Assert.Equal(2, push.Calls.Count);
    }
}
