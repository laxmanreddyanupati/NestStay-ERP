using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NestStay.Api.Modules.Automation;

// Complaints, tasks, schedules, cleaning, laundry, visitors and staff.
public partial class Workflows
{
    // The demo workspace: its owner, and a resident who can sign in.
    async Task<(string Owner, string Resident, int Id, int Property, int Room)> House()
    {
        string owner = await TokenFor("owner@neststay.local"), resident = await ResidentToken();
        var home = Database(db => db.Residents.IgnoreQueryFilters().Where(r => r.Email == "resident@neststay.local").Select(r => new { r.Id, r.RoomId, r.Room!.PropertyId }).Single());
        return (owner, resident, home.Id, home.PropertyId, home.RoomId!.Value);
    }

    // Switches an automation on and runs it now, as if its next window had come.
    async Task<string> Auto(string owner, string key)
    {
        Assert.Equal(204, await Status("PUT", $"automations/{key}", owner, new { enabled = true }));
        Database(db => db.AutomationRuns.IgnoreQueryFilters().Where(r => r.Key == key).ExecuteDelete());
        Assert.Equal(204, await Status("POST", $"automations/{key}/run", owner));
        var run = (await Ok("GET", $"automations/runs?page=1&search={key}", owner))["items"]![0]!;
        Assert.Equal("Succeeded", run["status"]!.ToString());
        return run["summary"]!.ToString();
    }
    static async Task<string> Message(HttpResponseMessage response) => JsonNode.Parse(await response.Content.ReadAsStringAsync())!["message"]!.ToString();
    async Task<List<string>> NoticesFor(string token) => (await Ok("GET", "notifications/mine", token))["items"]!.AsArray().Select(n => n!["title"]!.ToString()).ToList();
    static object Person(int property, string name, int? user = null, string[]? skills = null, string[]? daysOff = null, decimal salary = 12000) => new { propertyId = property, name, designation = "Technician", phone = "9000000001", salary, userId = user, skills, daysOff };
    async Task Rules(string owner, int property, object? visits = null, object? meals = null, object? laundry = null) =>
        await Ok("PUT", $"operations/rules/{property}", owner, new { visits = visits ?? new { opensAt = "00:00", closesAt = "23:59" }, meals = meals ?? new { }, laundry = laundry ?? new { } });

