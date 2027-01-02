using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Domain;

public partial class Workflows
{
    async Task<JsonNode> Body(HttpResponseMessage response) => JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
    async Task<int> NewProperty(string token, string? name = null) => (int)(await Ok("POST", "properties", token, new { name = name ?? "P" + Guid.NewGuid().ToString("N")[..8], location = "City", gender = "Co-living" }))["id"]!;
    async Task<int> NewRoom(string token, int property, string number = "1", int capacity = 2, decimal rent = 1000, bool isAc = false, int floor = 1) => (int)(await Ok("POST", "rooms", token, new { propertyId = property, number, floor, capacity, rent, isAc }))["id"]!;
    async Task<int> NewResident(string token, int room, int bed, string name = "Asha", string phone = "9123456780", decimal deposit = 0) => (int)(await Ok("POST", "residents", token, new { name, phone, roomId = room, bed, joinedOn = today, deposit }))["id"]!;
    static string On(int offset) => Day(offset).ToString("yyyy-MM-dd");

    [Fact]
    public async Task APropertyIsSetUpStepByStepAndPublishedOnlyWhenReady()
    {
        var owner = await OwnerToken();
        var id = await NewProperty(owner, "Lake View");
        var start = await Ok("GET", $"properties/{id}", owner);
        Assert.Equal((0, "lake-view", 30), ((int)start["progress"]!, start["suggestedSlug"]!.ToString(), (int)start["noticeDays"]!));
        Assert.Equal(400, await Status("PUT", $"properties/{id}/profile", owner, new { slug = "lake-view", isPublished = true }));
        foreach (var bad in new object[] { new { slug = "Bad Slug!" }, new { slug = "admin" }, new { checkInTime = "9am" }, new { food = "Buffet" }, new { mapUrl = "javascript:alert(1)" }, new { phone = "12" }, new { noticeDays = 900 }, new { rentDueDay = 31 }, new { managerUserId = 999999 }, new { logoPhotoId = 999999 }, new { faqs = new[] { new { question = "", answer = "x" } } }, new { email = "nope" } })
            Assert.Equal(400, await Status("PUT", $"properties/{id}/profile", owner, bad));
        await Ok("PUT", $"properties/{id}/profile", owner, new { description = "A quiet home", phone = "9876543210", address = "12 Lake Road", city = "Hyderabad", faqs = new[] { new { question = "Is there parking?", answer = "Yes" } } });
        // A step that sends only its own fields leaves the others alone.
        var saved = await Ok("PUT", $"properties/{id}/profile", owner, new { checkInTime = "10:00", checkOutTime = "11:00", depositPolicy = "One month", depositMonths = 1, noticeDays = 45, rentDueDay = 7, amenities = "Wi-Fi,  wi-fi, Lift", food = "All meals" });
        Assert.Equal(("A quiet home", 45, 7, "Wi-Fi, Lift"), (saved["description"]!.ToString(), (int)saved["noticeDays"]!, (int)saved["rentDueDay"]!, saved["amenities"]!.ToString()));
        Assert.Equal(["Basics", "Contact", "Policies", "Amenities"], saved["steps"]!.AsArray().Where(s => (bool)s!["done"]!).Select(s => s!["name"]!.ToString()));
        Assert.Equal(404, await Status("GET", "public/stays/lake-view", null));
        await Ok("PUT", $"properties/{id}/profile", owner, new { slug = "lake-view", isPublished = true });
        Assert.Equal("Lake View", (await Ok("GET", "public/stays/lake-view", ""))["name"]!.ToString());

        // Web addresses are unique across every workspace, and a manager cannot change who manages or what is public.
        var other = await OwnerToken();
        var theirs = await NewProperty(other);
        Assert.Equal(409, await Status("PUT", $"properties/{theirs}/profile", other, new { slug = "lake-view" }));
        var manager = await Staff(owner, "Manager", id);
        Assert.Equal(403, await Status("PUT", $"properties/{id}/profile", manager.Token, new { isPublished = false }));
        Assert.Equal(403, await Status("PUT", $"properties/{id}/profile", manager.Token, new { managerUserId = manager.Id }));
        Assert.Equal(200, await Status("PUT", $"properties/{id}/profile", manager.Token, new { visitorPolicy = "Until 9 pm" }));

        // Choosing a manager also gives them the property.
        var second = await NewProperty(owner);
        Assert.Equal(404, await Status("GET", $"properties/{second}", manager.Token));
        Assert.Equal("Manager person", (await Ok("PUT", $"properties/{second}/profile", owner, new { managerUserId = manager.Id }))["manager"]!.ToString());
        Assert.Equal(200, await Status("GET", $"properties/{second}", manager.Token));
        Assert.Equal(204, await Status("DELETE", $"admin/properties/{id}", owner));
        Assert.Equal(404, await Status("GET", "public/stays/lake-view", null));
    }

