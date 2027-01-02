using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NestStay.Infrastructure;

public partial class Workflows
{
    async Task<string> NewOwner(string? email = null)
    {
        email ??= $"owner-{Guid.NewGuid():N}@example.test";
        client.DefaultRequestHeaders.Authorization = null;
        await Call("auth/signup", new { name = "Phase One", workspace = "Phase One PG", email, password = "NestStay@123" }, 204);
        await Login(email);
        return email;
    }

    async Task<(int property, int room, int resident)> NewStay(string? email = null, int capacity = 3)
    {
        var property = (int)(await Call("properties", new { name = "P " + Guid.NewGuid().ToString("N")[..8], location = "Hyderabad", gender = "Co-living" }, 201))["id"]!;
        var room = (int)(await Call("rooms", new { propertyId = property, number = "101", floor = 1, capacity, rent = 1000, isAc = false }, 201))["id"]!;
        var resident = (int)(await Call("residents", new { name = "Asha", phone = "9123456780", email, roomId = room, bed = 1, joinedOn = today, rent = 1000, deposit = 0 }, 201))["id"]!;
        return (property, room, resident);
    }

    T Database<T>(Func<NestStayDbContext, T> work)
    {
        using var scope = api.Services.CreateScope();
        return work(scope.ServiceProvider.GetRequiredService<NestStayDbContext>());
    }

    [Fact]
    public async Task ActivationCannotTakeOverAnotherWorkspaceAccount()
    {
        await NewOwner();
        await NewStay("owner@neststay.local"); // a resident record carrying the demo owner's email
        var attacker = client.DefaultRequestHeaders.Authorization;
        client.DefaultRequestHeaders.Authorization = null;
        await Call("auth/resident-activation/request", new { email = "owner@neststay.local" }, 202);
        client.DefaultRequestHeaders.Authorization = attacker;
        var pending = (await Call("auth/resident-activation/requests")).AsArray();
        await Call($"auth/resident-activation/{pending.Single()!["id"]}/approve", new { }, 409);
    }

    [Fact]
    public async Task ActivationStillWorksForAResidentWithoutAnAccount()
    {
        await NewOwner();
        var email = $"new-{Guid.NewGuid():N}@example.test";
        await NewStay(email);
        var owner = client.DefaultRequestHeaders.Authorization;
        client.DefaultRequestHeaders.Authorization = null;
        await Call("auth/resident-activation/request", new { email }, 202);
        client.DefaultRequestHeaders.Authorization = owner;
        var pending = (await Call("auth/resident-activation/requests")).AsArray().Single()!;
        var approved = await Call($"auth/resident-activation/{pending["id"]}/approve", new { });
        Assert.Equal(email, approved["email"]!.ToString());
        await Call("auth/reset-password", new { id = (int)approved["userId"]!, token = approved["activationToken"]!.ToString(), password = "Activated@1234" });
    }

    [Fact]
    public async Task RepeatedBadPasswordsAreThrottled()
    {
        for (var i = 0; i < 10; i++) await Call("auth/login", new { email = "owner@neststay.local", password = "wrong" }, 401);
        await Call("auth/login", new { email = "owner@neststay.local", password = "NestStay@123" }, 429);
    }

