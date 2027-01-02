using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Modules.Saas;

public partial class Workflows
{
    [Fact]
    public async Task OneAddressCannotTryOnePasswordOnManyAccounts()
    {
        var owner = await OwnerToken();
        // A right password does not count, so people who share an address are not stopped by using the app.
        for (var i = 0; i < 3; i++) await TokenFor("owner@neststay.local");
        var codes = new List<int>();
        foreach (var part in Enumerable.Range(0, 105).Chunk(15)) codes.AddRange(await Task.WhenAll(part.Select(i => Status("POST", "auth/login", null, new { email = $"person{i}@example.test", password = "Summer@2027" }))));
        Assert.Equal((100, 5), (codes.Count(c => c == 401), codes.Count(c => c == 429)));
        // Nobody is signed out by it.
        Assert.Equal(200, await Status("GET", "auth/me", owner));
    }

    [Fact]
    public async Task SigningInAndRenewingAreLimitedForEachAddress()
    {
        using var server = Host(settings: ("RateLimits:SignIn", "5"));
        bare = server.CreateClient();
        var codes = new List<int>();
        for (var i = 0; i < 4; i++) codes.Add(await Status("POST", "auth/refresh", null, new { refreshToken = "not-a-token" }));
        for (var i = 0; i < 4; i++) codes.Add(await Status("POST", "auth/login", null, new { email = "x@example.test", password = "Wrong@12345" }));
        Assert.Equal([429, 429, 429], codes.TakeLast(3));
        Assert.DoesNotContain(429, codes.Take(5));
    }

    [Fact]
    public async Task ATemporaryPasswordStopsWorkingAfterTwoWeeks()
    {
        using var server = Host(new TestMailbox());
        bare = server.CreateClient();
        var owner = await TokenFor("owner@neststay.local");
        await Ok("POST", "staff-access", owner, new { name = "New person", email = "new@example.test", temporaryPassword = "NestStay@123", role = "Manager" });
        var token = await TokenFor("new@example.test");
        Assert.Equal(403, await Status("GET", "properties", token));
        Database(db => db.Users.Where(u => u.Email == "new@example.test").ExecuteUpdate(u => u.SetProperty(x => x.TemporaryPasswordUntil, DateTimeOffset.UtcNow.AddMinutes(-1))));
        await Refused(401, "expired", "POST", "auth/login", "", new { email = "new@example.test", password = "NestStay@123" });
        // Someone who has chosen a password is not affected.
        Assert.Equal(204, await Status("POST", "auth/change-password", token, new { currentPassword = "NestStay@123", newPassword = "Changed@12345" }));
        await TokenFor("new@example.test", "Changed@12345");
    }

    [Fact]
    public async Task StaffSeeOnlyThePeopleOfTheirOwnProperties()
    {
        var owner = await OwnerToken();
        int north = await NewProperty(owner), south = await NewProperty(owner);
        var (here, there) = (await Staff(owner, "MaintenanceStaff", north), await Staff(owner, "MaintenanceStaff", south));
        var manager = await Staff(owner, "Manager", north);
        int[] Ids(JsonNode people) => people.AsArray().Select(p => (int)p!["id"]!).Order().ToArray();
        foreach (var token in new[] { here.Token, manager.Token })
        {
            Assert.Equal([here.Id, manager.Id], Ids(await Ok("GET", "work/people", token)));
            Assert.Empty(Ids(await Ok("GET", $"work/people?propertyId={south}", token)));
        }
        Assert.Equal([here.Id, there.Id, manager.Id], Ids(await Ok("GET", "work/people", owner)));
        Assert.Equal([here.Id, manager.Id], Ids(await Ok("GET", "team/accounts", manager.Token)));
        // Another property's account cannot be connected to one's own staff member.
        object Person(int user) => new { name = "Ravi", designation = "Electrician", phone = "9123456789", salary = 1, propertyId = north, userId = user, joinedOn = today, isActive = true };
        await Refused(400, "staff account", "POST", "team", manager.Token, Person(there.Id));
        await Ok("POST", "team", manager.Token, Person(here.Id));
    }

