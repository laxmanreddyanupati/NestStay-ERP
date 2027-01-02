using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;

public partial class Workflows
{
    static string NewPhone() => "9" + Random.Shared.NextInt64(100_000_000, 999_999_999);
    async Task<int> Room(string owner, int capacity = 3) => await NewRoom(owner, await NewProperty(owner), capacity: capacity);
    static object Arrival(int room, int bed, string phone, string? email = null, bool portal = true, string? method = null) => new { name = "Mira Rao", phone, email, roomId = room, bed, joinedOn = today, deposit = 0, rent = 0, portalEnabled = portal, portalMethod = method };
    async Task<string?> CodeFor(string phone) => (await Ok("POST", "auth/otp/request", "", new { phone }))["developmentCode"]?.ToString();
    void LetCodesBeSentAgain() { var past = DateTimeOffset.UtcNow.AddMinutes(-2); Database(db => db.OtpChallenges.ExecuteUpdate(s => s.SetProperty(x => x.CreatedAt, past))); }
    async Task<System.Text.Json.Nodes.JsonNode> MobileSession(string phone) { LetCodesBeSentAgain(); return await Ok("POST", "auth/otp/verify", "", new { phone, code = await CodeFor(phone) }); }
    async Task<string> PortalState(string owner, int id) => (await Ok("GET", $"residents/{id}/profile", owner))["portal"]!.ToString();

    [Fact]
    public async Task AResidentWithoutEmailActivatesThePortalByMobile()
    {
        var owner = await OwnerToken();
        var (room, phone) = (await Room(owner), NewPhone());
        Assert.Equal(400, await Status("POST", "residents", owner, Arrival(room, 1, "12345")));
        Assert.Equal(400, await Status("POST", "residents", owner, Arrival(room, 1, phone, method: "Email")));
        var admitted = await Ok("POST", "residents", owner, Arrival(room, 1, $"+91 {phone[..5]} {phone[5..]}"));
        var id = (int)admitted["id"]!;
        Assert.Equal(("Mobile", true, false), (admitted["portalMethod"]!.ToString(), (bool)admitted["portalEnabled"]!, (bool)admitted["emailSent"]!));
        Assert.Equal("Waiting for first sign-in", await PortalState(owner, id));
        var code = (await CodeFor(phone))!;
        Assert.Equal(401, await Status("POST", "auth/otp/verify", null, new { phone, code = code == "000000" ? "111111" : "000000" }));
        Assert.Equal("Waiting for first sign-in", await PortalState(owner, id));
        var session = await Ok("POST", "auth/otp/verify", "", new { phone, code });
        Assert.Equal(401, await Status("POST", "auth/otp/verify", null, new { phone, code }));
        Assert.Null(session["user"]!["email"]);
        Assert.Equal("Active", await PortalState(owner, id));
        // A full session: the portal opens, the session renews, and there is no password to change.
        var token = (await Ok("POST", "auth/refresh", "", new { refreshToken = session["refreshToken"]!.ToString() }))["accessToken"]!.ToString();
        Assert.Equal("Mira Rao", (await Ok("GET", "resident/dashboard", token))["profile"]!["name"]!.ToString());
        var me = await Ok("GET", "auth/me", token);
        Assert.Equal((false, phone), ((bool)me["hasPassword"]!, me["phone"]!.ToString()));
        Assert.Equal(400, await Status("POST", "auth/change-password", token, new { currentPassword = "", newPassword = "Brand@New1234" }));
        // The owner can end access at once, and give it back.
        Assert.Equal(204, await Status("POST", $"residents/{id}/portal", owner, new { enabled = false }));
        Assert.Equal(401, await Status("GET", "resident/dashboard", token));
        LetCodesBeSentAgain();
        Assert.Null(await CodeFor(phone));
        await Ok("POST", $"residents/{id}/portal", owner, new { enabled = true });
        await MobileSession(phone);
    }

    [Fact]
    public async Task MobileActivationWaitsForAnSmsProvider()
    {
        using var server = api.WithWebHostBuilder(b => b.UseSetting("Otp:Provider", ""));
        bare = server.CreateClient();
        var owner = await OwnerToken();
        var room = await Room(owner);
        Assert.False((bool)(await Ok("GET", "auth/otp/status", ""))["enabled"]!);
        Assert.Equal(503, await Status("POST", "residents", owner, Arrival(room, 1, NewPhone())));
        Assert.Equal(503, await Status("POST", "auth/resident-activation/request", null, new { phone = NewPhone() }));
        Assert.Empty((await Ok("GET", "residents", owner)).AsArray());
        // Admission itself never needed an email address or a provider.
        var id = (int)(await Ok("POST", "residents", owner, Arrival(room, 1, NewPhone(), portal: false)))["id"]!;
        Assert.Equal(503, await Status("POST", $"residents/{id}/portal", owner, new { enabled = true }));
    }

