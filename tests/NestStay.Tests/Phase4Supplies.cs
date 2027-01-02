using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Modules.Insights;

// Meals, stock, assets, vendors, the reports, and who may see what.
public partial class Workflows
{
    async Task<int> Item(string token, int property, string name, string unit = "kg", string category = "Food", decimal minimum = 0, decimal? opening = null, decimal openingCost = 0, string? expiresOn = null) =>
        (int)(await Ok("POST", "stock", token, new { propertyId = property, name, category, unit, minimum, opening, openingCost, expiresOn }))["id"]!;
    async Task<JsonNode> OnShelf(string token, int property, int item) => (await Ok("GET", $"stock?page=1&propertyId={property}", token))["items"]!.AsArray().Single(i => (int)i!["itemId"]! == item)!;
    async Task<decimal> Left(string token, int property, int item) => (decimal)(await OnShelf(token, property, item))["quantity"]!;
    async Task<List<JsonNode>> Expenses(string owner, int property) => (await Ok("GET", $"records/expenses?propertyId={property}&page=1&pageSize=100", owner))["items"]!.AsArray().Select(e => e!).ToList();
    async Task<JsonNode> Report(string owner, string key, string query = "") => await Ok("GET", $"operations/reports/{key}?from={On(-40)}&to={today}{query}", owner);