    [Fact]
    public async Task FloorsHaveNamesAndOccupancy()
    {
        var owner = await OwnerToken();
        var id = await NewProperty(owner);
        var room = await NewRoom(owner, id, "G1", 4, floor: 0);
        await NewResident(owner, room, 1);
        await Ok("PUT", $"properties/{id}/floors/0", owner, new { name = "Garden level" });
        await Ok("PUT", $"properties/{id}/floors/2", owner, new { name = "" });
        var floors = (await Ok("GET", $"properties/{id}/floors", owner)).AsArray();
        Assert.Equal(["Garden level", "Floor 2"], floors.Select(f => f!["name"]!.ToString()));
        Assert.Equal((4, 1, 25m), ((int)floors[0]!["beds"]!, (int)floors[0]!["occupied"]!, (decimal)floors[0]!["percent"]!));
        Assert.Equal(409, await Status("PUT", $"properties/{id}/floors/3", owner, new { name = "garden LEVEL" }));
        Assert.Equal(400, await Status("PUT", $"properties/{id}/floors/101", owner, new { name = "High" }));
        Assert.Equal(409, await Status("DELETE", $"properties/{id}/floors/0", owner));
        Assert.Equal(204, await Status("DELETE", $"properties/{id}/floors/2", owner));
        Assert.Equal(409, await Status("POST", "rooms", owner, new { propertyId = id, number = "201", floor = 2, capacity = 1, rent = 1, isAc = false }));
        await Ok("PUT", $"properties/{id}/floors/2", owner, new { name = "Terrace" });
        Assert.Equal(201, await Status("POST", "rooms", owner, new { propertyId = id, number = "201", floor = 2, capacity = 1, rent = 1, isAc = false }));
    }