    [Fact]
    public async Task OneMobileNumberOpensOneAccountInAnyWorkspace()
    {
        var phone = NewPhone();
        string a = await OwnerToken(), b = await OwnerToken();
        int roomA = await Room(a), roomB = await Room(b);
        // Separate workspaces do not share a lock, so the database has to decide.
        var race = await Task.WhenAll(Send("POST", "residents", a, Arrival(roomA, 1, phone)), Send("POST", "residents", b, Arrival(roomB, 1, phone)));
        Assert.Equal(new[] { 201, 409 }, Codes(race));
        var (winner, loser, loserRoom) = (int)race[0].StatusCode == 201 ? (a, b, roomB) : (b, a, roomA);
        // The refused admission left nothing behind.
        Assert.Empty((await Ok("GET", "residents", loser)).AsArray());
        var first = (int)(await Ok("GET", "residents", winner))[0]!["id"]!;
        var id = (int)(await Ok("POST", "residents", loser, Arrival(loserRoom, 1, phone, portal: false)))["id"]!;
        Assert.Equal(409, await Status("POST", $"residents/{id}/portal", loser, new { enabled = true }));
        var session = await MobileSession(phone);
        Assert.Equal(first, (int)(await Ok("GET", "resident/dashboard", session["accessToken"]!.ToString()))["profile"]!["id"]!);

        // Moving out gives the number back, so the same person can register at the next property.
        await Ok("POST", $"residents/{first}/checkout", winner, new { checkoutDate = today, refund = 0 });
        Assert.Equal(401, await Status("GET", "resident/dashboard", session["accessToken"]!.ToString()));
        await Ok("POST", $"residents/{id}/portal", loser, new { enabled = true });
        Assert.Equal(id, (int)(await Ok("GET", "resident/dashboard", (await MobileSession(phone))["accessToken"]!.ToString()))["profile"]!["id"]!);
    }

    [Fact]
    public async Task ExistingEmailAccountsKeepTheirAccess()
    {
        var mailbox = new TestMailbox();
        using var server = api.WithWebHostBuilder(b => b.UseSetting("Mail:ApiKey", "fake").UseSetting("Mail:From", "test@example.com").UseSetting("Cors:AllowedOrigin", "https://portal.example.com")
            .ConfigureServices(s => s.AddHttpClientForMail(mailbox)));
        bare = server.CreateClient();
        var owner = await OwnerToken();
        var room = await Room(owner);
        var (phone, email) = (NewPhone(), $"mira-{Guid.NewGuid():N}@example.test");
        // With an email address and no choice made, nothing changes: a temporary password is emailed.
        var admitted = await Ok("POST", "residents", owner, Arrival(room, 1, phone, email));
        Assert.Equal(("Email", true), (admitted["portalMethod"]!.ToString(), (bool)admitted["emailSent"]!));
        Assert.Null(await CodeFor(phone));
        var temporary = MailPassword(mailbox.Text);
        var id = (int)admitted["id"]!;

        // Switched to mobile before the first visit: the emailed password stops working.
        await Ok("POST", $"residents/{id}/portal", owner, new { enabled = true, method = "Mobile" });
        Assert.Equal(401, await Status("POST", "auth/login", null, new { email, password = temporary }));
        // An account without a password must not accept the stand-in used to keep refusals equally slow.
        foreach (var guess in new[] { "NestStay-unavailable-placeholder", "", " " }) Assert.Equal(401, await Status("POST", "auth/login", null, new { email, password = guess }));
        await MobileSession(phone);

        // Someone who has chosen a password can use either.
        await Ok("POST", $"residents/{id}/portal", owner, new { enabled = true, method = "Email" });
        var first = await TokenFor(email, MailPassword(mailbox.Text));
        Assert.Equal(204, await Status("POST", "auth/change-password", first, new { currentPassword = MailPassword(mailbox.Text), newPassword = "Chosen@12345" }));
        await Ok("POST", $"residents/{id}/portal", owner, new { enabled = true, method = "Mobile" });
        await TokenFor(email, "Chosen@12345");
        await MobileSession(phone);
        Assert.Equal(400, await Status("POST", $"residents/{id}/portal", owner, new { enabled = true, method = "Pigeon" }));
    }

