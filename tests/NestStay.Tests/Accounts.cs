using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NestStay.Api.Common;

public partial class Workflows
{
    async Task<(string Access, string Refresh)> Session(string email, string password = "NestStay@123")
    {
        var body = (await (await Send("POST", "auth/login", null, new { email, password })).Content.ReadFromJsonAsync<JsonObject>())!;
        return (body["accessToken"]!.ToString(), body["refreshToken"]!.ToString());
    }
    async Task<int> Status(string method, string path, string? token, object? body = null) => (int)(await Send(method, path, token, body)).StatusCode;

    [Fact]
    public async Task EndingASessionStopsItsAccessTokenImmediately()
    {
        var first = await Session("owner@neststay.local");
        var second = await Session("owner@neststay.local");
        Assert.Equal(204, await Status("POST", "auth/logout", first.Access, new { refreshToken = first.Refresh }));
        Assert.Equal(401, await Status("GET", "auth/me", first.Access));
        Assert.Equal(401, await Status("POST", "auth/refresh", null, new { refreshToken = first.Refresh }));
        Assert.Equal(200, await Status("GET", "auth/me", second.Access));

        var third = await Session("owner@neststay.local");
        Assert.Equal(1, (int)(await Ok("POST", "auth/logout-others", third.Access))["ended"]!);
        Assert.Equal(401, await Status("GET", "auth/me", second.Access));
        Assert.Equal(200, await Status("GET", "auth/me", third.Access));

        // A new password signs out every other device but keeps this one.
        var fourth = await Session("owner@neststay.local");
        Assert.Equal(400, await Status("POST", "auth/change-password", fourth.Access, new { currentPassword = "wrong", newPassword = "Brand@New1234" }));
        Assert.Equal(204, await Status("POST", "auth/change-password", fourth.Access, new { currentPassword = "NestStay@123", newPassword = "Brand@New1234" }));
        Assert.Equal(401, await Status("GET", "auth/me", third.Access));
        Assert.Equal(200, await Status("GET", "auth/me", fourth.Access));
        Assert.Equal(401, await Status("POST", "auth/login", null, new { email = "owner@neststay.local", password = "NestStay@123" }));
    }

    [Fact]
    public async Task ReplayingAUsedRefreshTokenEndsTheSession()
    {
        var old = await Session("owner@neststay.local");
        var next = (await Ok("POST", "auth/refresh", "", new { refreshToken = old.Refresh }));
        // Two tabs racing: refused, but the session survives.
        Assert.Equal(401, await Status("POST", "auth/refresh", null, new { refreshToken = old.Refresh }));
        Assert.Equal(200, await Status("GET", "auth/me", next["accessToken"]!.ToString()));
        var earlier = DateTimeOffset.UtcNow.AddMinutes(-5);
        Database(db => db.RefreshTokens.Where(t => t.RevokedAt != null).ExecuteUpdate(s => s.SetProperty(t => t.RevokedAt, earlier)));
        // Much later: a copied token. Everything from that sign-in stops.
        Assert.Equal(401, await Status("POST", "auth/refresh", null, new { refreshToken = old.Refresh }));
        Assert.Equal(401, await Status("GET", "auth/me", next["accessToken"]!.ToString()));
        Assert.Equal(401, await Status("POST", "auth/refresh", null, new { refreshToken = next["refreshToken"]!.ToString() }));
    }

    [Fact]
    public async Task TokensFromAnotherIssuerOrKeyAreRefused()
    {
        var real = (await Session("owner@neststay.local")).Access;
        var parts = real.Split('.');
        string Forge(string issuer, string key)
        {
            var source = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().ReadJwtToken(real);
            var credentials = new Microsoft.IdentityModel.Tokens.SigningCredentials(new Microsoft.IdentityModel.Tokens.SymmetricSecurityKey(System.Text.Encoding.UTF8.GetBytes(key)), "HS256");
            return new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().WriteToken(new System.IdentityModel.Tokens.Jwt.JwtSecurityToken(issuer, "neststay-app", source.Claims.Where(c => c.Type is not ("iss" or "aud" or "exp" or "nbf")), DateTime.UtcNow, DateTime.UtcNow.AddMinutes(5), credentials));
        }
        var signingKey = api.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()["Jwt:Key"]!;
        Assert.Equal(200, await Status("GET", "auth/me", Forge("neststay", signingKey)));
        Assert.Equal(401, await Status("GET", "auth/me", Forge("someone-else", signingKey)));
        Assert.Equal(401, await Status("GET", "auth/me", Forge("neststay", new string('x', 48))));
        Assert.Equal(401, await Status("GET", "auth/me", $"{parts[0]}.{parts[1]}."));
    }