    [Fact]
    public async Task ComplaintsGoToSomebodyWhoCanAndAreClosedByTheResident()
    {
        var (owner, resident, id, property, room) = await House();
        var other = await NewProperty(owner);
        var (plumber, second, away, elsewhere) = (await Staff(owner, "MaintenanceStaff", property), await Staff(owner, "MaintenanceStaff", property), await Staff(owner, "MaintenanceStaff", property), await Staff(owner, "MaintenanceStaff", other));
        await Ok("POST", "team", owner, Person(property, "Pipe", plumber.Id, ["Plumbing"]));
        await Ok("POST", "team", owner, Person(property, "Wire", second.Id, ["Electrical"]));
        await Ok("POST", "team", owner, Person(property, "Gone", away.Id, ["Plumbing"], [DateOnly.Parse(today).DayOfWeek.ToString()]));
        Assert.Equal(204, await Status("PUT", "automations/maintenance-assignment", owner, new { enabled = true }));

        async Task<int> Raise(object data) => (int)(await Ok("POST", "resident/requests/complaints", resident, new { data }))["id"]!;
        var leak = await Raise(new { subject = "Tap leaks", priority = "Emergency", details = "Water on the floor", category = "Plumbing", subcategory = "Leak", attachment = Convert.ToBase64String(RoomPhoto), attachmentType = "image/jpeg", attachmentName = "leak.jpg" });
        var ticket = await Ok("GET", $"maintenance/{leak}", owner);
        Assert.Equal(("Assigned", plumber.Id, "Emergency"), (ticket["status"]!.ToString(), (int)ticket["assigneeUserId"]!, ticket["priority"]!.ToString()));
        Assert.Equal(Database(db => db.Rooms.IgnoreQueryFilters().Single(r => r.Id == room).Number), ticket["room"]!.ToString());
        // An emergency has one hour unless the owner chose otherwise, and the person hears about it.
        Assert.InRange((DateTimeOffset.Parse(ticket["dueAt"]!.ToString()) - DateTimeOffset.UtcNow).TotalMinutes, 50, 61);
        Assert.Contains("Emergency priority request", await NoticesFor(plumber.Token));
        Assert.DoesNotContain("Emergency priority request", await NoticesFor(elsewhere.Token));
        Assert.Equal(400, await Status("POST", "resident/requests/complaints", resident, new { data = new { subject = "x", priority = "Critical", details = "x" } }));

        // Somebody else takes over. People of another property cannot.
        Assert.Equal(400, await Status("POST", "work/assign", owner, new { ids = new[] { leak }, userId = elsewhere.Id }));
        Assert.Equal(403, await Status("POST", "work/assign", plumber.Token, new { ids = new[] { leak }, userId = second.Id }));
        await Ok("POST", "work/assign", owner, new { ids = new[] { leak }, userId = second.Id });
        Assert.Equal(second.Id, (int)(await Ok("GET", $"maintenance/{leak}", owner))["assigneeUserId"]!);

        // What staff write to each other stays with them.
        await Ok("POST", $"maintenance/{leak}/notes", second.Token, new { text = "The pipe is old, tell the owner" });
        await Ok("POST", $"maintenance/{leak}/notes", second.Token, new { text = "We are bringing a new tap", showResident = true });
        var seen = (await Ok("GET", $"resident/complaints/{leak}", resident)).ToJsonString();
        Assert.DoesNotContain("pipe is old", seen);
        Assert.Contains("bringing a new tap", seen);

        // Photos before and after. Nobody without access to the request can open them.
        var before = (await Ok("GET", $"maintenance/{leak}/photos", owner))[0]!;
        Assert.Equal("Before", before["stage"]!.ToString());
        var after = (int)(await Ok("POST", $"maintenance/{leak}/photos?stage=After", second.Token, Upload("done.jpg", "image/jpeg", RoomPhoto)))["id"]!;
        Assert.Equal(400, await Status("POST", $"maintenance/{leak}/photos?stage=Later", second.Token, Upload("done.jpg", "image/jpeg", RoomPhoto)));
        Assert.Equal(200, await Status("GET", $"resident/complaints/{leak}/photos/{after}", resident));
        var stranger = await OwnerToken();
        var cook = await Staff(owner, "KitchenManager", property);
        Assert.Equal((404, 404, 403), (await Status("GET", $"maintenance/{leak}/photos/{after}", stranger), await Status("GET", $"maintenance/{leak}/photos/{after}", elsewhere.Token), await Status("GET", $"maintenance/{leak}/photos/{after}", cook.Token)));

        // What it cost: one expense, even when the request is sent twice, and the owner decides because staff cannot spend money.
        object cost = new { description = "New tap", amount = 450, method = "Cash", paidTo = "Hardware shop" };
        var first = await Send("POST", $"work/{leak}/costs", second.Token, cost, "tap-1");
        Assert.Equal(200, (int)first.StatusCode);
        Assert.Equal(200, (int)(await Send("POST", $"work/{leak}/costs", second.Token, cost, "tap-1")).StatusCode);
        var expense = Assert.Single((await Ok("GET", $"work/{leak}/costs", owner))["items"]!.AsArray())!;
        Assert.Equal(("Awaiting approval", 0m), (expense["status"]!.ToString(), (decimal)(await Ok("GET", $"work/{leak}/costs", owner))["total"]!));
        await Ok("PATCH", $"records/expenses/{expense["id"]}", owner, new { status = "Recorded" });
        Assert.Equal(450m, (decimal)(await Ok("GET", $"work/{leak}/costs", owner))["total"]!);

        // Solved, doubted, solved again, confirmed.
        object stars = new { stars = 4, comment = "Quick work" };
        Assert.Equal(409, await Status("POST", $"resident/complaints/{leak}/confirm", resident, stars));
        await Ok("PATCH", $"records/complaints/{leak}", second.Token, new { status = "Resolved", note = "Tap changed" });
        Assert.Contains("Is your problem solved?", await NoticesFor(resident));
        Assert.Equal(204, await Status("POST", $"resident/complaints/{leak}/reopen", resident, new { text = "It drips again" }));
        Assert.Equal("Reopened", (await Ok("GET", $"maintenance/{leak}", owner))["status"]!.ToString());
        await Ok("PATCH", $"records/complaints/{leak}", second.Token, new { status = "Resolved", note = "New washer" });
        Assert.Equal(400, await Status("POST", $"resident/complaints/{leak}/confirm", resident, new { stars = 6 }));
        Assert.Equal(204, await Status("POST", $"resident/complaints/{leak}/confirm", resident, stars));
        ticket = await Ok("GET", $"maintenance/{leak}", owner);
        Assert.Equal(("Closed", 4, "Quick work", 1), (ticket["status"]!.ToString(), (int)ticket["rating"]!, ticket["feedback"]!.ToString(), (int)ticket["reopenedCount"]!));
        Assert.Equal(["Opened", "Assigned automatically", "Photo added", "Assigned", "Note", "Note", "Photo added", "Resolved", "Reopened", "Resolved", "Closed"], ticket["events"]!.AsArray().Select(e => e!["kind"]!.ToString()));
        // A long comment is kept whole with the rating.
        Assert.Equal(204, await Status("POST", $"resident/complaints/{leak}/reopen", resident, new { text = "Once more" }));
        await Ok("PATCH", $"records/complaints/{leak}", owner, new { status = "Resolved" });
        Assert.Equal(204, await Status("POST", $"resident/complaints/{leak}/confirm", resident, new { stars = 5, comment = new string('a', 500) }));
        Assert.Equal(500, (await Ok("GET", $"maintenance/{leak}", owner))["feedback"]!.ToString().Length);
        // Another resident's request does not exist for this one.
        var theirs = (int)(await Ok("POST", "records/complaints", owner, new { propertyId = property, data = new { subject = "Lamp", priority = "Low", details = "x" } }))["id"]!;
        foreach (var (method, path) in new[] { ("GET", ""), ("POST", "/confirm"), ("POST", "/reopen") }) Assert.Equal(404, await Status(method, $"resident/complaints/{theirs}{path}", resident, method == "GET" ? null : new { stars = 1, text = "x" }));
        Assert.Equal(id, Database(db => db.Records.IgnoreQueryFilters().Single(r => r.Id == leak).ResidentId));
    }

