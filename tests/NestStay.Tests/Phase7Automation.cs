using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NestStay.Api.Common;
using NestStay.Api.Modules.Automation;
using NestStay.Api.Modules.Billing;
using NestStay.Api.Modules.Saas;
using NestStay.Domain;

public partial class Workflows
{
    [Fact]
    public void AJobSetForLateEveningStillRunsAfterMidnight()
    {
        var daily = AutomationService.Definitions.Single(d => d.Key == "late-fees");
        var late = new AutomationSetting { RunHour = 23, RunMinute = 58 };
        var midnight = new DateTime(2027, 3, 1, 0, 2, 0);
        Assert.Equal("2027-02-28", AutomationService.Due(daily, late, midnight));
        Assert.Equal("2027-02-28", AutomationService.Due(daily, late, midnight.AddMinutes(-3)));
        Assert.Null(AutomationService.Due(daily, late, midnight.AddHours(7)));
        // Turned on after last night's time, so last night was not its turn.
        Assert.Null(AutomationService.Due(daily, late, midnight, midnight.AddMinutes(-1)));
        // A daytime job waits for its own time.
        Assert.Null(AutomationService.Due(daily, new AutomationSetting { RunHour = 6 }, midnight));
        Assert.Equal("2027-03-01", AutomationService.Due(daily, new AutomationSetting { RunHour = 6 }, midnight.AddHours(6)));
        Assert.Equal((new DateOnly(2027, 2, 1), new DateOnly(2027, 2, 28)), (AutomationService.Began("2027-02"), AutomationService.Began("2027-02-28")));
    }

    [Fact]
    public async Task TheDailySummaryCoversTheDayThatEnded()
    {
        var owner = await OwnerToken();
        var property = await NewProperty(owner);
        var resident = await NewResident(owner, await NewRoom(owner, property, rent: 9000), 1);
        await Ok("POST", "receipts", owner, new { residentId = resident, amount = 700, method = "Cash", receivedOn = On(-1) });
        await Ok("POST", "receipts", owner, new { residentId = resident, amount = 50, method = "Cash", receivedOn = On(0) });
        foreach (var channels in new[] { null, new[] { "InApp" } })
        {
            Assert.Equal(204, await Status("PUT", "automations/daily-summary", owner, new { enabled = true, email = true, channels }));
            Assert.Equal(204, await Status("POST", "automations/daily-summary/run", owner));
            var text = Queue().Last().Body;
            Assert.Contains("700.00", text);
            Assert.DoesNotContain("750.00", text);
            Database(db => db.AutomationRuns.IgnoreQueryFilters().ExecuteDelete());
        }
    }

    [Fact]
    public async Task OneBusyBusinessDoesNotHoldUpTheMessagesOfAnother()
    {
        var mail = new Provider();
        using var server = Connected(mail: mail);
        var (busy, quiet) = (await OwnerToken(), await OwnerToken());
        await NewProperty(busy); await NewProperty(quiet);
        var start = DateTimeOffset.UtcNow.AddMinutes(-9);
        void Add(string owner, string to, int count, int minutes) => Database(db =>
        {
            db.NotificationDeliveries.AddRange(Enumerable.Range(0, count).Select(i => new NotificationDelivery { TenantId = TenantOf(owner), Channel = "Email", Recipient = to, Subject = "S", Body = "B", NextAttemptAt = start.AddMinutes(minutes).AddSeconds(i), DedupeKey = $"{to}:{i}" }));
            return db.SaveChanges();
        });
        Add(busy, "many@example.test", 130, 0);
        Add(quiet, "one@example.test", 1, 5);
        await Dispatch(server);
        // Everything goes out in one pass, and the other business does not wait for the whole broadcast.
        Assert.Equal(131, mail.Calls.Count);
        Assert.InRange(mail.Calls.ToList().FindIndex(c => c.Body.Contains("one@example.test")), 0, 20);
    }

    [Fact]
    public async Task AWhatsAppMessageThatMayHaveArrivedIsNotSentAgainByItself()
    {
        var meta = new Provider((_, _) => throw new TaskCanceledException("timed out"));
        using var server = Connected(whatsApp: meta);
        bare = server.CreateClient();
        var (owner, resident, _, property, _) = await House();
        var me = UserOf("resident@neststay.local");
        Database(db => db.Users.IgnoreQueryFilters().Where(u => u.Id == me).ExecuteUpdate(s => s.SetProperty(u => u.PhoneNumberConfirmed, true).SetProperty(u => u.PhoneNumber, "9000000001")));
        Assert.Equal(204, await Status("PUT", "communications/preferences", resident, new { whatsApp = true }));
        await Ok("POST", "communications/broadcast", owner, Notice(property, "Water is off.", ["WhatsApp"]));
        await Dispatch(server);
        await Dispatch(server);
        NotificationDelivery Item() => Queue(me).Single();
        Assert.Single(meta.Calls);
        Assert.Equal("DeadLetter", Item().Status);
        Assert.Contains("may have arrived", Item().Error);

        // The same when the server stopped while it was waiting for the answer.
        void Set(string status, int minutes) { var at = DateTimeOffset.UtcNow.AddMinutes(-minutes); Database(db => db.NotificationDeliveries.IgnoreQueryFilters().ExecuteUpdate(s => s.SetProperty(d => d.Status, status).SetProperty(d => d.Attempts, 1).SetProperty(d => d.NextAttemptAt, at))); }
        Set("Sending", 11);
        await Dispatch(server);
        Assert.Equal((1, "DeadLetter"), (meta.Calls.Count, Item().Status));

        // An answer that cannot be read still means it was accepted.
        meta.Answer = (_, _) => new() { Content = new StringContent("<html>") };
        Assert.Equal(1, (int)(await Ok("POST", "automations/deliveries/retry", owner))["sent"]!);
        Assert.Equal((2, "Sent"), (meta.Calls.Count, Item().Status));

        // Trying again leaves out what is too old to be true.
        Set("Blocked", 0);
        Database(db => db.NotificationDeliveries.IgnoreQueryFilters().ExecuteUpdate(s => s.SetProperty(d => d.CreatedAt, DateTimeOffset.UtcNow.AddDays(-4))));
        Assert.Equal(0, (int)(await Ok("POST", "automations/deliveries/retry", owner))["queued"]!);
        Assert.Equal((2, "Suppressed"), (meta.Calls.Count, Item().Status));
    }

