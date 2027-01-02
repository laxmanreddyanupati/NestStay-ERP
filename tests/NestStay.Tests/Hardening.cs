using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NestStay.Api.Common;
using NestStay.Api.Modules.Identity;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

// Findings of the security review. Each of these failed before its fix: limits that parallel requests walked around,
// work that landed in the wrong workspace, and slow providers that held everyone else up.
public partial class Workflows
{
    sealed record Caller(int TenantId, int UserId = 0, string Role = "Owner") : ITenantContext;

    // A provider that has been called but does not answer until the test lets it.
    sealed class Held : HttpMessageHandler
    {
        readonly TaskCompletionSource reached = new(TaskCreationOptions.RunContinuationsAsynchronously), release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Reached => reached.Task.WaitAsync(TimeSpan.FromSeconds(10));
        public void Release() => release.TrySetResult();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            reached.TrySetResult();
            await release.Task.WaitAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    sealed class HeldStorage(IFileStorage inner) : IFileStorage
    {
        readonly TaskCompletionSource reached = new(TaskCreationOptions.RunContinuationsAsynchronously), release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Reached => reached.Task.WaitAsync(TimeSpan.FromSeconds(10));
        public void Release() => release.TrySetResult();
        public async Task Save(string key, byte[] content, string contentType, CancellationToken cancellationToken)
        {
            reached.TrySetResult();
            await release.Task.WaitAsync(TimeSpan.FromSeconds(30), CancellationToken.None);
            await inner.Save(key, content, contentType, cancellationToken);
        }
        public Task<byte[]> Read(string key, CancellationToken cancellationToken) => inner.Read(key, cancellationToken);
        public Task Delete(string key, CancellationToken cancellationToken) => inner.Delete(key, cancellationToken);
    }

    // The same database behind different providers and settings.
    WebApplicationFactory<Program> Host(HttpMessageHandler? mail = null, HttpMessageHandler? sms = null, params (string Key, string Value)[] settings) => api.WithWebHostBuilder(b =>
    {
        if (mail != null) b.UseSetting("Mail:ApiKey", "fake").UseSetting("Mail:From", "test@example.com").UseSetting("Cors:AllowedOrigin", "https://portal.example.com");
        if (sms != null) b.UseSetting("Otp:Provider", "Twilio").UseSetting("Otp:Twilio:Approved", "true").UseSetting("Otp:Twilio:AccountSid", "AC123").UseSetting("Otp:Twilio:AuthToken", "secret").UseSetting("Otp:Twilio:From", "+15550001111");
        foreach (var (key, value) in settings) b.UseSetting(key, value);
        b.ConfigureServices(s =>
        {
            if (mail != null) s.AddHttpClient("mail").ConfigurePrimaryHttpMessageHandler(() => mail);
            if (sms != null) s.AddHttpClient("sms").ConfigurePrimaryHttpMessageHandler(() => sms);
        });
    });

    // Few enough connections that one request holding on to them is noticed.
    (string, string) Pool(int size) => ("ConnectionStrings:Default", api.Services.GetRequiredService<IConfiguration>().GetConnectionString("Default")
        + (Environment.GetEnvironmentVariable("NESTSTAY_TEST_PROVIDER") == "SqlServer" ? $";Max Pool Size={size}" : $";Maximum Pool Size={size}"));

    static async Task Until(Func<bool> done, string what)
    {
        for (var i = 0; i < 200 && !done(); i++) await Task.Delay(50);
        Assert.True(done(), what);
    }

    Task<HttpResponseMessage> Pay(string token, int invoice) => Send("POST", "payments", token, new { invoiceId = invoice, amount = 10, method = "Cash", paidOn = today });
    static async Task<int> Within(int seconds, Task<HttpResponseMessage> response) => (int)(await response.WaitAsync(TimeSpan.FromSeconds(seconds))).StatusCode;
    async Task<string?> MobileCode(string phone) => (await Ok("POST", "auth/otp/request", "", new { phone }))["developmentCode"]?.ToString();
    async Task<JsonNode> DemoResident(string owner) => (await Ok("GET", "residents?search=demo+resident&page=1", owner))["items"]![0]!;