    [Fact]
    public async Task DisablingOrChangingStaffTakesEffectAtOnce()
    {
        var owner = await TokenFor("owner@neststay.local");
        var (id, email, token) = await Staff(owner, "Manager", 1);
        Assert.Equal(200, await Status("GET", "residents", token));
        Assert.Equal(204, await Status("PUT", $"staff-access/{id}/access", owner, new { role = "Warden", enabled = true }));
        Assert.Equal(401, await Status("GET", "residents", token));
        var warden = await TokenFor(email, "Changed@12345");
        Assert.Equal(403, await Status("GET", "residents", warden));
        Assert.Equal(204, await Status("PUT", $"staff-access/{id}/access", owner, new { role = "Warden", enabled = false }));
        Assert.Equal(401, await Status("GET", "staff-work", warden));
        Assert.Equal(401, await Status("POST", "auth/login", null, new { email, password = "Changed@12345" }));
        Assert.Equal(204, await Status("PUT", $"staff-access/{id}/access", owner, new { role = "Warden", enabled = true }));
        await TokenFor(email, "Changed@12345");
    }

    [Theory]
    [InlineData("Accountant"), InlineData("Warden"), InlineData("MaintenanceStaff")]
    public async Task DepartmentStaffCanUseTwoStepVerificationAndTheOwnerCanResetIt(string role)
    {
        var owner = await TokenFor("owner@neststay.local");
        var (id, email, token) = await Staff(owner, role, 1);
        var key = (await Ok("POST", "auth/mfa/setup", token, new { password = "Changed@12345" }))["key"]!.ToString();
        Assert.Equal(400, await Status("POST", "auth/mfa/enable", token, new { code = "000000" }));
        var codes = (await Ok("POST", "auth/mfa/enable", token, new { code = Totp(key) }))["recoveryCodes"]!.AsArray();
        var refused = await Send("POST", "auth/login", null, new { email, password = "Changed@12345" });
        Assert.True((bool)(await refused.Content.ReadFromJsonAsync<JsonObject>())!["mfaRequired"]!);
        // New codes replace the old ones.
        await Ok("POST", "auth/mfa/recovery-codes", token, new { password = "Changed@12345" });
        Assert.Equal(401, await Status("POST", "auth/login", null, new { email, password = "Changed@12345", code = codes[0]!.ToString() }));
        Assert.Equal(204, await Status("POST", $"staff-access/{id}/reset-mfa", owner));
        Assert.Equal(401, await Status("GET", "auth/me", token));
        await TokenFor(email, "Changed@12345");
    }

    [Fact]
    public async Task APlatformAdministratorCanRestoreALockedOutOwner()
    {
        var platform = await PlatformToken();
        var owner = await Session("owner@neststay.local");
        var key = (await Ok("POST", "auth/mfa/setup", owner.Access, new { password = "NestStay@123" }))["key"]!.ToString();
        await Ok("POST", "auth/mfa/enable", owner.Access, new { code = Totp(key) });
        Assert.Equal(403, await Status("POST", "super-admin/reset-mfa", owner.Access, new { email = "owner@neststay.local" }));
        Assert.Equal(404, await Status("POST", "super-admin/reset-mfa", platform, new { email = "nobody@example.test" }));
        Assert.Equal(204, await Status("POST", "super-admin/reset-mfa", platform, new { email = "owner@neststay.local" }));
        Assert.Equal(401, await Status("GET", "auth/me", owner.Access));
        var again = await TokenFor("owner@neststay.local");
        Assert.Contains("reset by platform", (await Ok("GET", "admin/audit?module=accounts", again)).ToJsonString());
        Assert.Contains("NestStay Hyderabad Demo", (await Ok("GET", "super-admin/overview?search=hyderabad&page=1", platform)).ToJsonString());
    }