    static string Totp(string base32)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bits = string.Concat(base32.TrimEnd('=').Select(c => Convert.ToString(alphabet.IndexOf(c), 2).PadLeft(5, '0')));
        var key = Enumerable.Range(0, bits.Length / 8).Select(i => Convert.ToByte(bits.Substring(i * 8, 8), 2)).ToArray();
        var counter = BitConverter.GetBytes(DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30);
        Array.Reverse(counter);
        var hash = HMACSHA1.HashData(key, counter);
        var o = hash[^1] & 15;
        var value = ((hash[o] & 127) << 24 | hash[o + 1] << 16 | hash[o + 2] << 8 | hash[o + 3]) % 1_000_000;
        return value.ToString("D6");
    }

    [Fact]
    public async Task OwnerMfaProtectsSignIn()
    {
        var email = await NewOwner();
        await Call("auth/mfa/setup", new { password = "wrong" }, 400);
        var key = (await Call("auth/mfa/setup", new { password = "NestStay@123" }))["key"]!.ToString();
        var codes = (await Call("auth/mfa/enable", new { code = Totp(key) }))["recoveryCodes"]!.AsArray();
        client.DefaultRequestHeaders.Authorization = null;
        await Call("auth/login", new { email, password = "NestStay@123" }, 401);
        await Call("auth/login", new { email, password = "NestStay@123", code = "000000x" }, 401);
        await Call("auth/login", new { email, password = "NestStay@123", code = Totp(key) });
        var recovery = codes[0]!.ToString();
        await Call("auth/login", new { email, password = "NestStay@123", code = recovery });
        await Call("auth/login", new { email, password = "NestStay@123", code = recovery }, 401);
    }

    [Fact]
    public async Task ResidentMobileOtpIsSingleUseAndAttemptLimited()
    {
        const string phone = "9000000001"; // the seeded demo resident
        // Before first sign-in is completed no code is issued, and the response does not say why.
        Assert.Null((await Call("auth/otp/request", new { phone }, 202))["developmentCode"]);
        var session = await Call("auth/login", new { email = "resident@neststay.local", password = "Resident@123" });
        client.DefaultRequestHeaders.Authorization = new("Bearer", session["accessToken"]!.ToString());
        await Call("auth/change-password", new { currentPassword = "Resident@123", newPassword = "ResidentChanged@123" }, 204);
        client.DefaultRequestHeaders.Authorization = null;

        Assert.Null((await Call("auth/otp/request", new { phone = "9999999999" }, 202))["developmentCode"]);
        var code = (await Call("auth/otp/request", new { phone = "+91 90000 00001" }, 202))["developmentCode"]!.ToString();
        Assert.Null((await Call("auth/otp/request", new { phone }, 202))["developmentCode"]); // resend cooldown
        await Call("auth/otp/verify", new { phone, code = code == "000000" ? "111111" : "000000" }, 401);
        var signedIn = await Call("auth/otp/verify", new { phone, code });
        Assert.Equal("Resident", signedIn["user"]!["role"]!.ToString());
        await Call("auth/otp/verify", new { phone, code }, 401);

        var past = DateTimeOffset.UtcNow.AddMinutes(-2);
        Database(db => db.OtpChallenges.ExecuteUpdate(s => s.SetProperty(x => x.CreatedAt, past)));
        var next = (await Call("auth/otp/request", new { phone }, 202))["developmentCode"]!.ToString();
        for (var i = 0; i < 5; i++) await Call("auth/otp/verify", new { phone, code = next == "000000" ? "111111" : "000000" }, 401);
        await Call("auth/otp/verify", new { phone, code = next }, 401);
    }

    [Theory]
    [InlineData("Production", "Mock")]
    [InlineData("Development", "SomeProvider")]
    public void UnsafeOtpConfigurationStopsStartup(string environment, string provider)
    {
        using var server = api.WithWebHostBuilder(b => b.UseEnvironment(environment).UseSetting("Otp:Provider", provider));
        var error = Assert.ThrowsAny<Exception>(() => server.CreateClient());
        Assert.Contains("OTP", error.ToString() + error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ActionCenterReportsStoredRecordsForOneWorkspaceOnly()
    {
        await NewOwner();
        var (property, _, resident) = await NewStay();
        var invoice = (await Call("invoices")).AsArray().Single()!;
        await Call("payments", new { invoiceId = (int)invoice["id"]!, amount = 400, method = "Cash", paidOn = today }, 201);
        await Call("records/expenses", new { propertyId = property, data = new { category = "Power", subject = "Bill", amount = "150", date = today } }, 201);
        await Call("records/complaints", new { propertyId = property, data = new { subject = "Leak", priority = "High", details = "Tap" } }, 201);
        var soon = DateTime.UtcNow.AddMinutes(330).AddDays(3).ToString("yyyy-MM-dd");
        var booking = await Call("records/bookings", new { propertyId = property, data = new { name = "Ravi", phone = "9", property = "x", sharing = "2", date = soon } }, 201);
        await Call($"records/bookings/{booking["id"]}", new { status = "Confirmed" }, 200, "PATCH");
        await Call("records/bookings", new { propertyId = property, data = new { name = "Meena", phone = "9", property = "x", sharing = "2", date = soon } }, 201);
        await Call($"residents/{resident}/stay", new { expectedVacating = soon }, 204, "PATCH");

        var center = await Call("dashboard/action-center");
        Assert.Equal(3, (int)center["totals"]!["beds"]!);
        Assert.Equal(1, (int)center["totals"]!["occupied"]!);
        Assert.Equal(2, (int)center["totals"]!["available"]!);
        Assert.Equal(400m, (decimal)center["finance"]!["income"]!);
        Assert.Equal(150m, (decimal)center["finance"]!["expenses"]!);
        Assert.Equal(600m, (decimal)center["finance"]!["outstanding"]!);
        Assert.Equal(1, (int)center["checkIns"]!["count"]!);
        Assert.Equal(1, (int)center["checkOuts"]!["count"]!);
        Assert.Equal(1, (int)center["enquiries"]!["count"]!);
        Assert.Equal(1, (int)center["maintenance"]!["count"]!);
        Assert.Equal(400m, (decimal)center["trend"]!.AsArray().Last()!["income"]!);
        Assert.Equal(1, (int)(await Call($"dashboard/action-center?propertyId={property}"))["totals"]!["residents"]!);
        await Call("dashboard/action-center?from=2026-02-01&to=2026-01-01", null, 400);

        await NewOwner();
        var other = await Call("dashboard/action-center");
        Assert.Equal(0, (int)other["totals"]!["beds"]!);
        Assert.Equal(0m, (decimal)other["finance"]!["income"]!);
        await Call($"dashboard/action-center?propertyId={property}", null, 404);
    }

    async Task<HttpResponseMessage> UploadAgreement(int resident, string? expiresOn)
    {
        var pdf = new ByteArrayContent("%PDF-1.7\nagreement\n"u8.ToArray());
        pdf.Headers.ContentType = new("application/pdf");
        var form = new MultipartFormDataContent { { pdf, "file", "..\\..\\lease<1>.exe" }, { new StringContent("Agreement"), "documentType" } };
        if (expiresOn != null) form.Add(new StringContent(expiresOn), "expiresOn");
        return await client.PostAsync($"/api/resident-documents/resident/{resident}", form);
    }

    [Fact]
    public async Task DocumentsUsePrivateStorageAndOldRowsStillDownload()
    {
        await NewOwner();
        var (_, _, resident) = await NewStay();
        var expiry = DateTime.UtcNow.AddDays(10).ToString("yyyy-MM-dd");
        var response = await UploadAgreement(resident, expiry);
        Assert.Equal(201, (int)response.StatusCode);
        var created = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        var id = (int)created["id"]!;
        Assert.Equal("lease1.pdf", created["fileName"]!.ToString());
        var row = Database(db => db.ResidentDocuments.IgnoreQueryFilters().AsNoTracking().Single(x => x.Id == id));
        Assert.StartsWith($"tenant-{row.TenantId}/documents/", row.StorageKey);
        Assert.Empty(row.Content);
        var download = await client.GetAsync($"/api/resident-documents/{id}/download");
        Assert.Equal("%PDF-1.7\nagreement\n", await download.Content.ReadAsStringAsync());
        Assert.Equal("nosniff", download.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal(1, (int)(await Call("dashboard/action-center"))["agreements"]!["count"]!);

        Database(db => db.ResidentDocuments.IgnoreQueryFilters().Where(x => x.Id == id)
            .ExecuteUpdate(s => s.SetProperty(x => x.StorageKey, (string?)null).SetProperty(x => x.Content, "legacy"u8.ToArray())));
        Assert.Equal("legacy", await client.GetStringAsync($"/api/resident-documents/{id}/download"));

        await NewOwner();
        await Call($"resident-documents/{id}/download", null, 404);
        await Call($"resident-documents/resident/{resident}", null, 403);
    }

    [Fact]
    public async Task LocalStorageRejectsKeysOutsideItsRoot()
    {
        var storage = new LocalFileStorage(Path.Combine(Path.GetTempPath(), "neststay-" + Guid.NewGuid().ToString("N")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => storage.Save("../escape.pdf", [1], "application/pdf", default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => storage.Read("../../secret", default));
    }

    [Fact]
    public async Task AutomationRunsOncePerPeriodAndRetriesFailures()
    {
        await NewOwner();
        var (_, _, resident) = await NewStay();
        Database(db => db.InvoiceLines.IgnoreQueryFilters().Where(x => x.Invoice!.ResidentId == resident).ExecuteDelete() + db.Invoices.IgnoreQueryFilters().Where(x => x.ResidentId == resident).ExecuteDelete());
        await Call("automations/rent-invoices/run", new { }, 409); // disabled by default
        await Call("automations/rent-invoices", new { enabled = true, dueDay = 5 }, 204, "PUT");
        await Task.WhenAll(Call("automations/rent-invoices/run", new { }, 204), Call("automations/rent-invoices/run", new { }, 204));
        await Call("automations/rent-invoices/run", new { }, 204);
        Assert.Single((await Call("invoices")).AsArray());
        var run = (await Call("automations"))["runs"]!.AsArray().Single()!;
        Assert.Equal("Succeeded", run["status"]!.ToString());
        Assert.Equal(1, (int)(await Call("notifications"))["unread"]!);
        await Call("notifications/read", new { }, 204);
        Assert.Equal(0, (int)(await Call("notifications"))["unread"]!);

        var id = (int)run["id"]!;
        var past = DateTimeOffset.UtcNow.AddMinutes(-1);
        int Fail(int attempts) => Database(db => db.AutomationRuns.IgnoreQueryFilters().Where(x => x.Id == id)
            .ExecuteUpdate(s => s.SetProperty(x => x.Status, "Failed").SetProperty(x => x.Attempts, attempts).SetProperty(x => x.NextAttemptAt, past)));
        Fail(1);
        await Call("automations/rent-invoices/run", new { }, 204);
        Assert.Equal(2, (int)(await Call("automations"))["runs"]![0]!["attempts"]!);
        Fail(3);
        await Call("automations/rent-invoices/run", new { }, 204);
        Assert.Equal("Failed", (await Call("automations"))["runs"]![0]!["status"]!.ToString());

        await NewOwner();
        Assert.Empty((await Call("automations"))["runs"]!.AsArray());
        Assert.Empty((await Call("notifications"))["items"]!.AsArray());
    }

    [Theory]
    [InlineData("PostgreSQL", "Host=127.0.0.1;Database=x", true)]
    [InlineData("PostgreSQL", "Host=db.example.neon.tech;Database=x", false)]
    [InlineData("PostgreSQL", "Host=10.0.0.5;Database=x", false)]
    [InlineData("SqlServer", "Server=localhost,1433;Database=x", true)]
    [InlineData("SqlServer", "Server=.\\SQLEXPRESS;Database=x", true)]
    [InlineData("SqlServer", "Server=sqlserver,1433;Database=x", true)]
    [InlineData("SqlServer", "Server=tcp:shop.database.windows.net,1433;Database=x", false)]
    public void DevelopmentShortcutsRequireALocalDatabase(string provider, string connection, bool local) =>
        Assert.Equal(local, NestStay.Api.Common.Platform.IsLocalDatabase(provider, connection));

    [Fact]
    public async Task ResponsesCarryACorrelationId()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/health");
        request.Headers.Add("X-Correlation-ID", "trace-12345678");
        Assert.Equal("trace-12345678", (await client.SendAsync(request)).Headers.GetValues("X-Correlation-ID").Single());
        var bad = new HttpRequestMessage(HttpMethod.Get, "/health");
        bad.Headers.Add("X-Correlation-ID", "<script>");
        Assert.NotEqual("<script>", (await client.SendAsync(bad)).Headers.GetValues("X-Correlation-ID").Single());
    }
}