    [Fact]
    public async Task LateComplaintsReachTheManagerAndSilentOnesAreClosed()
    {
        var (owner, resident, _, property, _) = await House();
        var manager = await Staff(owner, "Manager", property);
        var complaint = (int)(await Ok("POST", "resident/requests/complaints", resident, new { data = new { subject = "No light", priority = "High", details = "Dark", category = "Electrical" } }))["id"]!;
        async Task<List<string>> Alerts() => (await Ok("GET", $"dashboard/action-center?propertyId={property}", owner))["alerts"]!.AsArray().Select(a => a!["title"]!.ToString()).ToList();
        Assert.Equal("0 request(s) escalated", await Auto(owner, "maintenance-escalation"));
        var late = DateTimeOffset.UtcNow.AddHours(-1);
        Database(db => db.MaintenanceTickets.IgnoreQueryFilters().Where(t => t.RecordId == complaint).ExecuteUpdate(s => s.SetProperty(t => t.DueAt, late)));
        Assert.Equal("1 request(s) escalated", await Auto(owner, "maintenance-escalation"));
        Assert.Equal("0 request(s) escalated", await Auto(owner, "maintenance-escalation"));
        Assert.Single(await NoticesFor(manager.Token), t => t == "Maintenance is running late");
        Assert.Contains("1 maintenance request past its target time", await Alerts());
        Assert.Contains((await Ok("GET", "work?view=overdue", manager.Token))["items"]!.AsArray(), t => (int)t!["id"]! == complaint);

        await Ok("PATCH", $"records/complaints/{complaint}", manager.Token, new { status = "Resolved" });
        Assert.DoesNotContain("1 maintenance request past its target time", await Alerts());
        Assert.Equal("0 complaint(s) closed", await Auto(owner, "complaint-closing"));
        var old = DateTimeOffset.UtcNow.AddDays(-8);
        Database(db => db.MaintenanceTickets.IgnoreQueryFilters().Where(t => t.RecordId == complaint).ExecuteUpdate(s => s.SetProperty(t => t.ResolvedAt, old)));
        Assert.Equal("1 complaint(s) closed", await Auto(owner, "complaint-closing"));
        var closed = await Ok("GET", $"resident/complaints/{complaint}", resident);
        Assert.Equal(("Closed", true, null), (closed["status"]!.ToString(), (bool)closed["canReopen"]!, closed["rating"]?.ToString()));
        // After a week it is a new problem.
        Database(db => db.MaintenanceTickets.IgnoreQueryFilters().Where(t => t.RecordId == complaint).ExecuteUpdate(s => s.SetProperty(t => t.ClosedAt, old)));
        Assert.Equal(409, await Status("POST", $"resident/complaints/{complaint}/reopen", resident, new { text = "Again" }));
    }