    [Fact]
    public async Task MealsAreAnsweredCountedCookedAndServedOnce()
    {
        var (owner, resident, id, property, room) = await House();
        var cook = await Staff(owner, "KitchenManager", property);
        var people = Database(db => db.Residents.IgnoreQueryFilters().Count(r => r.Status == "Active" && r.Room!.PropertyId == property));
        await Rules(owner, property, meals: new { guestPrice = 80, assumeEating = true, deadlines = new { lunch = new { daysBefore = 0, time = "23:59" }, dinner = new { daysBefore = 7, time = "10:00" } } });
        object Menu(string day, object? more = null) => new { propertyId = property, status = "Published", data = new Dictionary<string, string> { ["day"] = day, ["breakfast"] = "Poha", ["lunch"] = "Rice, Dal", ["dinner"] = "Roti" } };
        foreach (var d in new[] { 0, 1 }) { var made = await Ok("POST", "records/menu", owner, Menu(Day(d).DayOfWeek.ToString())); if (made["status"]!.ToString() != "Published") await Ok("PATCH", $"records/menu/{made["id"]}", owner, new { status = "Published" }); }
        var (rice, dal) = (await Item(owner, property, "Rice", opening: 20, openingCost: 50), await Item(owner, property, "Lentils", opening: 1, openingCost: 100));
        await Ok("POST", "food/recipes", cook.Token, new { dish = "Rice", servings = 10, items = new[] { new { itemId = rice, quantity = 1.5 } } });
        await Ok("POST", "food/recipes", cook.Token, new { dish = "Dal", servings = 10, items = new[] { new { itemId = dal, quantity = 0.5 } } });
        async Task<JsonNode> Lunch(int day = 1) => (await Ok("GET", $"food/day?propertyId={property}&date={On(day)}", cook.Token))["meals"]!.AsArray().Single(m => m!["meal"]!.ToString() == "lunch")!;
        Assert.Equal((people, 0, people), ((int)(await Lunch())["eligible"]!, (int)(await Lunch())["confirmed"]!, (int)(await Lunch())["estimate"]!));

        // The resident eats, brings two guests, changes that to one. One guest is charged.
        Task<HttpResponseMessage> Answer(object data) => Send("POST", "resident/meals", resident, data);
        Assert.Equal(200, (int)(await Answer(new { date = On(1), meal = "lunch", answer = "In", guests = 2 })).StatusCode);
        Assert.Equal(200, (int)(await Answer(new { date = On(1), meal = "lunch", answer = "In", guests = 1 })).StatusCode);
        Assert.Equal(80m, Database(db => db.BillingItems.IgnoreQueryFilters().Where(i => i.ResidentId == id && i.Description.StartsWith("Guest") && i.CancelledAt == null).Sum(i => i.Amount)));
        Assert.Equal((1, 1, people + 1), ((int)(await Lunch())["confirmed"]!, (int)(await Lunch())["guests"]!, (int)(await Lunch())["estimate"]!));
        Assert.Contains("estimate", (await Ok("GET", $"food/day?propertyId={property}", cook.Token))["note"]!.ToString().ToLowerInvariant());
        Assert.Equal(200, (int)(await Answer(new { date = On(1), meal = "lunch", answer = "Out" })).StatusCode);
        Assert.Equal((0, 1, people - 1, 0), ((int)(await Lunch())["confirmed"]!, (int)(await Lunch())["optedOut"]!, (int)(await Lunch())["estimate"]!, Database(db => db.BillingItems.IgnoreQueryFilters().Count(i => i.ResidentId == id && i.Description.StartsWith("Guest") && i.CancelledAt == null))));
        Assert.Equal((409, 400, 400), ((int)(await Answer(new { date = On(1), meal = "dinner", answer = "In" })).StatusCode, (int)(await Answer(new { date = On(1), meal = "supper", answer = "In" })).StatusCode, (int)(await Answer(new { date = On(1), meal = "lunch", answer = "In", guests = 9 })).StatusCode));

        // Serving: the code works once for each meal, today, in this workspace.
        var code = (await Ok("GET", "resident/meals/pass", resident))["code"]!.ToString();
        object scan = new { propertyId = property, code, meal = "lunch" };
        Assert.Single(Codes(await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Send("POST", "food/scan", cook.Token, scan)))), c => c == 200);
        Assert.Contains("already served", await Message(await Send("POST", "food/scan", cook.Token, scan)));
        Assert.Equal(400, await Status("POST", "food/scan", cook.Token, new { propertyId = property, code = code[..^4] + "AAAA", meal = "dinner" }));
        var stranger = await OwnerToken();
        Assert.Equal(400, await Status("POST", "food/scan", stranger, new { propertyId = await NewProperty(stranger), code, meal = "dinner" }));

        // Ten servings take what the recipes say, once, and more than there is cannot be taken.
        object made10 = new { propertyId = property, date = today, meal = "lunch", prepared = 10 };
        Assert.Equal(409, await Status("POST", "food/cooked", cook.Token, new { propertyId = property, date = today, meal = "lunch", prepared = 50 }));
        Assert.Equal(20m, await Left(owner, property, rice));
        var cooked = await Ok("POST", "food/cooked", cook.Token, made10);
        Assert.Equal((125m, 18.5m, 0.5m), ((decimal)cooked["ingredientCost"]!, await Left(owner, property, rice), await Left(owner, property, dal)));
        Assert.Equal(409, await Status("POST", "food/cooked", cook.Token, made10));
        Assert.Equal(18.5m, await Left(owner, property, rice));
        Assert.Equal((409, 204), (await Status("POST", "food/waste", cook.Token, new { propertyId = property, date = today, meal = "dinner", kilograms = 1 }), await Status("POST", "food/waste", cook.Token, new { propertyId = property, date = today, meal = "lunch", kilograms = 1.25, note = "Too much rice" })));
        var food = (await Report(owner, "food"))["rows"]!.AsArray().Single(r => r![1]!.ToString() == "lunch")!;
        Assert.Equal((10, 1, 125m, 12.5m), ((int)food[3]!, (int)food[4]!, (decimal)food[5]!, (decimal)food[6]!));
        Assert.Equal(1.25m, (decimal)(await Report(owner, "food-waste"))["rows"]![0]![4]!);

        // The next estimate uses how many really came, and says so.
        var tenant = Database(db => db.Properties.IgnoreQueryFilters().Single(p => p.Id == property).TenantId);
        Database(db => { foreach (var back in new[] { 1, 2, 3 }) db.MealServices.Add(new NestStay.Domain.MealService { TenantId = tenant, PropertyId = property, Date = Day(-back), Meal = "lunch", Eligible = 4, Expected = 4, Prepared = 4 }); return db.SaveChanges(); });
        var next = await Lunch(2 - 1);
        Assert.Contains("came to the last", next["basis"]!.ToString());
        Assert.True((int)next["estimate"]! <= people);
        // Meal plans: with one, only its residents are counted, and the price is a monthly charge.
        var plan = (int)(await Ok("POST", "food/plans", owner, new { propertyId = property, name = "Full board", meals = new[] { "lunch", "dinner" }, diet = "Veg", monthlyPrice = 3000 }))["id"]!;
        Assert.Equal(0, (int)(await Lunch())["eligible"]!);
        var joined = (int)(await Ok("POST", $"food/plans/{plan}/residents", owner, new { residentId = id, startsOn = today, diet = "Non-veg" }))["id"]!;
        Assert.Equal(409, await Status("POST", $"food/plans/{plan}/residents", owner, new { residentId = id, startsOn = today }));
        Assert.Equal((1, 3000m), ((int)(await Lunch())["eligible"]!, Database(db => db.BillingItems.IgnoreQueryFilters().Single(i => i.ResidentId == id && i.Recurring && i.Description == "Meal plan: Full board").Amount)));
        Assert.Equal(409, await Status("PUT", $"food/plans/{plan}", owner, new { propertyId = property, name = "Full board", meals = new[] { "lunch" }, monthlyPrice = 1 }));
        Assert.Equal(204, await Status("POST", $"food/subscriptions/{joined}/end", owner));
        Assert.Equal("1 kitchen(s) planned", await Auto(owner, "kitchen-summary"));
        Assert.Contains(await NoticesFor(cook.Token), t => t.StartsWith("Kitchen plan"));
        Assert.Equal(403, await Status("POST", "food/plans", cook.Token, new { propertyId = property, name = "x", meals = new[] { "lunch" } }));
        Assert.True(room > 0);
    }

    [Fact]
    public async Task ResidentsAreAskedAboutMealsBeforeTheDeadline()
    {
        var (owner, resident, _, property, _) = await House();
        // A deadline a few hours away, whatever the time is now.
        var soon = NestStay.Api.Common.Clock.IndiaNow.AddHours(3);
        var date = DateOnly.FromDateTime(soon).AddDays(1);
        await Rules(owner, property, meals: new { deadlines = new { breakfast = new { daysBefore = 1, time = soon.ToString("HH:mm") }, lunch = new { daysBefore = 7, time = "00:00" }, snacks = new { daysBefore = 7, time = "00:00" }, dinner = new { daysBefore = 7, time = "00:00" } } });
        var menu = await Ok("POST", "records/menu", owner, new { propertyId = property, data = new { day = date.DayOfWeek.ToString(), breakfast = "Idli", lunch = "Rice", dinner = "Roti" } });
        if (menu["status"]!.ToString() != "Published") await Ok("PATCH", $"records/menu/{menu["id"]}", owner, new { status = "Published" });
        Assert.NotEqual("0 resident(s) reminded", await Auto(owner, "meal-reminders"));
        Assert.Contains("Will you eat with us?", await NoticesFor(resident));
        await Ok("POST", "resident/meals", resident, new { date = date.ToString("yyyy-MM-dd"), meal = "breakfast", answer = "In" });
        await Ok("POST", "notifications/mine/read", resident);
        await Auto(owner, "meal-reminders");
        Assert.Equal(0, (int)(await Ok("GET", "notifications/mine", resident))["unread"]!);
    }

    [Fact]
    public async Task StockMovesOnceAndNeverBelowZero()
    {
        var owner = await OwnerToken();
        var (property, other) = (await NewProperty(owner), await NewProperty(owner));
        var (cook, cleaner) = (await Staff(owner, "KitchenManager", property), await Staff(owner, "HousekeepingStaff", property));
        var rice = await Item(owner, property, "Rice", minimum: 15, opening: 10, openingCost: 40, expiresOn: On(30));
        Assert.Equal(409, await Status("POST", "stock", owner, new { propertyId = property, name = "rice", category = "Food", unit = "bag" }));
        Assert.Equal("1 item(s) low", await Auto(owner, "low-stock"));

        // Bought once, although the request arrives four times, and one expense for it.
        object buy = new { propertyId = property, itemId = rice, quantity = 20, amount = 1000, method = "UPI", expiresOn = On(5), billNumber = "B1" };
        Assert.All(Codes(await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Send("POST", "stock/purchases", cook.Token, buy, "buy-1")))), c => Assert.Equal(200, c));
        Assert.Equal(30m, await Left(owner, property, rice));
        var bought = Assert.Single(await Expenses(owner, property));
        Assert.Equal(("Food purchases", "1000", "Awaiting approval"), (bought["data"]!["category"]!.ToString(), bought["data"]!["amount"]!.ToString(), bought["status"]!.ToString()));
        Assert.Equal(("0 item(s) low", "1 item(s) expiring"), (await Auto(owner, "low-stock"), await Auto(owner, "stock-expiry")));
        foreach (var wrong in new object[] { new { propertyId = property, itemId = rice, quantity = 0, amount = 5 }, new { propertyId = property, itemId = rice, quantity = 1.2345, amount = 5 }, new { propertyId = property, itemId = rice, quantity = 1, amount = 0 }, new { propertyId = property, itemId = rice, quantity = 1, amount = 5, expiresOn = On(-1) } })
            Assert.Equal(400, await Status("POST", "stock/purchases", owner, wrong));

        // What expires first is used first. The older, later-expiring rice is still whole.
        await Ok("POST", $"stock/use/{property}", cook.Token, new { items = new[] { new { itemId = rice, quantity = 12 } } });
        Assert.Equal([8m, 10m], Database(db => db.StockBatches.IgnoreQueryFilters().Where(b => b.ItemId == rice).OrderBy(b => b.ExpiresOn).Select(b => b.Left).ToList()));
        // Ten people take three from eighteen: six succeed, and nothing goes below zero.
        var codes = Codes(await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Send("POST", $"stock/use/{property}", owner, new { items = new[] { new { itemId = rice, quantity = 3 } } }))));
        Assert.Equal((6, 4, 0m), (codes.Count(c => c == 200), codes.Count(c => c == 409), await Left(owner, property, rice)));
        Assert.Equal(0m, Database(db => db.StockMovements.IgnoreQueryFilters().Where(m => m.ItemId == rice).Sum(m => m.Quantity)));

        // Expired stock can only be thrown away.
        var milk = await Item(owner, property, "Milk", "litre", opening: 6, openingCost: 60);
        Database(db => db.StockBatches.IgnoreQueryFilters().Where(b => b.ItemId == milk).ExecuteUpdate(s => s.SetProperty(b => b.ExpiresOn, Day(-1))));
        Assert.Equal(409, await Status("POST", $"stock/use/{property}", cook.Token, new { items = new[] { new { itemId = milk, quantity = 1 } } }));
        await Ok("POST", "stock/losses", cook.Token, new { propertyId = property, itemId = milk, quantity = 6, kind = "Expired", note = "Fridge failed" });
        Assert.Equal(409, await Status("POST", "stock/losses", cook.Token, new { propertyId = property, itemId = milk, quantity = 1, kind = "Damaged", note = "x" }));

        // Counting and moving stock are the manager's.
        object move = new { fromPropertyId = property, toPropertyId = other, itemId = rice, quantity = 4 };
        foreach (var (path, body) in new (string, object)[] { ("stock/counts", new { propertyId = property, itemId = rice, counted = 5, reason = "x" }), ("stock/transfers", move) }) Assert.Equal(403, await Status("POST", path, cook.Token, body));
        Assert.Equal(5m, (decimal)(await Ok("POST", "stock/counts", owner, new { propertyId = property, itemId = rice, counted = 5, reason = "Counted the shelf" }))["difference"]!);
        Assert.Equal(200, (int)(await Send("POST", "stock/transfers", owner, move, "move-1")).StatusCode);
        Assert.Equal(200, (int)(await Send("POST", "stock/transfers", owner, move, "move-1")).StatusCode);
        Assert.Equal((1m, 4m), (await Left(owner, property, rice), await Left(owner, other, rice)));
        Assert.Equal(409, await Status("POST", "stock/transfers", owner, move));
        var stranger = await OwnerToken();
        Assert.Equal((409, 404), (await Status("POST", $"stock/{rice}/archive", owner), await Status("PUT", $"stock/{rice}", stranger, new { propertyId = await NewProperty(stranger), name = "x", category = "Food", unit = "kg" })));
        // The kitchen of one property cannot reach another's shelf.
        Assert.Equal(400, await Status("POST", $"stock/use/{other}", cook.Token, new { items = new[] { new { itemId = rice, quantity = 1 } } }));

        // Cleaning supplies go to the task they were used for.
        var soap = await Item(owner, property, "Soap", "bottle", "Housekeeping", opening: 3, openingCost: 25);
        var task = (int)(await Ok("POST", "records/housekeeping", owner, new { propertyId = property, data = new { subject = "Lobby", room = "Lobby", assignee = "Unassigned", date = today } }))["id"]!;
        await Ok("POST", $"work/{task}/supplies", cleaner.Token, new { items = new[] { new { itemId = soap, quantity = 2 } } });
        Assert.Equal(50m, (decimal)(await Ok("GET", $"work/{task}", owner))["supplies"]![0]!["value"]!);
        Assert.Equal(409, await Status("POST", $"work/{task}/supplies", cleaner.Token, new { items = new[] { new { itemId = soap, quantity = 2 } } }));
        var used = (await Report(owner, "stock-use", $"&propertyId={property}"))["rows"]!.AsArray().Single(r => r![0]!.ToString() == "Rice")!;
        Assert.Equal((20m, 30m), ((decimal)used[3]!, (decimal)used[4]!));
        Assert.Contains((await Ok("GET", $"stock/movements?page=1&itemId={rice}", owner))["items"]!.AsArray(), m => m!["kind"]!.ToString() == "Transfer out" && (decimal)m["quantity"]! == -4);
    }

    [Fact]
    public async Task AssetsKeepTheirHistoryAndDamageReachesTheSettlement()
    {
        var owner = await OwnerToken();
        var (property, room, resident, _) = await Tenancy(owner, deposit: 5000);
        var other = await NewProperty(owner);
        var (technician, outsider) = (await Staff(owner, "MaintenanceStaff", property), await Staff(owner, "MaintenanceStaff", other));
        object Bed(string name = "Bed") => new { propertyId = property, roomId = room, name, category = "Furniture", cost = 7000, purchasedOn = On(-100), serialNumber = "S1" };
        var made = await Task.WhenAll(Enumerable.Range(0, 5).Select(n => Ok("POST", "assets", owner, Bed($"Bed {n}"))));
        Assert.Equal(["FUR-0001", "FUR-0002", "FUR-0003", "FUR-0004", "FUR-0005"], made.Select(a => a["code"]!.ToString()).Order());
        var asset = (int)made[0]["id"]!;
        Assert.Equal(asset, (int)(await Ok("GET", $"assets/find?code={made[0]["code"]!.ToString().ToLowerInvariant()}", technician.Token))["id"]!);
        Assert.Equal((404, 403), (await Status("GET", $"assets/{asset}", outsider.Token), await Status("POST", "assets", technician.Token, Bed())));

        // A complaint about it, a repair, a move and the end of its life are all kept.
        var complaint = (int)(await Ok("POST", "records/complaints", owner, new { propertyId = property, residentId = resident, data = new { subject = "Broken bed", priority = "High", details = "Leg", category = "Furniture", assetId = asset.ToString() } }))["id"]!;
        Assert.Equal(400, await Status("POST", "records/complaints", owner, new { propertyId = other, data = new { subject = "x", priority = "Low", details = "x", assetId = asset.ToString() } }));
        await Ok("POST", $"assets/{asset}/reports", technician.Token, new { kind = "Damage", note = "Leg broke", underRepair = true });
        Assert.Equal(409, await Status("POST", $"assets/{asset}/retire", owner, new { text = "Old" }));
        await Ok("PATCH", $"records/complaints/{complaint}", owner, new { status = "Resolved", note = "Welded" });
        foreach (var _ in new[] { 1, 2 }) Assert.Equal(200, (int)(await Send("POST", $"assets/{asset}/reports", owner, new { kind = "Repair", note = "Welded the leg", condition = "Fair", cost = 300, method = "Cash" }, "weld-1")).StatusCode);
        Assert.Equal("300", Assert.Single(await Expenses(owner, property))["data"]!["amount"]!.ToString());
        Assert.Equal(204, await Status("POST", $"assets/{asset}/move", owner, new { propertyId = other, note = "Spare" }));
        Assert.Equal((404, 200), (await Status("GET", $"assets/{asset}", technician.Token), await Status("GET", $"assets/{asset}", outsider.Token)));
        Assert.Equal(204, await Status("POST", $"assets/{asset}/retire", owner, new { text = "Beyond repair" }));
        Assert.Equal(409, await Status("POST", $"assets/{asset}/move", owner, new { propertyId = property }));
        var history = await Ok("GET", $"assets/{asset}", owner);
        Assert.Equal(["Added", "Damage", "Repair", "Repair", "Repair", "Moved", "Retired"], history["events"]!.AsArray().Select(e => e!["kind"]!.ToString()).Reverse());
        Assert.Equal(("Retired", 300m), (history["asset"]!["status"]!.ToString(), (decimal)history["spent"]!));
        Assert.DoesNotContain((await Ok("GET", "assets?page=1", owner))["items"]!.AsArray(), a => (int)a!["id"]! == asset);

        // Inspections: a charge needs a decision, and only then reaches the settlement, once.
        var mattress = (int)made[1]["id"]!;
        object Look(string kind, decimal charge) => new { roomId = room, residentId = resident, kind, inspectedOn = today, items = new object[] { new { item = "Mattress", condition = "Damaged", note = "Torn", charge, assetId = mattress }, new { item = "Walls", condition = "Good" } } };
        Assert.Equal(400, await Status("POST", "inspections", owner, Look("Check-in", 500)));
        var inspection = (int)(await Ok("POST", "inspections", technician.Token, Look("Checkout", 500)))["id"]!;
        Assert.Equal(403, await Status("POST", $"inspections/{inspection}/decision", technician.Token, new { approve = true }));
        async Task<decimal> Damage() { var lines = (await Ok("POST", "settlements/preview", owner, new { residentId = resident, checkoutOn = today })).ToJsonString(); return lines.Contains("Mattress, Torn") ? 500 : 0; }
        Assert.Equal(0m, await Damage());
        Assert.Contains("1 damage charge to approve", (await Ok("GET", "dashboard/action-center", owner))["alerts"]!.AsArray().Select(a => a!["title"]!.ToString()));
        Assert.Equal(204, await Status("POST", $"inspections/{inspection}/decision", owner, new { approve = true }));
        Assert.Equal(500m, await Damage());
        var settlement = (int)(await Ok("POST", "settlements", owner, new { residentId = resident, checkoutOn = today }))["id"]!;
        var s = await Ok("GET", $"settlements/{settlement}", owner);
        await Ok("POST", $"settlements/{settlement}/approve", owner, new { payable = (decimal)s["payable"]!, refundable = (decimal)s["refundable"]! });
        await Ok("POST", $"settlements/{settlement}/complete", owner, new { });
        Assert.Equal(settlement, Database(db => db.RoomInspections.IgnoreQueryFilters().Single(i => i.Id == inspection).SettlementId));
        Assert.Equal(409, await Status("POST", $"inspections/{inspection}/decision", owner, new { approve = false }));
        Assert.Equal("Damaged", (await Ok("GET", $"assets/{mattress}", owner))["asset"]!["condition"]!.ToString());
        Assert.Equal(300m, (decimal)(await Report(owner, "failing-assets"))["rows"]!.AsArray().Single(r => r![0]!.ToString() == made[0]["code"]!.ToString())![6]!);
    }

    [Fact]
    public async Task VendorsAreOrderedBilledAndPaidOnce()
    {
        var owner = await OwnerToken();
        var property = await NewProperty(owner);
        var manager = await Staff(owner, "Manager", property);
        var vendor = (int)(await Ok("POST", "vendors", owner, new { name = "Cool Air", category = "Cooling", phone = "9000000003", propertyIds = new[] { property }, agreementUntil = On(90) }))["id"]!;
        var complaint = (int)(await Ok("POST", "records/complaints", owner, new { propertyId = property, data = new { subject = "AC is warm", priority = "Medium", details = "x" } }))["id"]!;
        var order = (int)(await Ok("POST", "work-orders", manager.Token, new { vendorId = vendor, propertyId = property, title = "Repair AC", recordId = complaint, estimatedCost = 2000, dueOn = On(2) }))["id"]!;
        Assert.Contains((await Ok("GET", $"maintenance/{complaint}", owner))["events"]!.AsArray(), e => e!["kind"]!.ToString() == "Work order" && (bool)e["isInternal"]!);
        Assert.Equal(409, await Status("POST", $"work-orders/{order}/rating", owner, new { stars = 4 }));
        await Ok("POST", $"work-orders/{order}/status", owner, new { status = "Completed", note = "New compressor" });
        Assert.Equal(409, await Status("POST", $"work-orders/{order}/status", owner, new { status = "Issued" }));
        Assert.Equal(204, await Status("POST", $"work-orders/{order}/rating", owner, new { stars = 4 }));

        object bill = new { vendorId = vendor, propertyId = property, workOrderId = order, number = "INV-7", amount = 2500, billedOn = today };
        var id = (int)(await Ok("POST", "vendor-bills", manager.Token, bill))["id"]!;
        Assert.Equal(409, await Status("POST", "vendor-bills", manager.Token, bill));
        var file = (int)(await Ok("POST", $"vendor-bills/{id}/files", manager.Token, Upload("bill.pdf", "application/pdf", PdfFile)))["id"]!;
        Assert.Equal((200, 404), (await Status("GET", $"vendor-bills/{id}/files/{file}", manager.Token), await Status("GET", $"vendor-bills/{id}/files/{file}", await OwnerToken())));
        // Owed, but no expense until money leaves.
        Assert.Empty(await Expenses(owner, property));
        async Task<JsonNode> Vendor() => await Ok("GET", $"vendors/{vendor}", owner);
        Assert.Equal(2500m, (decimal)(await Vendor())["outstanding"]!);
        object part = new { amount = 1000, method = "UPI", reference = "U1" };
        foreach (var _ in new[] { 1, 2 }) Assert.Equal(200, (int)(await Send("POST", $"vendor-bills/{id}/payments", owner, part, "pay-1")).StatusCode);
        Assert.Equal((1500m, "1000"), ((decimal)(await Vendor())["outstanding"]!, Assert.Single(await Expenses(owner, property))["data"]!["amount"]!.ToString()));
        // Two people pay the rest at the same moment.
        var both = Codes(await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Send("POST", $"vendor-bills/{id}/payments", owner, new { amount = 1500, method = "Cash" }))));
        Assert.Single(both, c => c == 200);
        Assert.Single(both, c => c is 400 or 409);
        Assert.Equal((0m, 2), ((decimal)(await Vendor())["outstanding"]!, (await Expenses(owner, property)).Count));
        Assert.Equal(409, await Status("POST", $"vendor-bills/{id}/decision", owner, new { approve = false }));
        // A cancelled expense is owed again.
        var last = (await Expenses(owner, property)).Single(e => e["data"]!["amount"]!.ToString() == "1500");
        await Ok("PATCH", $"records/expenses/{last["id"]}", owner, new { status = "Cancelled" });
        Assert.Equal(1500m, (decimal)(await Vendor())["outstanding"]!);
        var row = (await Report(owner, "vendors"))["rows"]![0]!;
        Assert.Equal((1, 1, 4m, 2500m, 1000m, 1500m), ((int)row[1]!, (int)row[2]!, (decimal)row[3]!, (decimal)row[4]!, (decimal)row[5]!, (decimal)row[6]!));
        Assert.Equal(1000m, (decimal)(await Ok("GET", $"finance/reports/profit-loss?from={today}&to={today}", owner))["rows"]!.AsArray().Last()![5]!);

        // Stock bought on credit is a bill, not an expense.
        var oil = await Item(owner, property, "Oil", "litre");
        Assert.Equal(400, await Status("POST", "stock/purchases", owner, new { propertyId = property, itemId = oil, quantity = 5, amount = 700, payment = "Credit" }));
        Assert.Equal(0m, await Left(owner, property, oil));
        await Ok("POST", "stock/purchases", owner, new { propertyId = property, itemId = oil, quantity = 5, amount = 700, payment = "Credit", vendorId = vendor, billNumber = "INV-8" });
        Assert.Equal((2200m, 2), ((decimal)(await Vendor())["outstanding"]!, (await Expenses(owner, property)).Count));
    }

    [Fact]
    public async Task EveryOperationsReportAddsUpStoredRecords()
    {
        var (owner, resident, _, property, _) = await House();
        var complaint = (int)(await Ok("POST", "resident/requests/complaints", resident, new { data = new { subject = "Socket sparks", priority = "High", details = "x", category = "Electrical" } }))["id"]!;
        await Ok("POST", $"work/{complaint}/costs", owner, new { description = "Socket", amount = 250, method = "Cash" });
        await Ok("PATCH", $"records/complaints/{complaint}", owner, new { status = "Resolved" });
        Assert.Equal(204, await Status("POST", $"resident/complaints/{complaint}/confirm", resident, new { stars = 2 }));
        await Ok("POST", "resident/requests/complaints", resident, new { data = new { subject = "Fan noise", priority = "Low", details = "x", category = "Electrical" } });

        var catalog = (await Ok("GET", "operations/reports", owner)).AsArray().Select(r => r!["key"]!.ToString()).ToList();
        Assert.Equal(OperationsReports.Catalog.Select(r => r.Key), catalog);
        await Parallel.ForEachAsync(catalog, new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (key, _) =>
        {
            var report = await Report(owner, key, $"&propertyId={property}");
            Assert.All(report["rows"]!.AsArray(), r => Assert.Equal(report["columns"]!.AsArray().Count, r!.AsArray().Count));
            foreach (var (format, start) in new[] { ("csv", ""), ("xlsx", "PK"), ("pdf", "%PDF") })
            {
                var file = await Send("GET", $"operations/reports/{key}?from={On(-5)}&to={today}&format={format}", owner);
                Assert.Equal(200, (int)file.StatusCode);
                Assert.StartsWith(start, System.Text.Encoding.Latin1.GetString(await file.Content.ReadAsByteArrayAsync()));
            }
        });
        var times = (await Report(owner, "complaint-times"))["rows"]!.AsArray().Single(r => r![0]!.ToString() == "Electrical")!;
        Assert.Equal((2, 1, 100m), ((int)times[1]!, (int)times[2]!, (decimal)times[4]!));
        Assert.Contains((await Report(owner, "complaints-open"))["rows"]!.AsArray(), r => r![1]!.ToString() == "Fan noise");
        Assert.Equal(250m, (decimal)(await Report(owner, "maintenance-property", $"&propertyId={property}"))["rows"]![0]![2]!);
        Assert.Equal(250m, (decimal)(await Report(owner, "maintenance-room", $"&propertyId={property}"))["rows"]![0]![3]!);
        Assert.Equal((1, 2m, 1), ((int)(await Report(owner, "satisfaction"))["rows"]![0]![1]!, (decimal)(await Report(owner, "satisfaction"))["rows"]![0]![2]!, (int)(await Report(owner, "satisfaction"))["rows"]![0]![4]!));
        Assert.Equal((404, 400, 404), (await Status("GET", "operations/reports/unknown", owner), await Status("GET", $"operations/reports/food?from={today}&to={On(-3)}", owner), await Status("GET", "operations/reports/food?propertyId=999999", owner)));
        // A workspace with nothing in it reports nothing.
        var empty = await OwnerToken();
        foreach (var key in catalog.Where(k => k is not "food-monthly")) Assert.Empty((await Report(empty, key))["rows"]!.AsArray());
    }

    [Fact]
    public async Task OperationsStayInsideTheirWorkspaceAndProperty()
    {
        var (first, second) = (await OwnerToken(), await OwnerToken());
        var (mine, theirs) = (await Tenancy(first), await Tenancy(second));
        var asset = (int)(await Ok("POST", "assets", first, new { propertyId = mine.Property, name = "Secret fridge", category = "Refrigerator" }))["id"]!;
        var item = await Item(first, mine.Property, "Secret rice", opening: 5, openingCost: 10);
        var vendor = (int)(await Ok("POST", "vendors", first, new { name = "Secret vendor", category = "x", phone = "9", propertyIds = new[] { mine.Property } }))["id"]!;
        var order = (int)(await Ok("POST", "work-orders", first, new { vendorId = vendor, propertyId = mine.Property, title = "Secret work" }))["id"]!;
        var bill = (int)(await Ok("POST", "vendor-bills", first, new { vendorId = vendor, propertyId = mine.Property, number = "Secret", amount = 10, billedOn = today }))["id"]!;
        var task = (int)(await Ok("POST", "records/tasks", first, new { propertyId = mine.Property, data = new { subject = "Secret task", priority = "Low", date = today } }))["id"]!;
        var schedule = (int)(await Ok("POST", "schedules", first, new { module = "tasks", propertyId = mine.Property, title = "Secret schedule", nextOn = today, frequency = "Daily" }))["id"]!;
        var staff = (int)(await Ok("POST", "team", first, Person(mine.Property, "Secret person")))["id"]!;
        var inspection = (int)(await Ok("POST", "inspections", first, new { roomId = mine.Room, kind = "Routine", inspectedOn = today, notes = "Secret", items = new[] { new { item = "Secret wall", condition = "Good" } } }))["id"]!;
        var visit = (int)(await Ok("POST", "records/visitors", first, new { propertyId = mine.Property, data = new { name = "Secret guest", phone = "9", date = today, resident = "Asha" } }))["id"]!;
        var code = (await Ok("GET", "gate?view=history", first))["items"]![0]!["code"]!.ToString();
        var plan = (int)(await Ok("POST", "food/plans", first, new { propertyId = mine.Property, name = "Secret plan", meals = new[] { "lunch" } }))["id"]!;
        var recipe = (int)(await Ok("POST", "food/recipes", first, new { dish = "Secret dish", servings = 1, items = new[] { new { itemId = item, quantity = 1 } } }))["id"]!;
        var laundry = (int)(await Ok("POST", "records/laundry", first, new { propertyId = mine.Property, data = new { subject = "Secret", date = today, details = "x" } }))["id"]!;

        // Somebody from another workspace, and a manager of another property in this one.
        var local = await Staff(first, "Manager", await NewProperty(first));
        foreach (var token in new[] { second, local.Token })
        {
            foreach (var path in new[] { $"assets/{asset}", $"work/{task}", $"work/{task}/costs", $"vendor-bills/{bill}/files", $"team/{staff}/salaries", $"inspections/{inspection}/photos", $"gate/pass?code={code}", $"laundry/{laundry}", $"food/day?propertyId={mine.Property}", $"operations/rules/{mine.Property}", $"vendors/{vendor}" })
                Assert.True(404 == await Status("GET", path, token), path);
            foreach (var (method, path, body, allowed) in new (string, string, object, int[])[]
            {
                ("PUT", $"assets/{asset}", new { propertyId = mine.Property, name = "x", category = "x" }, [404]), ("POST", $"assets/{asset}/move", new { propertyId = theirs.Property }, [404]), ("POST", $"assets/{asset}/retire", new { text = "x" }, [404]), ("POST", "stock/purchases", new { propertyId = mine.Property, itemId = item, quantity = 1, amount = 1 }, [400, 404]),
                ("POST", "stock/counts", new { propertyId = mine.Property, itemId = item, counted = 0, reason = "x" }, [400, 404]), ("POST", $"work-orders/{order}/status", new { status = "Completed" }, [404]), ("POST", $"vendor-bills/{bill}/payments", new { amount = 1, method = "Cash" }, [404]), ("POST", "work/assign", new { ids = new[] { task } }, [404]),
                ("PUT", $"work/{task}/plan", new { priority = "Low", dueOn = today }, [404]), ("POST", $"schedules/{schedule}/active", new { on = false }, [404]), ("PUT", $"team/{staff}", Person(mine.Property, "x"), [400, 404]), ("POST", $"inspections/{inspection}/decision", new { approve = true }, [404]), ("POST", $"food/plans/{plan}/residents", new { residentId = mine.Resident, startsOn = today }, [404]),
                ("PUT", $"operations/rules/{mine.Property}", new { visits = new { }, meals = new { }, laundry = new { } }, [404]), ("PATCH", $"records/visitors/{visit}", new { status = "Checked out" }, [404])
            }) { var status = await Status(method, path, token, body); Assert.True(allowed.Contains(status), $"{method} {path} -> {status}"); }
            foreach (var path in new[] { $"gate/hosts?propertyId={mine.Property}", $"inspections/rooms?propertyId={mine.Property}" }) Assert.Empty((await Ok("GET", path, token)).AsArray());
            foreach (var list in new[] { "assets?page=1", "stock?page=1", "stock/movements?page=1", "vendors?page=1", "work-orders?page=1", "vendor-bills?page=1", "work?view=open", "schedules?page=1", "team?page=1", "team/attendance", "inspections?page=1", "gate?view=history", "food/plans", "operations/reports/complaints-open", "operations/reports/vendors", "operations/reports/stock-use", "operations/reports/visitors" })
                Assert.DoesNotContain("Secret", (await Ok("GET", list, token)).ToJsonString());
        }
        Assert.Equal(404, await Status("DELETE", $"food/recipes/{recipe}", second));
        Assert.DoesNotContain("Secret", (await Ok("GET", "stock/items", second)).ToJsonString());
        Assert.Equal(5m, await Left(first, mine.Property, item));
    }

    [Fact]
    public async Task AnEarlierRegisterEntryBecomesAnAsset()
    {
        var owner = await OwnerToken();
        var property = await NewProperty(owner);
        var fields = NestStay.Api.Modules.Operations.RecordCatalog.Modules["inventory"].Fields.ToDictionary(f => f, f => f == "quantity" ? "1" : f == "date" ? today : "Old fan");
        var entry = (int)(await Ok("POST", "records/inventory", owner, new { propertyId = property, data = fields }))["id"]!;
        object asset = new { propertyId = property, name = "Fan", category = "Electrical equipment", sourceRecordId = entry };
        await Ok("POST", "assets", owner, asset);
        Assert.Equal(409, await Status("POST", "assets", owner, asset));
        // The entry is kept, out of the way.
        Assert.Equal("Archived", Database(db => db.Records.IgnoreQueryFilters().Single(r => r.Id == entry).Status));
    }

    [Fact]
    public async Task EveryOperationsAlertOpensAListWithThoseRecords()
    {
        var owner = await OwnerToken();
        var (property, room, resident, _) = await Tenancy(owner);
        var vendor = (int)(await Ok("POST", "vendors", owner, new { name = "Cool", category = "AC", phone = "9", propertyIds = new[] { property } }))["id"]!;
        await Ok("POST", "assets", owner, new { propertyId = property, name = "AC", category = "Air conditioner", warrantyUntil = On(5) });
        var rice = (int)(await Ok("POST", "stock", owner, new { propertyId = property, name = $"Rice {property}", category = "Food", unit = "kg", minimum = 5, opening = 2, openingCost = 100, expiresOn = On(3) }))["id"]!;
        // The owner's and managers' own bills are approved already. One from the kitchen waits.
        await Ok("POST", "stock/purchases", (await Staff(owner, "KitchenManager", property)).Token, new { propertyId = property, itemId = rice, quantity = 1, amount = 100, payment = "Credit", vendorId = vendor, billNumber = "B1" });
        await Ok("POST", "inspections", owner, new { roomId = room, residentId = resident, kind = "Checkout", inspectedOn = today, items = new[] { new { item = "Bed", condition = "Damaged", charge = 200 } } });
        var made = new Dictionary<string, int>();
        foreach (var module in new[] { "servicing", "housekeeping", "tasks" }) made[module] = (int)(await Ok("POST", $"records/{module}", owner, new { propertyId = property, data = new Dictionary<string, string> { ["subject"] = "Late", ["priority"] = "High", ["date"] = today, ["room"] = "1", ["assignee"] = "x" }.Where(f => module == "housekeeping" ? f.Key != "priority" : f.Key is not ("room" or "assignee")).ToDictionary() }))["id"]!;
        Database(db => { foreach (var w in db.WorkItems.IgnoreQueryFilters().Where(w => made.Values.Contains(w.RecordId))) w.DueAt = DateTimeOffset.UtcNow.AddHours(-2); return db.SaveChanges(); });

        var alerts = (await Ok("GET", $"dashboard/action-center?propertyId={property}", owner))["alerts"]!.AsArray().Select(a => (Title: a!["title"]!.ToString(), Page: a["page"]!.ToString(), Status: a["status"]?.ToString())).ToList();
        async Task Opens(string title, string page, string status, string list)
        {
            Assert.Contains((title, page, status), alerts);
            Assert.Equal(title.Split(' ')[0], (await Ok("GET", $"{list}&page=1&propertyId={property}", owner))["total"]!.ToString());
        }
        await Opens("1 overdue service", "Servicing", "Overdue", "work?module=servicing&view=overdue");
        await Opens("1 missed cleaning task", "Work", "Overdue", "work?module=housekeeping&view=overdue");
        await Opens("1 overdue task", "Work", "Overdue", "work?module=tasks&view=overdue");
        await Opens("1 warranty or service contract ending", "Assets", "Ending", "assets?status=Ending");
        await Opens("1 item low in stock", "Inventory", "Low", "stock?status=Low");
        await Opens("1 item expiring soon", "Inventory", "Expiring", "stock?status=Expiring");
        await Opens("1 damage charge to approve", "Assets", "Inspections", "inspections?status=To approve");
        await Opens("1 vendor bill to approve", "Vendors", "Bills", "vendor-bills?status=Submitted");
    }
}