    // A resident who has been approved, chosen a password and signed in.
    async Task<string> ActiveResident(string owner, int resident, string email, string phone = "9123456780")
    {
        await Ok("PATCH", $"admin/residents/{resident}", owner, new { name = "Asha", phone, email });
        await Send("POST", "auth/resident-activation/request", null, new { email });
        var request = (await Ok("GET", "auth/resident-activation/requests", owner)).AsArray().Single(r => r!["email"]!.ToString() == email)!["id"];
        var approved = await Ok("POST", $"auth/resident-activation/{request}/approve", owner);
        await Ok("POST", "auth/reset-password", "", new { id = (int)approved["userId"]!, token = approved["activationToken"]!.ToString(), password = "Resident@12345" });
        return await TokenFor(email, "Resident@12345");
    }

    // ---- One slow or busy workspace ----

    [Theory]
    [InlineData("login details"), InlineData("admission"), InlineData("activation")]
    public async Task SlowMailHoldsUpNobody(string step)
    {
        var (first, second) = (await OwnerToken(), await OwnerToken());
        var (mine, theirs) = (await Tenancy(first), await Tenancy(second));
        await Ok("PATCH", $"admin/residents/{mine.Resident}", first, new { name = "Asha", phone = "9123456780", email = "asha@example.test" });
        await Send("POST", "auth/resident-activation/request", null, new { email = "asha@example.test" });
        var activation = (await Ok("GET", "auth/resident-activation/requests", first))[0]!["id"];
        var mail = new Held();
        using var server = Host(mail, settings: Pool(5));
        bare = server.CreateClient();
        var slow = step switch
        {
            "login details" => Send("POST", $"residents/{mine.Resident}/portal", first, new { enabled = true }),
            "admission" => Send("POST", "residents", first, new { name = "Bina", phone = "9123456781", email = "bina@example.test", roomId = mine.Room, bed = 2, joinedOn = today, rent = 1000, deposit = 0, portalEnabled = true }),
            _ => Send("POST", $"auth/resident-activation/{activation}/approve", first)
        };
        try
        {
            await mail.Reached;
            var own = Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Pay(first, mine.Invoice)));
            Assert.Equal(201, await Within(5, Pay(second, theirs.Invoice)));
            Assert.All(await own.WaitAsync(TimeSpan.FromSeconds(10)), r => Assert.Equal(201, (int)r.StatusCode));
        }
        finally { mail.Release(); }
        Assert.True((await slow).IsSuccessStatusCode);
    }

    [Fact]
    public async Task AQueueInOneWorkspaceNeverDelaysAnother()
    {
        var (first, second) = (await OwnerToken(), await OwnerToken());
        var (mine, theirs) = (await Tenancy(first), await Tenancy(second));
        using var server = Host(settings: Pool(10));
        bare = server.CreateClient();
        using var scope = server.Services.CreateScope();
        var waiting = new List<Task<HttpResponseMessage>>();
        await using (await scope.ServiceProvider.GetRequiredService<NestStayDbContext>().BeginExclusive(TenantOf(mine.Property)))
        {
            waiting.AddRange(Enumerable.Range(0, 20).Select(_ => Pay(first, mine.Invoice)));
            await Task.Delay(500);
            Assert.Equal(201, await Within(5, Pay(second, theirs.Invoice)));
            // The queue has an end. Whoever does not fit is told at once.
            waiting.AddRange(Enumerable.Range(0, 60).Select(_ => Pay(first, mine.Invoice)));
            await Until(() => waiting.Count(t => t.IsCompleted) == 30, "30 of 80 should be refused");
        }
        var answers = Codes(await Task.WhenAll(waiting));
        Assert.Equal((50, 30), (answers.Count(c => c == 201), answers.Count(c => c == 503)));
        Assert.Equal(500m, (decimal)(await Ok("GET", "invoices", first))[0]!["paid"]!);
    }

    [Fact]
    public async Task SlowStorageHoldsUpNobodyAndParallelUploadsLeaveNoStrayFiles()
    {
        var owner = await OwnerToken();
        var stay = await Tenancy(owner);
        var root = Path.Combine(Path.GetTempPath(), "neststay-test-files", Guid.NewGuid().ToString("N"));
        var held = new HeldStorage(new LocalFileStorage(root));
        using var server = api.WithWebHostBuilder(b => b.ConfigureServices(s => s.AddSingleton<IFileStorage>(held)));
        bare = server.CreateClient();
        var complaint = (int)(await Ok("POST", "records/complaints", owner, new { propertyId = stay.Property, data = new { subject = "Tap", priority = "Low", details = "x" } }))["id"]!;
        var uploads = new[]
        {
            Send("POST", $"resident-documents/resident/{stay.Resident}", owner, Upload("id.pdf", "application/pdf", "%PDF-1.7\nx"u8.ToArray(), ("documentType", "Identity"))),
            Send("POST", $"maintenance/{complaint}/photos", owner, Upload("tap.jpg", "image/jpeg", RoomPhoto)),
            Send("POST", "property-photos", owner, Upload("a.jpg", "image/jpeg", RoomPhoto, ("propertyId", stay.Property.ToString()), ("kind", "Property")))
        };
        try
        {
            await held.Reached;
            Assert.Equal(201, await Within(5, Pay(owner, stay.Invoice)));
        }
        finally { held.Release(); }
        Assert.All(await Task.WhenAll(uploads), r => Assert.Equal(201, (int)r.StatusCode));

        // Five photos fit on one request, whoever gets there first. The files of the others are removed again.
        var burst = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Status("POST", $"maintenance/{complaint}/photos", owner, Upload("tap.jpg", "image/jpeg", RoomPhoto))));
        Assert.Equal((4, 8), (burst.Count(s => s == 201), burst.Count(s => s == 409)));
        var stored = Directory.GetFiles(root, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(root, f).Replace('\\', '/')).Order();
        Assert.Equal(Database(db => db.Attachments.IgnoreQueryFilters().Select(a => a.StorageKey!).Concat(db.ResidentDocuments.IgnoreQueryFilters().Select(d => d.StorageKey!)).Concat(db.PropertyPhotos.IgnoreQueryFilters().Select(p => p.StorageKey!)).ToList()).Order(), stored);
        Directory.Delete(root, true);
    }

    // ---- Work for another workspace ----

    [Fact]
    public async Task WorkForAnotherWorkspaceLandsThere()
    {
        using var server = Host(settings: [("PlatformAdmin:Email", "root@example.test"), ("PlatformAdmin:Password", "Platform@12345")]);
        bare = server.CreateClient();
        var platform = await WithTwoStep(await TokenFor("root@example.test", "Platform@12345"), "Platform@12345");
        var owner = await Session("owner@neststay.local");
        var visitor = await OwnerToken();
        await Tenancy(visitor);

        // Someone signed in to one workspace asks another for access, and sends it an enquiry.
        var property = (int)(await Ok("GET", "public/properties/neststay-demo", ""))["properties"]![0]!["id"]!;
        var room = (await Ok("GET", "rooms", owner.Access)).AsArray().First(r => (int)r!["capacity"]! == 2)!["id"];
        await Ok("POST", "residents", owner.Access, new { name = "Ila", phone = "9", email = "ila@example.test", roomId = (int)room!, bed = 2, joinedOn = today, rent = 1, deposit = 0 });
        await Ok("POST", "auth/resident-activation/request", visitor, new { email = "ila@example.test" });
        await Ok("POST", "public/properties/neststay-demo/enquiries", visitor, new { name = "Omar", phone = "9", propertyId = property, seconds = 9, sharing = "Single", expectedJoiningDate = Day(4) });
        Assert.Equal("Ila", (await Ok("GET", "auth/resident-activation/requests", owner.Access)).AsArray().Single()!["resident"]!.ToString());
        Assert.Contains("Omar", (await Ok("GET", "records/bookings", owner.Access)).ToJsonString());
        Assert.Empty((await Ok("GET", "auth/resident-activation/requests", visitor)).AsArray());
        Assert.Empty((await Ok("GET", "records/bookings", visitor)).AsArray());

        // The owner whose protection was removed can see that it was, and by whom.
        var key = (await Ok("POST", "auth/mfa/setup", owner.Access, new { password = "NestStay@123" }))["key"]!.ToString();
        await Ok("POST", "auth/mfa/enable", owner.Access, new { code = Totp(key) });
        Assert.Equal(204, await Status("POST", "super-admin/reset-mfa", platform, new { email = "owner@neststay.local" }));
        Assert.Contains("reset by platform", (await Ok("GET", "admin/audit?module=accounts", await TokenFor("owner@neststay.local"))).ToJsonString());

        // Anywhere else, a row marked for another workspace is a mistake and is refused.
        using var scope = api.Services.CreateScope();
        await using var db = new NestStayDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<NestStayDbContext>>(), new Caller(TenantOf(property)));
        db.Records.Add(new OperationalRecord { TenantId = 999, Module = "notices", Status = "Draft", RecordDate = Day(0), DataJson = "{}" });
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
    }

    // ---- Guessing ----

    [Fact]
    public async Task ParallelPasswordGuessesShareOneLimit()
    {
        var answers = await Task.WhenAll(Enumerable.Range(0, 40).Select(i => Status("POST", "auth/login", null, new { email = "owner@neststay.local", password = "wrong" + i })));
        Assert.Equal((10, 30), (answers.Count(a => a == 401), answers.Count(a => a == 429)));
    }

    [Fact]
    public async Task SecondFactorGuessesAreCountedPerAccountWhereverTheyComeFrom()
    {
        var owner = (await Session("owner@neststay.local")).Access;
        var key = (await Ok("POST", "auth/mfa/setup", owner, new { password = "NestStay@123" }))["key"]!.ToString();
        await Ok("POST", "auth/mfa/enable", owner, new { code = Totp(key) });
        async Task<string> Attempt(int address, string code)
        {
            using var scope = api.Services.CreateScope();
            try { await scope.ServiceProvider.GetRequiredService<AccountService>().Login(new LoginRequest("owner@neststay.local", "NestStay@123", code), "10.0.0." + address); return "in"; }
            catch (MfaRequiredException) { return "wrong"; }
            catch (ApiException error) { return error.Status.ToString(); }
        }
        var answers = await Task.WhenAll(Enumerable.Range(0, 30).Select(i => Attempt(i, "12345" + i % 10 + "x")));
        Assert.Equal((10, 20), (answers.Count(a => a == "wrong"), answers.Count(a => a == "429")));
        Assert.Equal("429", await Attempt(99, Totp(key)));
    }

    [Fact]
    public async Task GuessingThePasswordFromAnOpenSessionIsLimited()
    {
        var session = (await Session("owner@neststay.local")).Access;
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(400, await Status("POST", "auth/change-password", session, new { currentPassword = "wrong", newPassword = "Brand@New1234" }));
            Assert.Equal(400, await Status("POST", "auth/mfa/setup", session, new { password = "wrong" }));
        }
        Assert.Equal(429, await Status("POST", "auth/mfa/setup", session, new { password = "NestStay@123" }));
        Assert.Equal(429, await Status("POST", "auth/change-password", session, new { currentPassword = "NestStay@123", newPassword = "Brand@New1234" }));
        await TokenFor("owner@neststay.local");
    }

    sealed class CountingHasher : PasswordHasher<AppUser>
    {
        public int Checks;
        public override PasswordVerificationResult VerifyHashedPassword(AppUser user, string hashedPassword, string providedPassword) { Interlocked.Increment(ref Checks); return base.VerifyHashedPassword(user, hashedPassword, providedPassword); }
    }

    [Fact]
    public async Task ResponseTimesDoNotRevealWhoHasAnAccount()
    {
        await ResidentToken();
        var (mail, sms, hasher) = (new Held(), new Held(), new CountingHasher());
        using var host = Host(mail, sms);
        using var server = host.WithWebHostBuilder(b => b.ConfigureServices(s => s.AddSingleton<IPasswordHasher<AppUser>>(hasher)));
        bare = server.CreateClient();
        foreach (var email in new[] { "owner@neststay.local", "nobody@example.test" })
        {
            hasher.Checks = 0;
            Assert.Equal(401, await Status("POST", "auth/login", null, new { email, password = "wrong" }));
            Assert.Equal(1, hasher.Checks);
        }
        try
        {
            // The provider is slow, but the answer does not wait for it.
            Assert.Equal(202, await Within(3, Send("POST", "auth/forgot-password", null, new { email = "owner@neststay.local" })));
            await mail.Reached;
            Assert.Equal(202, await Within(3, Send("POST", "auth/otp/request", null, new { phone = "9000000001" })));
            await sms.Reached;
        }
        finally { mail.Release(); sms.Release(); }
    }

    // ---- Mobile sign-in ----

    [Fact]
    public async Task ChangingAResidentsPhoneNeverMovesTheirMobileSignIn()
    {
        await ResidentToken();
        var owner = await TokenFor("owner@neststay.local");
        var manager = (await Staff(owner, "Manager", 1)).Token;
        var resident = (await DemoResident(owner))["id"];
        Task Edit(string phone) => Ok("PATCH", $"admin/residents/{resident}", manager, new { name = "Demo Resident", phone, email = "resident@neststay.local" });
        await Edit("9888877777");
        Assert.Null(await MobileCode("9888877777"));
        Assert.Null(await MobileCode("9000000001"));
        await Edit("+91 90000 00001");
        Assert.NotNull(await MobileCode("9000000001"));
    }

    [Fact]
    public async Task RegisteringSomeoneElsesNumberDoesNotSwitchOffTheirMobileSignIn()
    {
        await ResidentToken();
        var other = await OwnerToken();
        await ActiveResident(other, (await Tenancy(other)).Resident, "copy@example.test", "9000000001");
        Assert.NotNull(await MobileCode("9000000001"));
    }

    [Fact]
    public async Task ParallelCodeRequestsSendOneMessage()
    {
        await ResidentToken();
        var codes = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => MobileCode("9000000001")));
        Assert.Single(codes, c => c != null);
        Assert.Equal(1, Database(db => db.OtpChallenges.Count()));
    }

    // ---- Limits on what one account can store or send ----

    [Fact]
    public async Task RentIsBilledNoFurtherAheadThanNextMonth()
    {
        var owner = await OwnerToken();
        await Tenancy(owner);
        object Month(int ahead) { var due = new DateOnly(Day(0).Year, Day(0).Month, 1).AddMonths(ahead); return new { month = due.ToString("yyyy-MM"), dueDate = due }; }
        Assert.Equal(400, await Status("POST", "invoices/generate", owner, Month(2)));
        Assert.Equal(1, (int)(await Ok("POST", "invoices/generate", owner, Month(1)))["added"]!);
        Assert.Equal(2, (await Ok("GET", "invoices", owner)).AsArray().Count);
    }

    [Fact]
    public async Task MaintenancePhotosHaveATotalLimit()
    {
        using var server = Host(settings: [("Maintenance:ResidentQuotaBytes", (RoomPhoto.Length * 2).ToString()), ("Maintenance:TenantQuotaBytes", (RoomPhoto.Length * 3).ToString())]);
        bare = server.CreateClient();
        var resident = await ResidentToken();
        async Task<int> Report(object data) => (int)(await Ok("POST", "resident/requests/complaints", resident, new { data }))["id"]!;
        Task<int> Photo(int complaint) => Status("POST", $"resident/complaints/{complaint}/photos", resident, Upload("tap.jpg", "image/jpeg", RoomPhoto));
        var inline = new { subject = "Tap", priority = "Low", details = "x", attachment = Convert.ToBase64String(RoomPhoto), attachmentType = "image/jpeg", attachmentName = "tap.jpg" };
        var (one, two) = (await Report(inline), await Report(new { subject = "Tap", priority = "Low", details = "x" }));
        Assert.Equal(201, await Photo(two));
        Assert.Equal(409, await Photo(two));
        Assert.Equal(409, await Status("POST", "resident/requests/complaints", resident, new { data = inline }));
        // Staff photos do not use up the resident's share, but the workspace has a limit of its own.
        var owner = await TokenFor("owner@neststay.local");
        Assert.Equal(201, await Status("POST", $"maintenance/{one}/photos", owner, Upload("fixed.jpg", "image/jpeg", RoomPhoto)));
        Assert.Equal(409, await Status("POST", $"maintenance/{one}/photos", owner, Upload("fixed.jpg", "image/jpeg", RoomPhoto)));
        Assert.Equal(2, (await Ok("GET", "resident/dashboard", resident))["complaints"]!.AsArray().Count);
    }

    [Fact]
    public async Task AResidentCannotFloodThePropertyWithRequestsOrRatings()
    {
        var resident = await ResidentToken();
        var owner = await TokenFor("owner@neststay.local");
        var menu = (int)(await Ok("POST", "records/menu", owner, new { propertyId = 1, data = new { day = "Monday", breakfast = "Idli", lunch = "Rice", dinner = "Roti" } }))["id"]!;
        await Ok("PATCH", $"records/menu/{menu}", owner, new { status = "Published" });
        foreach (var stars in new[] { 1, 2, 5 }) await Ok("POST", "resident/ratings", resident, new { menuId = menu, meal = "lunch", stars });
        await Ok("POST", "resident/ratings", resident, new { menuId = menu, meal = "dinner", stars = 3 });
        var ratings = Database(db => db.Records.IgnoreQueryFilters().Where(r => r.Module == "foodRatings").Select(r => r.DataJson).ToList()).Select(json => JsonNode.Parse(json)!).ToList();
        Assert.Equal(["dinner 3", "lunch 5"], ratings.Select(r => $"{r["meal"]} {r["rating"]}").Order());

        for (var i = 0; i < 30; i++) Assert.Equal(201, await Status("POST", "resident/requests/laundry", resident, new { data = new { subject = "Shirts", date = today, details = "x" } }));
        Assert.Equal(429, await Status("POST", "resident/requests/laundry", resident, new { data = new { subject = "Shirts", date = today, details = "x" } }));
    }

    [Fact]
    public async Task ResidentsCannotReplaceTheSignedAgreement()
    {
        var resident = await ResidentToken();
        var owner = await TokenFor("owner@neststay.local");
        var id = (await DemoResident(owner))["id"];
        Task<int> Add(string token, string kind, params (string, string)[] more) => Status("POST", $"resident-documents/resident/{id}", token, Upload("a.pdf", "application/pdf", "%PDF-1.7\nx"u8.ToArray(), [("documentType", kind), .. more]));
        async Task<int> Expiring() => (int)(await Ok("GET", "dashboard/action-center", owner))["agreements"]!["count"]!;
        Assert.Equal(201, await Add(owner, "Agreement", ("expiresOn", Day(10).ToString("yyyy-MM-dd"))));
        Assert.Equal(1, await Expiring());
        foreach (var kind in new[] { "Agreement", "Admission" }) Assert.Equal(400, await Add(resident, kind));
        foreach (var kind in new[] { "Photo", "Identity", "Supporting" }) Assert.Equal(201, await Add(resident, kind));
        Assert.Equal(1, await Expiring());
    }

    [Fact]
    public async Task TheDocumentLimitCountsTheWholeWorkspace()
    {
        using var server = Host(settings: ("Documents:TenantQuotaBytes", "15"));
        bare = server.CreateClient();
        var owner = await OwnerToken();
        var (mine, other) = (await Tenancy(owner), await Tenancy(owner));
        var manager = (await Staff(owner, "Manager", mine.Property)).Token;
        Task<int> Add(string token, int resident) => Status("POST", $"resident-documents/resident/{resident}", token, Upload("a.pdf", "application/pdf", "%PDF-1.7\nx"u8.ToArray(), ("documentType", "Identity")));
        Assert.Equal(201, await Add(owner, other.Resident));
        // The manager cannot see that file, but it still takes up the space.
        Assert.Equal(409, await Add(manager, mine.Resident));
    }

    [Fact]
    public async Task EditingAnOldRequestKeepsItsPhoto()
    {
        var owner = await OwnerToken();
        var world = await Populate(owner, "Heron");
        var json = $$"""{"subject":"Old","priority":"Low","details":"x","attachment":"{{Convert.ToBase64String(RoomPhoto)}}","attachmentType":"image/jpeg","attachmentName":"old.jpg"}""";
        Database(db => db.Records.IgnoreQueryFilters().Where(r => r.Id == world.Complaint).ExecuteUpdate(s => s.SetProperty(r => r.DataJson, json)));
        await Ok("PUT", $"records/complaints/{world.Complaint}", owner, new { data = new { subject = "Corrected", priority = "High", details = "y" } });
        Assert.Equal("Corrected", (await Ok("GET", "records/complaints", owner))[0]!["data"]!["subject"]!.ToString());
        Assert.Equal(RoomPhoto, await (await Send("GET", $"maintenance/{world.Complaint}/attachment", owner)).Content.ReadAsByteArrayAsync());
    }

    // ---- Mail ----

    [Fact]
    public async Task AFailedLoginEmailDoesNotUndoTheAdmission()
    {
        var owner = await OwnerToken();
        var stay = await Tenancy(owner);
        HttpMessageHandler current = new FakeGateway(HttpStatusCode.ServiceUnavailable);
        var mailbox = new TestMailbox();
        using var server = Host(new Relay(() => current));
        bare = server.CreateClient();
        var response = await Send("POST", "residents", owner, new { name = "Bina", phone = "9123456781", email = "bina@example.test", roomId = stay.Room, bed = 2, joinedOn = today, rent = 1000, deposit = 0, portalEnabled = true });
        Assert.Equal(201, (int)response.StatusCode);
        var admitted = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal((false, false), ((bool)admitted["portalEnabled"]!, (bool)admitted["emailSent"]!));
        Assert.False(string.IsNullOrWhiteSpace(admitted["loginError"]?.ToString()));
        Assert.Single((await Ok("GET", $"invoices?residentId={admitted["id"]}", owner)).AsArray());
        // Nobody was told a password, so there is nothing to sign in with until it is sent again.
        Assert.Equal(0, Database(db => db.Users.Count(u => u.Email == "bina@example.test")));
        current = mailbox;
        Assert.True((bool)(await Ok("POST", $"residents/{admitted["id"]}/portal", owner, new { enabled = true }))["emailSent"]!);
        await TokenFor("bina@example.test", MailPassword(mailbox.Text));
    }

    [Fact]
    public async Task ANewWorkspaceOpensOnlyFromItsOwnersInbox()
    {
        var mailbox = new TestMailbox();
        using var server = Host(mailbox);
        bare = server.CreateClient();
        const string email = "new-owner@example.test", password = "Original@1234";
        var before = Database(db => db.Tenants.Count());
        async Task<string> SignUp(string address, string chosen = password)
        {
            var response = await Send("POST", "auth/signup", null, new { name = "Win a prize at evil.example", workspace = "See evil.example", email = address, password = chosen });
            return $"{(int)response.StatusCode} {JsonNode.Parse(await response.Content.ReadAsStringAsync())?["message"]}";
        }
        Assert.StartsWith("400", await SignUp(email, "short"));
        var answer = await SignUp(email);
        Assert.StartsWith("202", answer);
        // Someone else's address gets the same answer, and its owner is told instead.
        Assert.Equal(answer, await SignUp("owner@neststay.local"));
        await Until(() => mailbox.Texts.Count == 2, "both messages are sent");
        Assert.Equal(before, Database(db => db.Tenants.Count()));
        Assert.Equal(401, await Status("POST", "auth/login", null, new { email, password }));
        Assert.All(mailbox.Texts, t => Assert.DoesNotContain("evil", t));
        var token = Uri.UnescapeDataString(mailbox.Texts.Single(t => t.Contains("#signup=")).Split('\n').Single(l => l.StartsWith("https://portal.example.com/#signup="))["https://portal.example.com/#signup=".Length..].Trim());
        Assert.Contains(mailbox.Texts, t => t.Contains("already") && !t.Contains("#"));

        Assert.Equal(400, await Status("POST", "auth/signup/confirm", null, new { token = (token[0] == 'A' ? 'B' : 'A') + token[1..], password }));
        Assert.Equal(400, await Status("POST", "auth/signup/confirm", null, new { token, password = "Original@12345" }));
        var opened = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Status("POST", "auth/signup/confirm", null, new { token, password })));
        Assert.Equal([200, 409, 409, 409], opened.Order());
        Assert.Equal(before + 1, Database(db => db.Tenants.Count()));
        var owner = await TokenFor(email, password);
        Assert.Equal("Owner", (await Ok("GET", "auth/me", owner))["role"]!.ToString());
    }

    [Theory]
    [InlineData("Asha K. Rao", "Hello Asha K. Rao,"), InlineData("José O'Neil-Rao", "Hello José O'Neil-Rao,"), InlineData("महेश", "Hello महेश,")]
    [InlineData("Visit evil.example", "Hello,"), InlineData("Call 9000011111 now", "Hello,"), InlineData("http://evil", "Hello,")]
    public async Task ANameCannotTurnALoginEmailIntoAnAdvertisement(string name, string greeting)
    {
        var owner = await OwnerToken();
        var stay = await Tenancy(owner);
        var mailbox = new TestMailbox();
        using var server = Host(mailbox);
        bare = server.CreateClient();
        await Ok("POST", "residents", owner, new { name, phone = "9123456781", email = "bina@example.test", roomId = stay.Room, bed = 2, joinedOn = today, rent = 1000, deposit = 0, portalEnabled = true });
        Assert.StartsWith(greeting + "\n", mailbox.Text);
        Assert.DoesNotContain("evil", mailbox.Text);
    }
}