    [Fact]
    public async Task ACorrectedNumberSignsInOnlyAfterTheOwnerOrResidentConfirmsIt()
    {
        var owner = await OwnerToken();
        var room = await Room(owner);
        var (old, corrected, chosen) = (NewPhone(), NewPhone(), NewPhone());
        var id = (int)(await Ok("POST", "residents", owner, Arrival(room, 1, old)))["id"]!;
        await MobileSession(old);
        await Ok("PATCH", $"admin/residents/{id}", owner, new { name = "Mira Rao", phone = corrected });
        LetCodesBeSentAgain();
        Assert.Null(await CodeFor(old));
        Assert.Null(await CodeFor(corrected));
        Assert.True((bool)(await Ok("GET", $"residents/{id}/profile", owner))["loginNumberDiffers"]!);
        await Ok("POST", $"residents/{id}/portal", owner, new { enabled = true });
        Assert.Equal("Waiting for first sign-in", await PortalState(owner, id));
        var me = (await MobileSession(corrected))["accessToken"]!.ToString();

        LetCodesBeSentAgain();
        var code = (await Ok("POST", "resident/phone", me, new { phone = chosen }))["developmentCode"]!.ToString();
        Assert.Equal(204, await Status("POST", "resident/phone/verify", me, new { code }));
        await MobileSession(chosen);
        // The number they gave up is free for someone else.
        await Ok("POST", "residents", owner, Arrival(room, 2, corrected));
    }

    [Fact]
    public async Task AResidentAsksForAccessByMobile()
    {
        var owner = await OwnerToken();
        var (room, phone) = (await Room(owner), NewPhone());
        var id = (int)(await Ok("POST", "residents", owner, Arrival(room, 1, phone, portal: false)))["id"]!;
        Assert.Equal(400, await Status("POST", "auth/resident-activation/request", null, new { }));
        // Known and unknown numbers get the same answer.
        var known = await Ok("POST", "auth/resident-activation/request", "", new { phone = "+91" + phone });
        Assert.Equal(known.ToJsonString(), (await Ok("POST", "auth/resident-activation/request", "", new { phone = NewPhone() })).ToJsonString());
        Assert.Null(await CodeFor(phone));
        var request = (await Ok("GET", "auth/resident-activation/requests", owner)).AsArray().Single()!;
        Assert.Equal(("Mobile", phone), (request["method"]!.ToString(), request["phone"]!.ToString()));
        Assert.Equal("Mobile", (await Ok("POST", $"auth/resident-activation/{request["id"]}/approve", owner))["method"]!.ToString());
        await MobileSession(phone);
        Assert.Equal("Active", await PortalState(owner, id));
    }

    [Fact]
    public async Task BookingsAndRegistrationsNeedNoEmail()
    {
        var owner = await OwnerToken();
        var property = await NewProperty(owner);
        var room = await NewRoom(owner, property);
        var (booked, registered) = (NewPhone(), NewPhone());
        var lead = await NewLead(owner, property, phone: booked);
        await Ok("POST", $"bookings/{lead}/check-in", owner, new { roomId = room, bed = 1, joinedOn = today, deposit = 0, portalEnabled = true });
        await MobileSession(booked);

        var (id, secret) = await Invited(owner, property);
        await SendDocuments(secret);
        var form = System.Text.Json.Nodes.JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(Details(registered)))!.AsObject();
        form.Remove("email");
        Assert.Equal(200, (int)(await Register("POST", "", secret, form)).StatusCode);
        foreach (var d in (await Ok("GET", $"onboarding/{id}", owner))["documents"]!.AsArray()) await Ok("POST", $"onboarding/{id}/documents/{d!["id"]}/verify", owner, new { status = "Verified" });
        await Ok("POST", $"onboarding/{id}/review", owner, new { decision = "approve" });
        // Approval alone opens nothing. Access starts with the owner's choice at check-in.
        Assert.Null(await CodeFor(registered));
        await Ok("POST", $"onboarding/{id}/allocate", owner, new { roomId = room, bed = 2 });
        await Ok("POST", $"onboarding/{id}/check-in", owner, new { joinedOn = today, deposit = 0, portalEnabled = true });
        await MobileSession(registered);
    }
}
static class MailStub { public static void AddHttpClientForMail(this Microsoft.Extensions.DependencyInjection.IServiceCollection s, HttpMessageHandler handler) => Microsoft.Extensions.DependencyInjection.HttpClientBuilderExtensions.ConfigurePrimaryHttpMessageHandler(Microsoft.Extensions.DependencyInjection.HttpClientFactoryServiceCollectionExtensions.AddHttpClient(s, "mail"), () => handler); }