    [Fact]
    public async Task ServicingIsCreatedWhenDueAndNeedsItsChecklistPhotoAndApproval()
    {
        var owner = await OwnerToken();
        var property = await NewProperty(owner);
        var worker = await Staff(owner, "MaintenanceStaff", property);
        var asset = (int)(await Ok("POST", "assets", owner, new { propertyId = property, name = "Office AC", category = "Air conditioner", cost = 32000, warrantyUntil = On(10), amcUntil = On(20) }))["id"]!;
        object Plan(object more) => new { module = "servicing", propertyId = property, title = "AC service", category = "Cooling", assetId = asset, nextOn = On(3), frequency = "Quarterly", leadDays = 3, checklist = new[] { "Clean the filter", "Check the gas" }, requiresPhoto = true, requiresApproval = true, estimatedCost = 800, priority = "High" };
        var schedule = (int)(await Ok("POST", "schedules", owner, Plan(0)))["id"]!;
        Assert.Equal(400, await Status("POST", "schedules", owner, new { module = "servicing", propertyId = property, title = "x", nextOn = On(-1), frequency = "Monthly" }));
        Assert.Equal(400, await Status("POST", "schedules", owner, new { module = "servicing", propertyId = property, title = "x", nextOn = On(1), frequency = "Sometimes" }));
        Assert.Equal(403, await Status("POST", "schedules", worker.Token, Plan(0)));

        // Three days ahead, once, however often or however many times at the same moment it runs.
        Assert.Equal("1 task(s) created, 0 overdue", await Auto(owner, "service-schedules"));
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Send("POST", "schedules/generate", owner, new { propertyId = property })));
        var task = Assert.Single((await Ok("GET", "work?module=servicing", owner))["items"]!.AsArray())!;
        var id = (int)task["id"]!;
        Assert.Equal((worker.Id, "High", 2), ((int)task["assigneeUserId"]!, task["priority"]!.ToString(), (int)task["steps"]!));
        Assert.Equal(Day(3).AddMonths(3).ToString("yyyy-MM-dd"), (await Ok("GET", "schedules", owner))["items"]![0]!["nextOn"]!.ToString());
        // While it is open, the next one is not created. Due tomorrow, so that the result does not depend on the hour.
        Database(db => db.WorkSchedules.IgnoreQueryFilters().Where(s => s.Id == schedule).ExecuteUpdate(s => s.SetProperty(x => x.NextOn, Day(1))));
        Assert.Equal("0 task(s) created, 0 overdue", await Auto(owner, "service-schedules"));

        Task<HttpResponseMessage> Finish(string token) => Send("PATCH", $"records/servicing/{id}", token, new { status = "Completed", note = "Gas is fine" });
        Assert.Contains("checklist", await Message(await Finish(worker.Token)));
        foreach (var step in new[] { 0, 1 }) await Ok("POST", $"work/{id}/check", worker.Token, new { index = step });
        Assert.Equal(400, await Status("POST", $"work/{id}/check", worker.Token, new { index = 2 }));
        Assert.Contains("photo", await Message(await Finish(worker.Token)));
        await Ok("POST", $"work/{id}/photos?stage=Before", worker.Token, Upload("a.jpg", "image/jpeg", RoomPhoto));
        Assert.Equal(409, (int)(await Finish(worker.Token)).StatusCode);
        var photo = (int)(await Ok("POST", $"work/{id}/photos?stage=After", worker.Token, Upload("b.jpg", "image/jpeg", RoomPhoto)))["id"]!;
        await Ok("POST", $"work/{id}/costs", owner, new { description = "Gas", amount = 750, method = "Cash" });
        Assert.Equal("Awaiting approval", JsonNode.Parse(await (await Finish(worker.Token)).Content.ReadAsStringAsync())!["status"]!.ToString());
        Assert.Equal(403, (int)(await Finish(worker.Token)).StatusCode);
        Assert.Equal(200, (int)(await Finish(owner)).StatusCode);
        var done = await Ok("GET", $"work/{id}", owner);
        Assert.Equal(("Completed", today), (done["status"]!.ToString(), (await Ok("GET", "schedules", owner))["items"]![0]!["lastOn"]!.ToString()));

        // The asset remembers, and the cost is counted once.
        var history = await Ok("GET", $"assets/{asset}", owner);
        Assert.Contains(history["events"]!.AsArray(), e => e!["kind"]!.ToString() == "Service" && (decimal)e["cost"]! == 750);
        Assert.Equal(750m, (decimal)history["spent"]!);
        Assert.Equal("1 task(s) created, 0 overdue", await Auto(owner, "service-schedules"));
        Assert.Equal(("1 asset(s)", "1 asset(s)"), (await Auto(owner, "warranty-expiry"), await Auto(owner, "amc-expiry")));

        // A photo belongs to the people who may see the task.
        var (security, stranger) = (await Staff(owner, "SecurityStaff", property), await OwnerToken());
        Assert.Equal((200, 403, 404), (await Status("GET", $"work/{id}/photos/{photo}", worker.Token), await Status("GET", $"work/{id}/photos/{photo}", security.Token), await Status("GET", $"work/{id}/photos/{photo}", stranger)));
        // A paused schedule creates nothing.
        Assert.Equal(204, await Status("POST", $"schedules/{schedule}/active", owner, new { on = false }));
        Database(db => db.WorkItems.IgnoreQueryFilters().ExecuteUpdate(s => s.SetProperty(x => x.CompletedAt, DateTimeOffset.UtcNow)));
        Assert.Equal("0 task(s) created, 0 overdue", await Auto(owner, "service-schedules"));
    }

    [Fact]
    public async Task CleaningRepeatsFromThePropertysOwnPlan()
    {
        var (owner, resident, _, property, _) = await House();
        var cleaner = await Staff(owner, "HousekeepingStaff", property);
        var rooms = Database(db => db.Rooms.IgnoreQueryFilters().Count(r => r.PropertyId == property && !r.IsArchived));
        var added = (int)(await Ok("POST", "schedules/cleaning-plan", owner, new { propertyId = property }))["added"]!;
        Assert.True(added >= 5);
        Assert.Equal(0, (int)(await Ok("POST", "schedules/cleaning-plan", owner, new { propertyId = property }))["added"]!);
        // Rooms and bathrooms once for each room, the rest once.
        Database(db => db.WorkSchedules.IgnoreQueryFilters().ExecuteUpdate(s => s.SetProperty(x => x.NextOn, Day(0))));
        Assert.StartsWith($"{added - 2 + 2 * rooms} task(s) created", await Auto(owner, "housekeeping-tasks"));
        // The rest of this test should not depend on the hour it runs at.
        var later = DateTimeOffset.UtcNow.AddDays(1);
        Database(db => db.WorkItems.IgnoreQueryFilters().ExecuteUpdate(s => s.SetProperty(w => w.DueAt, later).SetProperty(w => w.MissedAt, (DateTimeOffset?)null)));
        Assert.Equal("0 task(s) created, 0 missed", await Auto(owner, "housekeeping-tasks"));
        var day = (await Ok("GET", $"work/calendar?module=housekeeping&propertyId={property}&from={today}&to={On(1)}", cleaner.Token)).AsArray();
        Assert.Equal(added - 2 + 2 * rooms, day[0]!["tasks"]!.AsArray().Count);
        Assert.Contains("Room cleaning, every room", day[1]!["planned"]!.AsArray().Select(p => p!.ToString()));
        Assert.All((await Ok("GET", "work?module=housekeeping&pageSize=100", owner))["items"]!.AsArray(), t => Assert.Equal(cleaner.Id, (int)t!["assigneeUserId"]!));

        // Yesterday's cleaning that nobody did is reported once.
        var task = (await Ok("GET", "work?module=housekeeping&pageSize=100", cleaner.Token))["items"]!.AsArray().First(t => t!["title"]!.ToString() == "Common areas")!;
        var late = DateTimeOffset.UtcNow.AddHours(-20);
        Database(db => db.WorkItems.IgnoreQueryFilters().Where(w => w.RecordId == (int)task["id"]!).ExecuteUpdate(s => s.SetProperty(w => w.DueAt, late)));
        Assert.EndsWith("1 missed", await Auto(owner, "housekeeping-tasks"));
        Assert.EndsWith("0 missed", await Auto(owner, "housekeeping-tasks"));
        foreach (var step in new[] { 0, 1, 2 }) await Ok("POST", $"work/{task["id"]}/check", cleaner.Token, new { index = step });
        await Ok("PATCH", $"records/housekeeping/{task["id"]}", cleaner.Token, new { status = "Completed" });

        // A resident asks, the cleaner does it, the resident rates it once it is done.
        var asked = (int)(await Ok("POST", "resident/requests/housekeeping", resident, new { data = new { subject = "Clean my room", date = today, details = "After ten" } }))["id"]!;
        Assert.Equal(cleaner.Id, (int)(await Ok("GET", $"work/{asked}", cleaner.Token))["assigneeUserId"]!);
        Assert.Equal(409, await Status("POST", $"resident/services/{asked}/rating", resident, new { stars = 5 }));
        await Ok("PATCH", $"records/housekeeping/{asked}", cleaner.Token, new { status = "Completed" });
        Assert.Equal(204, await Status("POST", $"resident/services/{asked}/rating", resident, new { stars = 5, comment = "Spotless" }));
        Assert.Equal(404, await Status("POST", $"resident/services/{task["id"]}/rating", resident, new { stars = 1 }));
        var report = await Ok("GET", $"operations/reports/housekeeping?propertyId={property}&from={today}&to={today}", owner);
        Assert.Equal((added - 1 + 2 * rooms, 2, 0, 5m), ((int)report["rows"]![0]![1]!, (int)report["rows"]![0]![2]!, (int)report["rows"]![0]![3]!, (decimal)report["rows"]![0]![6]!));
    }

    [Fact]
    public async Task LaundryIsCountedChargedOnceAndReturned()
    {
        var (owner, resident, id, property, _) = await House();
        var cleaner = await Staff(owner, "HousekeepingStaff", property);
        await Rules(owner, property, laundry: new { charged = true, freePieces = 5, piecePrice = 10, prices = new Dictionary<string, decimal> { ["Blankets"] = 60 }, deliveryDays = 2 });
        object[] clothes = [new { category = "Shirts", count = 8 }, new { category = "Blankets", count = 1 }];
        Assert.Equal(400, await Status("POST", "resident/laundry", resident, new { items = new[] { new { category = "Spaceships", count = 1 } }, pickupOn = today }));
        Assert.Equal(400, await Status("POST", "resident/laundry", resident, new { items = Array.Empty<object>(), pickupOn = today }));
        var order = (int)(await Ok("POST", "resident/laundry", resident, new { items = clothes, pickupOn = today, note = "Cold wash" }))["id"]!;
        // Five shirts are free this month, three are not, and the blanket has its own price.
        Assert.Equal(90m, (decimal)(await Ok("GET", $"laundry/{order}", cleaner.Token))["charge"]!);
        await Ok("PUT", $"laundry/{order}/items", cleaner.Token, new { items = new[] { new { category = "Shirts", count = 7 }, new { category = "Blankets", count = 1 } } });
        Assert.Equal(409, await Status("POST", $"resident/laundry/{order}/problem", resident, new { kind = "Missing", pieces = 1, note = "x" }));
        foreach (var status in new[] { "Accepted", "Collected", "Washing", "Ready", "Delivered" }) await Ok("PATCH", $"records/laundry/{order}", cleaner.Token, new { status });
        Assert.Equal(400, await Status("PATCH", $"records/laundry/{order}", cleaner.Token, new { status = "Washing" }));
        Assert.Equal(409, await Status("PUT", $"laundry/{order}/items", cleaner.Token, new { items = clothes }));
        var view = await Ok("GET", $"resident/laundry/{order}", resident);
        Assert.Equal(("Delivered", 80m, true, Day(2).ToString("yyyy-MM-dd")), (view["status"]!.ToString(), (decimal)view["charge"]!, (bool)view["charged"]!, view["deliverOn"]!.ToString()));
        // One charge, waiting for the next rent invoice.
        var charge = Assert.Single(Database(db => db.BillingItems.IgnoreQueryFilters().Where(i => i.ResidentId == id && i.Description.StartsWith("Laundry")).ToList()));
        Assert.Equal((80m, null), (charge.Amount, charge.InvoiceId));
        var titles = await NoticesFor(resident);
        foreach (var title in new[] { "accepted", "picked up", "being washed", "ready", "delivered" }) Assert.Single(titles, t => t.Contains(title));

        Assert.Equal(400, await Status("POST", $"resident/laundry/{order}/problem", resident, new { kind = "Missing", pieces = 20, note = "x" }));
        Assert.Equal(204, await Status("POST", $"resident/laundry/{order}/problem", resident, new { kind = "Missing", pieces = 1, note = "Blue shirt" }));
        Assert.Equal(204, await Status("POST", $"laundry/{order}/answer", cleaner.Token, new { text = "Found, we will bring it" }));
        Assert.Equal("Found, we will bring it", (await Ok("GET", $"resident/laundry/{order}", resident))["problemAnswer"]!.ToString());
        // The older way of asking still works, and only before the clothes leave can it be cancelled.
        var plain = (int)(await Ok("POST", "resident/requests/laundry", resident, new { data = new { subject = "Towels", date = today, details = "Two" } }))["id"]!;
        await Ok("PATCH", $"records/laundry/{plain}", cleaner.Token, new { status = "Accepted" });
        Assert.Equal(409, await Status("PATCH", $"records/laundry/{plain}", cleaner.Token, new { status = "Collected" }));
        await Ok("PATCH", $"records/laundry/{plain}", cleaner.Token, new { status = "Cancelled" });
        var due = (int)(await Ok("POST", "resident/laundry", resident, new { items = clothes, pickupOn = today }))["id"]!;
        await Ok("PATCH", $"records/laundry/{due}", cleaner.Token, new { status = "Collected" });
        Database(db => db.LaundryOrders.IgnoreQueryFilters().Where(l => l.RecordId == due).ExecuteUpdate(s => s.SetProperty(l => l.DeliverOn, Day(0))));
        Assert.Equal("1 request(s) to return", await Auto(owner, "laundry-reminders"));
    }

    [Fact]
    public async Task AVisitorPassWorksOnceAndOnlyInItsTime()
    {
        var (owner, resident, _, property, _) = await House();
        var (guard, desk, otherGuard) = (await Staff(owner, "SecurityStaff", property), await Staff(owner, "Receptionist", property), await Staff(owner, "SecurityStaff", await NewProperty(owner)));
        await Rules(owner, property);
        async Task<int> Announce(string name) => (int)(await Ok("POST", "resident/requests/visitors", resident, new { data = new { name, phone = "9000011111", date = today, purpose = "Family" } }))["id"]!;
        Task<int> Move(int id, string token, string status) => Status("PATCH", $"records/visitors/{id}", token, new { status });
        async Task<string> Code(int id) => (await Ok("GET", $"resident/visitors/{id}", resident))["code"]!.ToString();
        Task<JsonNode> Look(string code, string? token = null) => Ok("GET", $"gate/pass?code={code}", token ?? guard.Token);

        var mother = await Announce("Mother");
        var code = await Code(mother);
        Assert.Contains("not been approved", (await Look(code))["problem"]!.ToString());
        // This property wants a manager or reception to agree, so the gate cannot.
        Assert.Equal((403, 400), (await Move(mother, guard.Token, "Approved"), await Move(mother, guard.Token, "Checked in")));
        Assert.Equal(200, await Move(mother, desk.Token, "Approved"));
        Assert.Null((await Look(code))["problem"]);
        Assert.Equal((404, 404, 403), (await Status("GET", $"gate/pass?code={code}", otherGuard.Token), await Status("GET", $"gate/pass?code={code}", await OwnerToken()), await Status("GET", $"gate/pass?code={code}", resident)));
        // Two guards scan at the same moment: one of them lets her in.
        var codes = Codes(await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Send("PATCH", $"records/visitors/{mother}", guard.Token, new { status = "Checked in" }))));
        Assert.Single(codes, c => c == 200);
        Assert.Contains("already used", (await Look(code))["problem"]!.ToString());
        Assert.Single((await Ok("GET", $"gate?propertyId={property}", guard.Token))["items"]!.AsArray());

        // She stays past closing time. The people who should know are told once.
        var past = DateTimeOffset.UtcNow.AddMinutes(-5);
        Database(db => db.VisitorPasses.IgnoreQueryFilters().Where(p => p.RecordId == mother).ExecuteUpdate(s => s.SetProperty(p => p.ValidUntil, past)));
        Assert.Equal("0 pass(es) expired, 1 overstaying", await Auto(owner, "visitor-overstay"));
        Assert.Equal("0 pass(es) expired, 0 overstaying", await Auto(owner, "visitor-overstay"));
        Assert.Contains("Visitors have not left", await NoticesFor(guard.Token));
        Assert.Single((await Ok("GET", "gate?view=overstay", guard.Token))["items"]!.AsArray());
        Assert.Equal(200, await Move(mother, guard.Token, "Checked out"));
        Assert.Contains("cannot be used again", (await Look(code))["problem"]!.ToString());

        // Cancelled and expired passes open nothing.
        var (cancelled, expired) = (await Announce("Friend"), await Announce("Cousin"));
        foreach (var id in new[] { cancelled, expired }) Assert.Equal(200, await Move(id, desk.Token, "Approved"));
        Assert.Equal(204, await Status("POST", $"resident/visitors/{cancelled}/answer", resident, new { approve = false }));
        Assert.Equal(400, await Move(cancelled, guard.Token, "Checked in"));
        Database(db => db.VisitorPasses.IgnoreQueryFilters().Where(p => p.RecordId == expired).ExecuteUpdate(s => s.SetProperty(p => p.ValidUntil, past)));
        Assert.Equal(409, await Move(expired, guard.Token, "Checked in"));
        Assert.Equal("1 pass(es) expired, 0 overstaying", await Auto(owner, "visitor-overstay"));
        Assert.Contains("expired", (await Look(await Code(expired)))["problem"]!.ToString());
        Assert.Equal(409, await Status("POST", $"resident/visitors/{expired}/answer", resident, new { approve = false }));

        // Somebody arrives unannounced at a property that asks the resident first.
        await Rules(owner, property, visits: new { hostApproval = true, managerApproval = false, opensAt = "00:00", closesAt = "23:59" });
        var host = (int)(await DemoResident(owner))["id"]!;
        async Task<int> Knock(string name) => (int)(await Ok("POST", "records/visitors", guard.Token, new { propertyId = property, residentId = host, data = new { name, phone = "9000022222", date = today, resident = "Demo" } }))["id"]!;
        var (known, unknown) = (await Knock("Classmate"), await Knock("Salesman"));
        Assert.Equal(409, await Move(known, guard.Token, "Approved"));
        Assert.Contains("Somebody is here for you", await NoticesFor(resident));
        Assert.Equal(204, await Status("POST", $"resident/visitors/{known}/answer", resident, new { approve = true }));
        Assert.Equal(200, await Move(known, guard.Token, "Checked in"));
        Assert.Equal(204, await Status("POST", $"resident/visitors/{unknown}/answer", resident, new { approve = false }));
        Assert.Equal("Rejected", (await Ok("GET", $"resident/visitors/{unknown}", resident))["status"]!.ToString());
        Assert.Equal(404, await Status("GET", "resident/visitors/999999", resident));
    }

    [Fact]
    public async Task StaffHaveShiftsAttendanceLeaveAndOneSalaryAMonth()
    {
        var owner = await OwnerToken();
        var property = await NewProperty(owner);
        var (worker, manager) = (await Staff(owner, "MaintenanceStaff", property), await Staff(owner, "Manager", property));
        Assert.False((bool)(await Ok("GET", "my-work", worker.Token))["linked"]!);
        Assert.Equal(409, await Status("POST", "my-work/check-in", worker.Token));
        var shift = (int)(await Ok("POST", "team/shifts", owner, new { name = "Day", startsAt = "09:00", endsAt = "18:00" }))["id"]!;
        Assert.Equal(400, await Status("POST", "team/shifts", owner, new { name = "Odd", startsAt = "25:00", endsAt = "18:00" }));
        object Ravi(decimal salary) => new { propertyId = property, name = "Ravi", designation = "Technician", phone = "9000000009", salary, userId = worker.Id, email = "ravi@example.test", shiftId = shift, daysOff = new[] { "Sunday" }, skills = new[] { "Electrical" } };
        var ravi = (int)(await Ok("POST", "team", manager.Token, Ravi(15000)))["id"]!;
        Assert.Equal(409, await Status("POST", "team", owner, Person(property, "Twin", worker.Id)));
        Assert.Equal(403, await Status("GET", "team", worker.Token));

        // In, out, and not twice.
        Assert.Equal(409, await Status("POST", "my-work/check-out", worker.Token));
        await Ok("POST", "my-work/check-in", worker.Token);
        Assert.Equal(409, await Status("POST", "my-work/check-in", worker.Token));
        await Ok("POST", "my-work/check-out", worker.Token);
        Assert.Equal("Present", (await Ok("GET", $"team/attendance?propertyId={property}", owner))[0]!["status"]!.ToString());
        Assert.Equal(204, await Status("PUT", "team/attendance", owner, new { date = On(-1), people = new[] { new { staffId = ravi, status = "Half day" } } }));
        Assert.Equal(400, await Status("PUT", "team/attendance", owner, new { date = On(1), people = new[] { new { staffId = ravi, status = "Present" } } }));

        // Leave is decided by somebody else, and work goes to other people meanwhile.
        var leave = (int)(await Ok("POST", "my-work/leave", worker.Token, new { fromOn = On(1), toOn = On(2), reason = "Wedding" }))["id"]!;
        Assert.Equal(409, await Status("POST", "my-work/leave", worker.Token, new { fromOn = On(2), toOn = On(3), reason = "More" }));
        Assert.Contains("A leave request", await NoticesFor(manager.Token));
        Assert.Equal(204, await Status("POST", $"team/leave/{leave}/decision", manager.Token, new { approve = true, note = "Enjoy" }));
        Assert.Equal(409, await Status("POST", $"team/leave/{leave}/decision", manager.Token, new { approve = false }));
        await Ok("POST", "schedules", owner, new { module = "servicing", propertyId = property, title = "Lift service", category = "Safety", nextOn = On(1), frequency = "Monthly", leadDays = 2, assigneeUserId = worker.Id, professionalOnly = true });
        await Auto(owner, "service-schedules");
        Assert.Null((await Ok("GET", "work?module=servicing", owner))["items"]![0]!["assigneeUserId"]);
        Assert.Equal(204, await Status("POST", $"my-work/leave/{leave}/cancel", worker.Token));

        // One salary for a month. A cancelled one can be paid again.
        var month = today[..7];
        object pay = new { month, method = "Bank transfer", additions = 500, deductions = 1000, note = "Advance returned" };
        var paid = Codes(await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Send("POST", $"team/{ravi}/salaries", owner, pay))));
        Assert.Equal([200, 409, 409, 409], paid);
        var row = (await Ok("GET", $"team/salaries?month={month}&propertyId={property}", owner))[0]!;
        Assert.Equal(("Paid", 14500m, 1), (row["status"]!.ToString(), (decimal)row["paid"]!, (int)row["present"]!));
        Assert.Equal(1, (int)(await Ok("GET", $"team/salaries?month={On(-1)[..7]}&propertyId={property}", owner))[0]!["halfDays"]!);
        var expense = Assert.Single((await Ok("GET", $"records/expenses?propertyId={property}&page=1", owner))["items"]!.AsArray())!;
        Assert.Equal(("Salaries", "14500"), (expense["data"]!["category"]!.ToString(), expense["data"]!["amount"]!.ToString()));
        Assert.Equal(400, await Status("POST", $"team/{ravi}/salaries", owner, new { month = Day(40).ToString("yyyy-MM"), method = "Cash" }));
        await Ok("PATCH", $"records/expenses/{expense["id"]}", owner, new { status = "Cancelled" });
        Assert.Equal("Not paid", (await Ok("GET", $"team/salaries?month={month}", owner))[0]!["status"]!.ToString());
        Assert.Equal(200, await Status("POST", $"team/{ravi}/salaries", owner, pay));
        Assert.Equal(2, (await Ok("GET", $"team/{ravi}/salaries", owner)).AsArray().Count);
    }

    [Fact]
    public async Task TasksArePrivateToTheirPersonAndHandedOutTogether()
    {
        var owner = await OwnerToken();
        var (property, other) = (await NewProperty(owner), await NewProperty(owner));
        var (cook, guard, warden) = (await Staff(owner, "KitchenManager", property), await Staff(owner, "SecurityStaff", property), await Staff(owner, "Warden", property));
        async Task<int> Task_(string subject, string priority, int at, DateOnly on) => (int)(await Ok("POST", "records/tasks", owner, new { propertyId = at, data = new { subject, priority, date = on.ToString("yyyy-MM-dd") } }))["id"]!;
        int[] ids = [await Task_("Count the plates", "Low", property, Day(0)), await Task_("Order gas", "Emergency", property, Day(2)), await Task_("Old one", "High", property, Day(-3))];
        var elsewhere = await Task_("Far away", "Low", other, Day(0));
        Assert.Equal(400, await Status("POST", "work/assign", owner, new { ids = new[] { ids[0], elsewhere }, userId = cook.Id }));
        Assert.Equal(3, (int)(await Ok("POST", "work/assign", warden.Token, new { ids, userId = cook.Id }))["assigned"]!);
        async Task<List<int>> List(string token, string query) => (await Ok("GET", "work?" + query, token))["items"]!.AsArray().Select(t => (int)t!["id"]!).ToList();
        Assert.Equal(ids.Order(), (await List(cook.Token, "view=open")).Order());
        Assert.Empty(await List(guard.Token, "view=open"));
        Assert.Equal((404, 404), (await Status("GET", $"work/{ids[0]}", guard.Token), await Status("PATCH", $"records/tasks/{ids[0]}", guard.Token, new { status = "Completed" })));
        var later = DateTimeOffset.UtcNow.AddHours(3);
        Database(db => db.WorkItems.IgnoreQueryFilters().Where(w => w.RecordId == ids[0]).ExecuteUpdate(s => s.SetProperty(w => w.DueAt, later)));
        Assert.Equal([ids[2]], await List(cook.Token, "view=overdue"));
        Assert.Contains(ids[1], await List(cook.Token, "view=upcoming"));
        Assert.Equal(ids[1], (await List(owner, $"propertyId={property}&sort=priority"))[0]);
        Assert.Equal([ids[1]], await List(owner, "priority=Emergency"));
        Assert.Equal([elsewhere], await List(owner, "assignee=none"));
        var summary = await Ok("GET", "work/summary", cook.Token);
        Assert.Equal((1, 3), ((int)summary["overdue"]!, (int)summary["mine"]!));
        Assert.Equal("1 person(s) reminded", await Auto(owner, "task-reminders"));
        Assert.Contains(await NoticesFor(cook.Token), t => t.EndsWith("for today"));
        // A manager plans it: who, when, and what proof is wanted.
        await Ok("PUT", $"work/{ids[0]}/plan", owner, new { priority = "High", dueOn = On(1), dueHour = 12, checklist = new[] { "Steel", "Glass" }, requiresApproval = true });
        Assert.Equal(403, await Status("PUT", $"work/{ids[0]}/plan", cook.Token, new { priority = "Low", dueOn = On(1) }));
        foreach (var step in new[] { 0, 1 }) await Ok("POST", $"work/{ids[0]}/check", cook.Token, new { index = step });
        await Ok("PATCH", $"records/tasks/{ids[0]}", cook.Token, new { status = "Completed" });
        Assert.Equal([ids[0]], await List(owner, "view=approval"));
        Assert.Contains("1 finished task to approve", (await Ok("GET", $"dashboard/action-center?propertyId={property}", owner))["alerts"]!.AsArray().Select(a => a!["title"]!.ToString()));
        // Sent back, then accepted.
        await Ok("PATCH", $"records/tasks/{ids[0]}", owner, new { status = "In progress", note = "Count again" });
        await Ok("PATCH", $"records/tasks/{ids[0]}", cook.Token, new { status = "Completed" });
        await Ok("PATCH", $"records/tasks/{ids[0]}", owner, new { status = "Completed" });
        Assert.Contains(ids[0], await List(owner, "view=done"));
        var report = (await Ok("GET", $"operations/reports/staff-tasks?from={On(-5)}&to={On(5)}", owner))["rows"]!.AsArray().Single()!;
        Assert.Equal((3, 1, 1), ((int)report[1]!, (int)report[2]!, (int)report[3]!));
    }

    [Fact]
    public async Task AFailedOperationsRunIsRetriedWithoutDoingAnythingTwice()
    {
        var owner = await OwnerToken();
        var property = await NewProperty(owner);
        await NewRoom(owner, property);
        await Ok("POST", "schedules/cleaning-plan", owner, new { propertyId = property });
        var schedule = Database(db => db.WorkSchedules.IgnoreQueryFilters().OrderByDescending(s => s.Id).First(s => s.PropertyId == property));
        // A time that does not exist makes the run fail after it has already created tasks.
        Database(db => db.WorkSchedules.IgnoreQueryFilters().Where(s => s.PropertyId == property).ExecuteUpdate(s => s.SetProperty(x => x.NextOn, Day(0))));
        Database(db => db.WorkSchedules.IgnoreQueryFilters().Where(s => s.Id == schedule.Id).ExecuteUpdate(s => s.SetProperty(x => x.DueHour, 99)));
        Assert.Equal(204, await Status("PUT", "automations/housekeeping-tasks", owner, new { enabled = true }));
        await Ok("POST", "automations/housekeeping-tasks/run", owner);
        async Task<JsonNode> Run() => (await Ok("GET", "automations/runs?page=1&search=housekeeping-tasks", owner))["items"]![0]!;
        int Made() => Database(db => db.WorkItems.IgnoreQueryFilters().Count(w => w.ScheduleId != null && db.Records.IgnoreQueryFilters().Any(r => r.Id == w.RecordId && r.PropertyId == property)));
        Assert.Equal(("Failed", 0), ((await Run())["status"]!.ToString(), Made()));
        Database(db => db.WorkSchedules.IgnoreQueryFilters().Where(s => s.Id == schedule.Id).ExecuteUpdate(s => s.SetProperty(x => x.DueHour, 18)));
        var due = DateTimeOffset.UtcNow.AddMinutes(-1);
        Database(db => db.AutomationRuns.IgnoreQueryFilters().Where(r => r.Key == "housekeeping-tasks").ExecuteUpdate(s => s.SetProperty(r => r.NextAttemptAt, due)));
        var tenant = Database(db => db.Properties.IgnoreQueryFilters().Single(p => p.Id == property).TenantId);
        await Task.WhenAll(Enumerable.Range(0, 3).Select(async _ => { using var scope = api.Services.CreateScope(); await scope.ServiceProvider.GetRequiredService<AutomationService>().RunDue(tenant, default); }));
        var run = await Run();
        Assert.Equal(("Succeeded", 2, 5), (run["status"]!.ToString(), (int)run["attempts"]!, Made()));
    }
}