    [Fact]
    public async Task CheckoutEndsTheResidentsAccess()
    {
        var owner = await TokenFor("owner@neststay.local");
        var resident = await ResidentToken();
        var row = (await Ok("GET", "residents?search=demo+resident&page=1", owner))["items"]![0]!;
        var due = (decimal)row["balance"]!;
        await Ok("POST", $"residents/{row["id"]}/checkout", owner, new { checkoutDate = today, applyRent = due, damage = 0, refund = (decimal)row["deposit"]! - due });
        Assert.Equal(401, await Status("GET", "resident/dashboard", resident));
        Assert.Equal(401, await Status("POST", "auth/login", null, new { email = "resident@neststay.local", password = "Changed@12345" }));
        Assert.Null((await Ok("POST", "auth/otp/request", "", new { phone = "9000000001" }))["developmentCode"]);
    }

    // Every route by which a resident record carrying someone else's email might reach that person's account.
    [Fact]
    public async Task ABorrowedEmailNeverReachesAnotherAccount()
    {
        var mailbox = new TestMailbox();
        using var server = api.WithWebHostBuilder(b => b.UseSetting("Mail:ApiKey", "fake").UseSetting("Mail:From", "test@example.com").UseSetting("Cors:AllowedOrigin", "https://portal.example.com")
            .ConfigureServices(s => s.AddHttpClient("mail").ConfigurePrimaryHttpMessageHandler(() => mailbox)));
        bare = server.CreateClient();
        const string victim = "owner@neststay.local";
        var before = Database(db => db.Users.Where(u => u.Email == victim).Select(u => new { u.PasswordHash, u.TenantId, u.Role, u.ResidentId }).Single());
        var attacker = await OwnerToken();
        var property = (int)(await Ok("POST", "properties", attacker, new { name = "Trap", location = "City", gender = "Men" }))["id"]!;
        var room = (int)(await Ok("POST", "rooms", attacker, new { propertyId = property, number = "1", floor = 1, capacity = 3, rent = 1, isAc = false }))["id"]!;
        object Guest(int bed, string? email, bool portal) => new { name = "Guest", phone = "9", email, roomId = room, bed, joinedOn = today, rent = 1, deposit = 0, portalEnabled = portal };
        // 1. Admission with login enabled. Nothing is saved.
        Assert.Equal(409, await Status("POST", "residents", attacker, Guest(1, victim, true)));
        Assert.Empty((await Ok("GET", "residents", attacker)).AsArray());
        // 2. Admission without login, then activation.
        var id = (int)(await Ok("POST", "residents", attacker, Guest(1, victim, false)))["id"]!;
        await Send("POST", "auth/resident-activation/request", null, new { email = victim });
        var pending = (await Ok("GET", "auth/resident-activation/requests", attacker)).AsArray().Single()!;
        Assert.Equal(409, await Status("POST", $"auth/resident-activation/{pending["id"]}/approve", attacker));
        // 3. Sending login details to that resident.
        Assert.Equal(409, await Status("POST", $"residents/{id}/portal", attacker, new { enabled = true }));
        // 4. A real resident account whose email is then changed to the victim's.
        var other = (int)(await Ok("POST", "residents", attacker, Guest(2, "genuine@example.test", true)))["id"]!;
        await Ok("PATCH", $"admin/residents/{other}", attacker, new { name = "Guest", phone = "9", email = victim });
        Assert.Equal(409, await Status("POST", $"residents/{other}/portal", attacker, new { enabled = true }));
        // 5. A staff account.
        Assert.Equal(400, await Status("POST", "staff-access", attacker, new { name = "X", email = victim, temporaryPassword = "NestStay@123", role = "Manager" }));
        Assert.Equal(before, Database(db => db.Users.Where(u => u.Email == victim).Select(u => new { u.PasswordHash, u.TenantId, u.Role, u.ResidentId }).Single()));
        Assert.Equal(1, Database(db => db.Users.Count(u => u.NormalizedEmail == victim.ToUpper())));
        await TokenFor(victim);
        // The only mail sent was to the genuine resident, and their sign-in still works.
        Assert.Single(mailbox.Texts);
        Assert.Equal("genuine@example.test", mailbox.Recipient);
    }