    [Fact]
    public async Task OnlyACheckedDomainIsTaken()
    {
        var bank = new TestBank();
        using var server = Selling(bank);
        var platform = await PlatformToken();
        var plan = await NewPlan(platform, "grow", Terms(monthly: 1, features: [PlanCatalog.CustomDomain]));
        async Task<string> Business() { var owner = await OwnerToken(); await Buy(bank, owner, plan); return owner; }
        var (squatter, real) = (await Business(), await Business());
        var domain = new { domain = "stay.example.test" };
        Assert.Equal(204, await Status("PUT", "branding/domain", squatter, domain));
        Assert.Equal(204, await Status("PUT", "branding/domain", real, domain));
        int a = TenantOf(squatter), b = TenantOf(real);
        Assert.Equal(204, await Status("POST", $"super-admin/businesses/{b}/domain", platform));
        Assert.Equal(409, await Status("POST", $"super-admin/businesses/{a}/domain", platform));
        Assert.Equal(409, await Status("PUT", "branding/domain", await Business(), domain));
    }

    [Fact]
    public async Task ACustomerSeesTheStatusOfATicketAndNotWhoWorksOnIt()
    {
        var platform = await PlatformToken();
        var owner = await OwnerToken();
        var ticket = (int)(await Ok("POST", "support", owner, new { subject = "Cannot print", category = "Other", priority = "Normal", message = "The receipt does not open." }))["id"]!;
        var (tenant, person) = (TenantOf(owner), (int)(await Ok("GET", "auth/me", platform))["id"]!);
        Assert.Equal(204, await Status("PUT", $"super-admin/tickets/{tenant}/{ticket}", platform, new { assigneeUserId = person, priority = "Urgent", status = "In progress" }));
        var seen = (await Ok("GET", $"support/{ticket}", owner)).ToJsonString();
        Assert.Contains("In progress.", seen);
        Assert.DoesNotContain("Assigned to", seen);
        Assert.DoesNotContain("Priority Urgent", seen);
        Assert.Contains("Assigned to", (await Ok("GET", $"super-admin/tickets/{tenant}/{ticket}", platform)).ToJsonString());
    }

    [Fact]
    public async Task EditingARecordKeepsWhoAndWhatItIsAbout()
    {
        var owner = await OwnerToken();
        var property = await NewProperty(owner);
        var resident = await NewResident(owner, await NewRoom(owner, property), 1);
        var desk = (await Staff(owner, "Receptionist", property)).Token;
        var asset = (int)(await Ok("POST", "assets", owner, new { propertyId = property, name = "Fan", category = "Electrical", condition = "Good" }))["id"]!;
        object Body(string details) => new { residentId = resident, data = new { subject = "Fan", priority = "Low", details, assetId = asset.ToString() } };
        var id = (int)(await Ok("POST", "records/complaints", owner, Body("It is slow")))["id"]!;
        // The asset and the resident are both gone by the time the front desk corrects the text.
        Database(db => db.Assets.IgnoreQueryFilters().ExecuteUpdate(a => a.SetProperty(x => x.Status, "Retired")));
        Database(db => db.Residents.IgnoreQueryFilters().Where(r => r.Id == resident).ExecuteUpdate(r => r.SetProperty(x => x.Status, "Checked out")));
        var saved = await Ok("PUT", $"records/complaints/{id}", desk, Body("It is very slow"));
        Assert.Equal((resident, property, "It is very slow"), ((int)saved["residentId"]!, (int)saved["propertyId"]!, saved["data"]!["details"]!.ToString()));
        Assert.Equal(asset, (int)(await Ok("GET", $"maintenance/{id}", owner))["asset"]!["id"]!);
        // A new record still needs a current resident.
        await Refused(400, "Resident", "POST", "records/complaints", owner, Body("New"));
    }

    [Fact]
    public async Task AnAccountantCanChooseARoomForAMeterOnlyInTheirProperties()
    {
        var owner = await OwnerToken();
        var (mine, other) = (await NewProperty(owner), await NewProperty(owner));
        await NewRoom(owner, mine, "7");
        await NewRoom(owner, other, "8");
        var accountant = (await Staff(owner, "Accountant", mine)).Token;
        Assert.Equal("7", (await Ok("GET", $"meters/rooms?propertyId={mine}", accountant)).AsArray().Single()!["number"]!.ToString());
        Assert.Empty((await Ok("GET", $"meters/rooms?propertyId={other}", accountant)).AsArray());
    }
}