    [Fact]
    public async Task BulkChangesDoExactlyWhatThePreviewShowedOnce()
    {
        var owner = await OwnerToken();
        var id = await NewProperty(owner);
        async Task<JsonNode> Run(object request)
        {
            var plan = await Ok("POST", $"properties/{id}/bulk/preview", owner, request);
            var body = JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(request))!.AsObject();
            body["fingerprint"] = plan["fingerprint"]!.ToString();
            await Ok("POST", $"properties/{id}/bulk", owner, body);
            // The same confirmation again, as after a lost reply, changes nothing.
            Assert.True(await Status("POST", $"properties/{id}/bulk", owner, body) is 400 or 409);
            return plan;
        }
        var rooms = new { action = "rooms", fromFloor = 0, toFloor = 2, roomsPerFloor = 4, capacity = 3, rent = 6000, deposit = 9000, isAc = true, amenities = "Wi-Fi, Desk" };
        Assert.Equal(0, Database(db => db.Rooms.IgnoreQueryFilters().Count(r => r.PropertyId == id)));
        Assert.Equal(12, (int)(await Run(rooms))["changes"]!);
        Assert.Equal(["101", "102", "103", "104", "201", "202", "203", "204", "G01", "G02", "G03", "G04"], Database(db => db.Rooms.IgnoreQueryFilters().Where(r => r.PropertyId == id).Select(r => r.Number).ToList()).Order(StringComparer.Ordinal));
        Assert.Equal(3, (await Ok("GET", $"properties/{id}/floors", owner)).AsArray().Count);
        // Without a preview, with an old preview, or with a clash, nothing happens.
        Assert.Equal(409, await Status("POST", $"properties/{id}/bulk", owner, new { action = "price", mode = "percent", value = 10 }));
        var clash = await Ok("POST", $"properties/{id}/bulk/preview", owner, new { action = "rooms", fromFloor = 2, toFloor = 3, roomsPerFloor = 4, capacity = 1, rent = 1 });
        Assert.Equal((4, 4), ((int)clash["changes"]!, (int)clash["problems"]!));
        Assert.Equal(400, await Status("POST", $"properties/{id}/bulk", owner, new { action = "rooms", fromFloor = 2, toFloor = 3, roomsPerFloor = 4, capacity = 1, rent = 1, fingerprint = clash["fingerprint"]!.ToString() }));
        Assert.Equal(12, Database(db => db.Rooms.IgnoreQueryFilters().Count(r => r.PropertyId == id)));