    [Fact]
    public async Task ActivationIsEmailedToTheResidentAndNotShownToStaff()
    {
        var mailbox = new TestMailbox();
        using var server = api.WithWebHostBuilder(b => b.UseSetting("Mail:ApiKey", "fake").UseSetting("Mail:From", "test@example.com").UseSetting("Cors:AllowedOrigin", "https://portal.example.com")
            .ConfigureServices(s => s.AddHttpClient("mail").ConfigurePrimaryHttpMessageHandler(() => mailbox)));
        bare = server.CreateClient();
        var owner = await OwnerToken();
        var world = await Populate(owner, "Walrus", "walrus@example.test");
        var approved = await Ok("POST", $"auth/resident-activation/{world.Activation}/approve", owner);
        Assert.True((bool)approved["emailSent"]!);
        Assert.Null(approved["activationToken"]);
        Assert.Null(approved["activationLink"]);
        Assert.Equal("walrus@example.test", mailbox.Recipient);
        var link = new Uri(mailbox.Text.Split('\n').Single(l => l.StartsWith("https://portal.example.com/#reset=")));
        var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(link.Fragment[1..]);
        await Ok("POST", "auth/reset-password", "", new { id = int.Parse(query["id"]!), token = query["reset"].ToString(), password = "Walrus@123456" });
        Assert.Equal(200, await Status("GET", "resident/dashboard", await TokenFor("walrus@example.test", "Walrus@123456")));
    }