    [Fact]
    public async Task ARegularExpenseMissedAtTheEndOfAMonthIsStillFound()
    {
        var owner = await OwnerToken();
        var tenant = TenantOf(owner);
        Database(db => { db.RecurringExpenses.Add(new RecurringExpense { TenantId = tenant, Category = "Staff salary", Subject = "Cook", Amount = 100, DayOfMonth = 28, StartsOn = new(2027, 1, 10), EndsOn = new(2027, 2, 28) }); return db.SaveChanges(); });
        int[] Due(int year, int month, int day) => Database(db => BookService.DueWorkspaces(db, new DateOnly(year, month, day)).ToArray());
        Assert.Equal((0, 1, 1, 1, 0), (Due(2027, 1, 27).Length, Due(2027, 1, 28).Length, Due(2027, 2, 1).Length, Due(2027, 3, 3).Length, Due(2027, 5, 1).Length));
        var id = Database(db => db.RecurringExpenses.IgnoreQueryFilters().Single().Id);
        void Done(string month) => Database(db => { var record = new OperationalRecord { TenantId = tenant, Module = "expenses", Status = "Recorded", DataJson = "{}" }; db.Records.Add(record); db.SaveChanges(); db.BookEntries.Add(new BookEntry { TenantId = tenant, RecordId = record.Id, Direction = "Expense", Amount = 100, RecurrenceKey = $"rec:{id}:{month}" }); return db.SaveChanges(); });
        Done("2027-01");
        Assert.Equal((0, 1), (Due(2027, 2, 1).Length, Due(2027, 3, 3).Length));
        Done("2027-02");
        Assert.Empty(Due(2027, 3, 3));
    }

    [Fact]
    public async Task ImportsExplainANameThatTwoPlacesShare()
    {
        var owner = await OwnerToken();
        var property = await NewProperty(owner, "Palm Court");
        Assert.Equal(409, await Status("POST", "properties", owner, new { name = "palm court", location = "City", gender = "Men" }));
        await NewRoom(owner, property, "A1");
        Assert.Equal(409, await Status("POST", "rooms", owner, new { propertyId = property, number = "a1", floor = 1, capacity = 1, rent = 1, isAc = false }));
        var other = await NewProperty(owner, "Other");
        Assert.Equal(409, await Status("PATCH", $"admin/properties/{other}", owner, new { name = "PALM COURT", location = "City", gender = "Men" }));
        // SQL Server never accepted both. On PostgreSQL an older record can be there.
        if (Database(db => db.Database.IsSqlServer())) return;
        Database(db => db.Properties.IgnoreQueryFilters().Where(p => p.Id == other).ExecuteUpdate(s => s.SetProperty(p => p.Name, "palm court")));
        var preview = await Preview(owner, "rooms", Sheet(["Property", "Room number", "Floor", "Beds", "Rent"], ["Palm Court", "9", 1, 2, 5000]));
        Assert.Contains("Two properties are called", preview.ToJsonString());
    }

    [Fact]
    public async Task AnArchivedBusinessNoLongerCountsAsRevenue()
    {
        var bank = new TestBank();
        using var server = Selling(bank);
        var platform = await PlatformToken();
        var plan = await NewPlan(platform, "steady", Terms(monthly: 1000));
        var owner = await OwnerToken();
        await Buy(bank, owner, plan);
        var tenant = TenantOf(owner);
        async Task<(decimal, int, int)> Now() { var view = await Ok("GET", "super-admin/analytics", platform); return ((decimal)view["mrr"]!, (int)view["paying"]!, (int)view["lostCustomers"]!); }
        Assert.Equal((1000m, 1, 0), await Now());
        Assert.Equal(204, await Status("POST", $"super-admin/businesses/{tenant}/archive", platform, new { reason = "Left" }));
        Assert.Equal((0m, 0, 1), await Now());
        Assert.Equal(204, await Status("POST", $"super-admin/businesses/{tenant}/reactivate", platform, new { reason = "Back" }));
        Assert.Equal((1000m, 1), ((await Now()).Item1, (await Now()).Item2));
    }

    [Fact]
    public async Task AnUploadedFileThatNobodyConfirmedIsNotKept()
    {
        var owner = await OwnerToken();
        var preview = await Preview(owner, "properties", Sheet(["Hostel", "Area", "Category"], ["Private Person House", "X", "Mens"]));
        async Task Pass() { using var scope = api.Services.CreateScope(); await scope.ServiceProvider.GetRequiredService<PlatformPass>().RunAll(default, everything: true); }
        string Rows() => Database(db => db.ImportBatches.IgnoreQueryFilters().Single().RowsJson);
        await Pass();
        Assert.Contains("Private Person House", Rows());
        Database(db => db.ImportBatches.IgnoreQueryFilters().ExecuteUpdate(s => s.SetProperty(b => b.CreatedAt, DateTimeOffset.UtcNow.AddDays(-8))));
        await Pass();
        Assert.Equal("[]", Rows());
        Assert.Equal(409, await Status("POST", $"imports/{preview["id"]}/confirm", owner, new { }));
    }
}