        await Run(new { action = "price", mode = "percent", value = 10, floor = 1 });
        Assert.Equal([6000m, 6600m], Database(db => db.Rooms.IgnoreQueryFilters().Where(r => r.PropertyId == id).Select(r => r.Rent).Distinct().OrderBy(r => r).ToList()));
        await Run(new { action = "amenities", mode = "add", amenities = "Balcony, desk", floor = 2 });
        Assert.Equal("Wi-Fi, Desk, Balcony", Database(db => db.Rooms.IgnoreQueryFilters().Single(r => r.PropertyId == id && r.Number == "201").Amenities));
        var first = Database(db => db.Rooms.IgnoreQueryFilters().Single(r => r.PropertyId == id && r.Number == "101").Id);
        await NewResident(owner, first, 3);
        Assert.Equal(1, (int)(await Ok("POST", $"properties/{id}/bulk/preview", owner, new { action = "beds", capacity = 2, floor = 1 }))["problems"]!);
        await Run(new { action = "beds", capacity = 4, floor = 1 });
        // Blocking leaves the occupied bed alone, and unblocking returns only what was blocked.
        Assert.Equal(15, (int)(await Run(new { action = "block", floor = 1, note = "Painting" }))["changes"]!);
        Assert.Equal(409, await Status("POST", "residents", owner, new { name = "B", phone = "9", roomId = first, bed = 1, joinedOn = today, deposit = 0 }));
        Assert.Equal(15, (int)(await Run(new { action = "unblock", floor = 1 }))["changes"]!);
        Assert.Equal(0, Database(db => db.BedHolds.IgnoreQueryFilters().Count(h => h.RoomId == first)));
        foreach (var bad in new object[] { new { action = "delete" }, new { action = "rooms", fromFloor = 0, toFloor = 100, roomsPerFloor = 60, capacity = 1, rent = 1 }, new { action = "price", mode = "set" }, new { action = "beds", capacity = 11 }, new { action = "price", mode = "set", value = 1, floor = 77 } })
            Assert.Equal(400, await Status("POST", $"properties/{id}/bulk/preview", owner, bad));
        Assert.Contains((await Ok("GET", "admin/audit?action=Bulk%20change", owner))["items"]!.AsArray(), a => a!["details"]!.ToString() == "rooms: 12 changed");
    }

    [Fact]
    public async Task TheBedBoardCountsEveryStatusAndFilters()
    {
        var owner = await OwnerToken();
        var id = await NewProperty(owner);
        int a = await NewRoom(owner, id, "101", 6, 5000, true), b = await NewRoom(owner, id, "202", 1, 9000, floor: 2);
        await NewResident(owner, a, 1, "Asha");
        var leaving = await NewResident(owner, a, 2, "Bela", "9222222222");
        var notice = (int)(await Ok("POST", "move-outs", owner, new { residentId = leaving, date = On(20), reason = "New job" }))["id"]!;
        // A notice that nobody has approved does not change the bed.
        Assert.Equal(0, (int)(await Ok("GET", $"beds/board?propertyId={id}", owner))["totals"]!["underNotice"]!);
        await Ok("POST", $"move-outs/{notice}/approve", owner, new { });
        foreach (var (bed, status) in new[] { (3, "Reserved"), (4, "Maintenance"), (5, "Inactive") }) await Ok("PUT", $"rooms/{a}/beds/{bed}", owner, new { status, note = "Kiran", previousStatus = "Available", previousNote = "" });
        await Ok("PUT", $"rooms/{a}/beds/6/profile", owner, new { label = "Window", rent = 5500 });
        var board = await Ok("GET", $"beds/board?propertyId={id}", owner);
        Assert.Equal("""{"beds":7,"occupied":1,"underNotice":1,"reserved":1,"maintenance":1,"blocked":1,"available":2}""", board["totals"]!.ToJsonString());
        var beds = board["items"]!.AsArray().Single(r => (int)r!["id"]! == a)!["beds"]!.AsArray();
        Assert.Equal(["Occupied", "Under notice", "Reserved", "Maintenance", "Blocked", "Available"], beds.Select(x => x!["status"]!.ToString()));
        Assert.Equal(["101-A", "101-B", "101-C", "101-D", "101-E", "Window"], beds.Select(x => x!["label"]!.ToString()));
        Assert.Equal((5500m, On(20)), ((decimal)beds[5]!["rent"]!, beds[1]!["leavingOn"]!.ToString()));
        foreach (var (query, rooms) in new (string, int[])[] { ("status=Blocked", [a]), ("status=Available", [a, b]), ("status=Under%20notice", [a]), ("floor=2", [b]), ("sharing=6", [a]), ("ac=true", [a]), ("rentFrom=8000", [b]), ("rentTo=5000", [a]), ("search=bela", [a]), ("search=window", [a]), ("search=nobody", []) })
            Assert.Equal(rooms.Order(), (await Ok("GET", $"beds/board?propertyId={id}&{query}", owner))["items"]!.AsArray().Select(r => (int)r!["id"]!).Order());
        Assert.Single((await Ok("GET", $"beds/board?propertyId={id}&pageSize=1", owner))["items"]!.AsArray());
        // The price of a single bed is used when someone is admitted to it.
        var guest = await NewResident(owner, a, 6, "Chitra", "9333333333");
        Assert.Equal(5500m, (decimal)(await Ok("GET", $"residents?residentId={guest}", owner))[0]!["rent"]!);
        Assert.Equal(409, await Status("PUT", $"rooms/{a}/beds/5/profile", owner, new { label = "window" }));
        var summary = await Ok("GET", $"properties/{id}/summary", owner);
        Assert.Equal((7, 3, 1, 1, 2, 1), ((int)summary["beds"]!, (int)summary["occupied"]!, (int)summary["available"]!, (int)summary["reserved"]!, (int)summary["blocked"]!, (int)summary["underNotice"]!));
        Assert.Equal(15500m, (decimal)summary["outstanding"]!);
    }

    [Fact]
    public async Task ATimedReservationFreesTheBedByItself()
    {
        var owner = await OwnerToken();
        var room = await NewRoom(owner, await NewProperty(owner));
        object Reserve(object? until) => new { status = "Reserved", note = "Kiran", previousStatus = "Available", previousNote = "", until };
        Assert.Equal(400, await Status("PUT", $"rooms/{room}/beds/1", owner, Reserve(DateTimeOffset.UtcNow.AddHours(-1))));
        await Ok("PUT", $"rooms/{room}/beds/1", owner, Reserve(DateTimeOffset.UtcNow.AddHours(2)));
        Assert.Equal([2], (await Ok("GET", $"rooms/{room}/free-beds", owner)).AsArray().Select(x => (int)x!));
        var past = DateTimeOffset.UtcNow.AddMinutes(-1);
        Database(db => db.BedHolds.IgnoreQueryFilters().Where(h => h.RoomId == room).ExecuteUpdate(s => s.SetProperty(h => h.ExpiresAt, past)));
        // Free for everyone the moment it ends, before any job has run, and it can be reserved again.
        Assert.Equal([1, 2], (await Ok("GET", $"rooms/{room}/free-beds", owner)).AsArray().Select(x => (int)x!));
        Assert.Equal(2, (int)(await Ok("GET", "dashboard", owner))["available"]!);
        await Ok("PUT", $"rooms/{room}/beds/1", owner, Reserve(null));
        Assert.Contains("Reservation expired", (await Ok("GET", $"rooms/{room}/history", owner)).ToJsonString());
    }

    [Fact]
    public async Task StaffCanBeLimitedToSomeModulesAtEachProperty()
    {
        var owner = await OwnerToken();
        int one = await NewProperty(owner), two = await NewProperty(owner);
        var staff = await Staff(owner, "Warden", one, two);
        foreach (var property in new[] { one, two }) foreach (var module in new[] { "visitors", "parcels" })
            await Ok("POST", "records/" + module, owner, new { propertyId = property, data = module == "visitors" ? new { name = "V", resident = "R", phone = "9", date = today } : (object)new { courier = "C", resident = "R", room = "1", date = today, receivedBy = "X" } });
        Assert.Equal(400, await Status("PUT", $"staff-access/{staff.Id}/properties/{one}/modules", owner, new[] { "expenses" }));
        await Ok("PUT", $"staff-access/{staff.Id}/properties/{one}/modules", owner, new[] { "visitors" });
        Assert.Equal(2, (await Ok("GET", "records/visitors", staff.Token)).AsArray().Count);
        Assert.Equal(two, (int)(await Ok("GET", "records/parcels", staff.Token)).AsArray().Single()!["propertyId"]!);
        var parcel = new { courier = "C", resident = "R", room = "1", date = today, receivedBy = "X" };
        Assert.Equal(403, await Status("POST", "records/parcels", staff.Token, new { propertyId = one, data = parcel }));
        Assert.Equal(201, await Status("POST", "records/parcels", staff.Token, new { propertyId = two, data = parcel }));
        // Changing the list of properties keeps the limit on those that stay.
        await Ok("PUT", $"staff-access/{staff.Id}/properties", owner, new[] { one });
        Assert.Empty((await Ok("GET", "records/parcels", staff.Token)).AsArray());
        await Ok("PUT", $"staff-access/{staff.Id}/properties/{one}/modules", owner, Array.Empty<string>());
        Assert.Single((await Ok("GET", "records/parcels", staff.Token)).AsArray());
    }

    [Fact]
    public async Task TheDatabaseItselfRefusesOverlappingStays()
    {
        var owner = await OwnerToken();
        var property = await NewProperty(owner);
        var room = await NewRoom(owner, property);
        int a = await NewResident(owner, room, 1), b = await NewResident(owner, room, 2, "Bela", "9222222222");
        var tenant = TenantOf(property);
        foreach (var (resident, bed) in new[] { (a, 2), (b, 1) })
            Assert.True(DatabaseErrors.IsConflict(Assert.ThrowsAny<DbUpdateException>(() => Insert(new Occupancy { TenantId = tenant, ResidentId = resident, RoomId = room, Bed = bed, FromDate = Day(0) }))));
        Assert.True(DatabaseErrors.IsConflict(Assert.ThrowsAny<DbUpdateException>(() => Insert(new Resident { TenantId = tenant, Name = "C", RoomId = room, Bed = 1, JoinedOn = Day(0) }))));
    }
}