    [Fact]
    public async Task LinksSurviveARestartButNotTampering()
    {
        await OwnerToken();
        var world = await Populate(await OwnerToken(), "Osprey", "osprey@example.test");
        var approved = await Ok("POST", $"auth/resident-activation/{world.Activation}/approve", world.Token);
        var (id, token) = ((int)approved["userId"]!, approved["activationToken"]!.ToString());
        using var restarted = api.WithWebHostBuilder(_ => { });
        bare = restarted.CreateClient();
        var altered = (token[0] == 'A' ? 'B' : 'A') + token[1..];
        Assert.Equal(400, await Status("POST", "auth/reset-password", null, new { id, token = altered, password = "Osprey@123456" }));
        Assert.Equal(400, await Status("POST", "auth/reset-password", null, new { id = 1, token, password = "Osprey@123456" }));
        Assert.Equal(200, await Status("POST", "auth/reset-password", null, new { id, token, password = "Osprey@123456" }));
        Assert.Equal(400, await Status("POST", "auth/reset-password", null, new { id, token, password = "Osprey@654321" }));
        // A different signing key makes every earlier link useless.
        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => new StableProtection(new string('b', 40)).CreateProtector("x").Unprotect(new StableProtection(new string('a', 40)).CreateProtector("x").Protect([1, 2, 3])));
    }

    sealed class FakeGateway(HttpStatusCode status) : HttpMessageHandler
    {
        public List<(string Url, string? Auth, string Body)> Calls { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls.Add((request.RequestUri!.ToString(), request.Headers.Authorization?.ToString(), Uri.UnescapeDataString((await request.Content!.ReadAsStringAsync(cancellationToken)).Replace('+', ' '))));
            return new HttpResponseMessage(status);
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.Created), InlineData(HttpStatusCode.InternalServerError)]
    public async Task TheLiveSmsProviderReceivesTheCodeAndTheCallerNeverDoes(HttpStatusCode outcome)
    {
        await ResidentToken();
        var gateway = new FakeGateway(outcome);
        using var server = api.WithWebHostBuilder(b => b.UseSetting("Otp:Provider", "Twilio").UseSetting("Otp:Twilio:Approved", "true").UseSetting("Otp:Twilio:AccountSid", "AC123").UseSetting("Otp:Twilio:AuthToken", "secret").UseSetting("Otp:Twilio:From", "+15550001111")
            .ConfigureServices(s => s.AddHttpClient("sms").ConfigurePrimaryHttpMessageHandler(() => gateway)));
        bare = server.CreateClient();
        Assert.Null((await Ok("POST", "auth/otp/request", "", new { phone = "9000000001" }))["developmentCode"]);
        var call = gateway.Calls.Single();
        Assert.Equal("https://api.twilio.com/2010-04-01/Accounts/AC123/Messages.json", call.Url);
        Assert.StartsWith("Basic ", call.Auth);
        Assert.Contains("To=+919000000001&", call.Body);
        var code = System.Text.RegularExpressions.Regex.Match(call.Body, @"code is (\d{6})").Groups[1].Value;
        // An undelivered code is withdrawn, so it cannot be used and does not delay the next attempt.
        Assert.Equal(outcome == HttpStatusCode.Created ? 200 : 401, await Status("POST", "auth/otp/verify", null, new { phone = "9000000001", code }));
        Assert.Equal(outcome == HttpStatusCode.Created ? 1 : 0, Database(db => db.OtpChallenges.Count()));
    }

    [Theory]
    [InlineData(null, true, true), InlineData(null, false, false), InlineData(true, false, true), InlineData(false, true, false)]
    public void HostedDatabasesAreMigratedOnlyWhenAsked(bool? configured, bool local, bool expected) => Assert.Equal(expected, DatabaseStartup.MayMigrate(configured, local));

    [Fact]
    public void MigrationToolsRefuseAHostedDatabase()
    {
        DatabaseStartup.GuardTools(true, null, localDatabase: true);
        DatabaseStartup.GuardTools(false, null, localDatabase: false);
        Assert.Contains("nothing was changed", Assert.Throws<InvalidOperationException>(() => DatabaseStartup.GuardTools(true, null, localDatabase: false)).Message);
        foreach (var (provider, connection, local) in new[]
        {
            ("PostgreSQL", "Host=127.0.0.1;Database=x", true), ("PostgreSQL", "Host=postgres;Database=x", true), ("PostgreSQL", "Host=db.hosted.test;Database=x", false), ("PostgreSQL", "Host=10.0.0.4;Database=x", false),
            ("SqlServer", "Server=localhost,1433;Database=x", true), ("SqlServer", "Server=tcp:db.hosted.test,1433;Database=x", false)
        })
            Assert.Equal(local, Platform.IsLocalDatabase(provider, connection));
    }

    [Fact]
    public void PendingMigrationsStopStartupWhenMigrationIsNotAllowed()
    {
        // The same database, with migration switched off and one migration still to apply.
        Database(db => { db.Database.Migrate(db.Database.GetMigrations().Reverse().Skip(1).First()); return 0; });
        using var server = api.WithWebHostBuilder(b => b.UseSetting("Database:AutoMigrate", "false"));
        var error = Assert.ThrowsAny<Exception>(() => server.CreateClient());
        Assert.Contains("nothing was changed", error.ToString());
        Assert.Single(Database(db => db.Database.GetPendingMigrations().ToList()));
        Database(db => { db.Database.Migrate(); return 0; });
    }

    [Fact]
    public async Task ThePlatformAdministratorIsCreatedOnceFromConfiguration()
    {
        using var server = api.WithWebHostBuilder(b => b.UseSetting("PlatformAdmin:Email", "root@example.test").UseSetting("PlatformAdmin:Password", "Platform@12345"));
        bare = server.CreateClient();
        var token = await TokenFor("root@example.test", "Platform@12345");
        // Nothing opens for a platform account before two-step verification is on.
        Assert.Equal(403, await Status("GET", "super-admin/overview", token));
        using var second = api.WithWebHostBuilder(b => b.UseSetting("PlatformAdmin:Email", "root@example.test").UseSetting("PlatformAdmin:Password", "Different@12345"));
        bare = second.CreateClient();
        await TokenFor("root@example.test", "Platform@12345");
        Assert.Equal(200, await Status("GET", "super-admin/overview", await WithTwoStep(token, "Platform@12345")));
        // An existing owner is never promoted.
        using var third = api.WithWebHostBuilder(b => b.UseSetting("PlatformAdmin:Email", "owner@neststay.local").UseSetting("PlatformAdmin:Password", "Platform@12345"));
        Assert.Contains("not a platform administrator", Assert.ThrowsAny<Exception>(() => third.CreateClient()).ToString());
    }
}
