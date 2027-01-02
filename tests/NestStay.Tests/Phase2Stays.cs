using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NestStay.Api.Modules.Automation;

public partial class Workflows
{
    async Task<int> NewLead(string token, int? property, string name = "Devi", string phone = "9000011111", object? extra = null)
    {
        var body = JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(new { name, phone, propertyId = property, sharing = "Double", date = On(5), source = "Phone" }))!.AsObject();
        if (extra != null) foreach (var (key, value) in JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(extra))!.AsObject()) body[key] = value?.DeepClone();
        return (int)(await Ok("POST", "bookings", token, body))["lead"]!["id"]!;
    }
    async Task<JsonNode> Lead(string token, int id) => (await Ok("GET", $"bookings/{id}", token))["lead"]!;
    // Background work that needs no setting, as the scheduler runs it.
    async Task RunScheduler()
    {
        using var scope = api.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<AutomationService>().RunAlways(default);
    }
    void NextWindow(string key) => Database(db => db.AutomationRuns.IgnoreQueryFilters().Where(r => r.Key == key).ExecuteUpdate(s => s.SetProperty(r => r.PeriodKey, r => "w" + r.Id)));

    [Fact]
    public async Task ABookingMovesFromEnquiryToCheckIn()
    {
        var owner = await OwnerToken();
        var property = await NewProperty(owner);
        var room = await NewRoom(owner, property, "101", 2, 6000);
        var desk = await Staff(owner, "Receptionist", property);
        var lead = await NewLead(desk.Token, property, extra: new { assigneeUserId = desk.Id, budget = 7000, followUpOn = today, notes = "Prefers quiet" });
        var first = await Lead(desk.Token, lead);
        Assert.Equal(("New", "Receptionist person", 7000m), (first["status"]!.ToString(), first["assignee"]!.ToString(), (decimal)first["budget"]!));
        Assert.Equal(1, (int)(await Ok("GET", "bookings?status=Follow-up%20due", desk.Token))["total"]!);

        // The same person, however the number is written, is recognised. Staff can still choose to keep both.
        object Again(bool allow) => new { name = "Devi K", phone = "+91 90000-11111", propertyId = property, allowDuplicate = allow };
        var refused = await Send("POST", "bookings", desk.Token, Again(false));
        Assert.Equal(409, (int)refused.StatusCode);
        Assert.Contains($"ENQ-{lead:D6}", (await Body(refused))["message"]!.ToString());
        Assert.Equal(201, await Status("POST", "bookings", desk.Token, Again(true)));
        Assert.Single((await Lead(desk.Token, lead))["duplicates"]!.AsArray());

        await Ok("POST", $"bookings/{lead}/notes", desk.Token, new { kind = "Call", note = "Wants a window bed", followUpOn = On(1) });
        foreach (var bad in new object[] { new { status = "Visit scheduled" }, new { status = "Visit scheduled", visitAt = DateTimeOffset.UtcNow.AddDays(-2) }, new { status = "Lost" }, new { status = "Reserved" }, new { status = "Checked in" }, new { status = "Sold" }, new { status = "New" } })
            Assert.Equal(400, await Status("POST", $"bookings/{lead}/stage", desk.Token, bad));
        await Ok("POST", $"bookings/{lead}/stage", desk.Token, new { status = "Visit scheduled", visitAt = DateTimeOffset.UtcNow.AddDays(1) });
        await Ok("POST", $"bookings/{lead}/stage", desk.Token, new { status = "Visit scheduled", visitAt = DateTimeOffset.UtcNow.AddDays(2) });
        await Ok("POST", $"bookings/{lead}/stage", desk.Token, new { status = "Visited" });
        Assert.Equal(400, await Status("POST", $"bookings/{lead}/reserve", desk.Token, new { roomId = room, bed = 1, hours = 0 }));
        var held = (await Ok("POST", $"bookings/{lead}/reserve", desk.Token, new { roomId = room, bed = 1, hours = 24 }))["lead"]!;
        Assert.Equal(("Reserved", 1), (held["status"]!.ToString(), (int)held["hold"]!["bed"]!));
        // Choosing another bed moves the hold rather than adding one.
        await Ok("POST", $"bookings/{lead}/reserve", desk.Token, new { roomId = room, bed = 2 });
        Assert.Equal([1], (await Ok("GET", $"rooms/{room}/free-beds", owner)).AsArray().Select(x => (int)x!));
        Assert.Equal(409, await Status("PUT", $"rooms/{room}/beds/2", owner, new { status = "Available", note = "", previousStatus = "Reserved", previousNote = "Devi" }));

        var advance = new { amount = 2000, method = "UPI", paidOn = today, reference = "UTR 1" };
        foreach (var _ in new int[3]) Assert.Equal(200, (int)(await Send("POST", $"bookings/{lead}/advances", desk.Token, advance, "adv-1")).StatusCode);
        Assert.Equal(409, (int)(await Send("POST", $"bookings/{lead}/advances", desk.Token, advance with { amount = 1 }, "adv-1")).StatusCode);
        Assert.Equal(2000m, (decimal)(await Lead(desk.Token, lead))["advance"]!);
        var confirmed = (await Ok("POST", $"bookings/{lead}/stage", desk.Token, new { status = "Confirmed" }))["lead"]!;
        Assert.Null(confirmed["hold"]!["expiresAt"]);

        // Front desk cannot admit. The advance has to be part of the deposit.
        Assert.Equal(403, await Status("POST", $"bookings/{lead}/check-in", desk.Token, new { joinedOn = today, deposit = 9000 }));
        Assert.Equal(400, await Status("POST", $"bookings/{lead}/check-in", owner, new { joinedOn = today, deposit = 1000 }));
        var admitted = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Send("POST", $"bookings/{lead}/check-in", owner, new { joinedOn = today, deposit = 9000 })));
        Assert.Equal([201, 409, 409, 409], Codes(admitted));
        var resident = (int)(await Lead(owner, lead))["residentId"]!;
        var stay = (await Ok("GET", $"residents?residentId={resident}", owner))[0]!;
        Assert.Equal(("Devi", 2, 9000m), (stay["name"]!.ToString(), (int)stay["bed"]!, (decimal)stay["deposit"]!));
        var detail = await Ok("GET", $"bookings/{lead}", owner);
        Assert.Equal("Applied", detail["advances"]![0]!["status"]!.ToString());
        Assert.Equal(["Checked in", "Confirmed", "Reserved", "Reserved", "Visited", "Visit scheduled", "Visit scheduled", "New"], detail["events"]!.AsArray().Where(e => e!["kind"]!.ToString() == "Stage").Select(e => e!["toStatus"]!.ToString()));
        var report = await Ok("GET", "bookings/report", owner);
        Assert.Equal((2, 1, 50m), ((int)report["leads"]!, (int)report["checkedIn"]!, (decimal)report["conversion"]!));
        Assert.Equal(1, (int)report["funnel"]!.AsArray().Single(f => f!["stage"]!.ToString() == "Visited")!["count"]!);
    }

    [Fact]
    public async Task ManyBookingsNeverShareABed()
    {
        var owner = await OwnerToken();
        var property = await NewProperty(owner);
        int room = await NewRoom(owner, property, "101", 2), other = await NewRoom(owner, property, "102", 1);
        var mover = await NewResident(owner, other, 1, "Mover", "9888888888");
        var leads = new List<int>();
        for (var i = 0; i < 8; i++) leads.Add(await NewLead(owner, property, "Lead " + i, $"900001111{i}"));
        // Eight bookings, a move and an admission all want bed 1.
        var attempts = leads.Select(l => Send("POST", $"bookings/{l}/reserve", owner, new { roomId = room, bed = 1 }))
            .Append(Send("POST", "transfers", owner, new { residentId = mover, roomId = room, bed = 1, effectiveOn = On(3), reason = "Bigger room" }))
            .Append(Send("POST", "residents", owner, new { name = "Guest", phone = "9", roomId = room, bed = 1, joinedOn = today, deposit = 0 }));
        var codes = Codes(await Task.WhenAll(attempts));
        Assert.Single(codes, c => c is 200 or 201);
        Assert.Equal(9, codes.Count(c => c == 409));
        Assert.Equal(1, Database(db => db.BedHolds.IgnoreQueryFilters().Count(h => h.RoomId == room && h.Bed == 1) + db.Residents.IgnoreQueryFilters().Count(r => r.RoomId == room && r.Bed == 1 && r.Status == "Active")));
        // Those who were refused kept their stage.
        Assert.InRange((int)(await Ok("GET", "bookings?status=Reserved", owner))["total"]!, 0, 1);
        Assert.True((int)(await Ok("GET", "bookings?status=New", owner))["total"]! >= 7);
    }

    [Fact]
    public async Task ALapsedReservationReturnsToFollowUp()
    {
        var owner = await OwnerToken();
        var property = await NewProperty(owner);
        var room = await NewRoom(owner, property, "101", 1);
        var lead = await NewLead(owner, property);
        await Ok("POST", $"bookings/{lead}/reserve", owner, new { roomId = room, bed = 1 });
        var soon = DateTimeOffset.UtcNow.AddHours(3);
        Database(db => db.BedHolds.IgnoreQueryFilters().Where(h => h.RoomId == room).ExecuteUpdate(s => s.SetProperty(h => h.ExpiresAt, soon)));
        Assert.Contains("1 bed reservation ending within a day", (await Ok("GET", "notifications/summary", owner)).ToJsonString());
        var past = DateTimeOffset.UtcNow.AddMinutes(-1);
        Database(db => db.BedHolds.IgnoreQueryFilters().Where(h => h.RoomId == room).ExecuteUpdate(s => s.SetProperty(h => h.ExpiresAt, past)));
        // No setting is needed, and several passes at once do the work one time.
        await Task.WhenAll(RunScheduler(), RunScheduler(), RunScheduler());
        var after = await Lead(owner, lead);
        Assert.Equal(("Contacted", today), (after["status"]!.ToString(), after["followUpOn"]!.ToString()));
        Assert.Null(after["hold"]);
        Assert.Equal(1, Database(db => db.RecordEvents.IgnoreQueryFilters().Count(e => e.RecordId == lead && e.Kind == "Reservation expired")));
        Assert.Equal("1 reservation(s) ended", (await Ok("GET", "automations/runs?page=1", owner))["items"]!.AsArray().Single()!["summary"]!.ToString());
        Assert.Contains("Reservations ended", (await Ok("GET", "notifications", owner)).ToJsonString());
        Assert.Contains("1 booking follow-up due", (await Ok("GET", "notifications/summary", owner)).ToJsonString());
    }

    [Fact]
    public async Task TheWaitingListIsToldOnceWhenABedSuits()
    {
        var owner = await OwnerToken();
        var property = await NewProperty(owner);
        var room = await NewRoom(owner, property, "101", 1, 8000, true);
        var resident = await NewResident(owner, room, 1);
        var suits = await NewLead(owner, property, "Farah", "9000022222", new { sharing = "Single", cooling = "AC", budget = 9000, email = "farah@example.test" });
        var cheap = await NewLead(owner, property, "Gita", "9000033333", new { sharing = "Single", budget = 5000 });
        foreach (var lead in new[] { suits, cheap }) await Ok("POST", $"bookings/{lead}/stage", owner, new { status = "Waitlisted" });
        await Ok("PUT", "automations/waitlist-matches", owner, new { enabled = true, email = true });
        async Task<string> Run() { NextWindow("waitlist-matches"); await Ok("POST", "automations/waitlist-matches/run", owner); return (await Ok("GET", "automations/runs?page=1&search=waitlist", owner))["items"]![0]!["summary"]!.ToString(); }
        Assert.Equal("0 new match(es), 0 email(s) queued", await Run());
        var invoice = (int)(await Ok("GET", "invoices", owner))[0]!["id"]!;
        await Ok("POST", "payments", owner, new { invoiceId = invoice, amount = 8000, method = "Cash", paidOn = today });
        await Ok("POST", $"residents/{resident}/checkout", owner, new { checkoutDate = today, applyRent = 0, refund = 0 });
        Assert.Equal("1 new match(es), 1 email(s) queued", await Run());
        Assert.Equal("0 new match(es), 0 email(s) queued", await Run());
        var list = (await Ok("GET", "bookings/waitlist", owner)).AsArray();
        Assert.Equal(["101"], list.Single(l => (int)l!["id"]! == suits)!["matches"]!.AsArray().Select(m => m!["room"]!.ToString()));
        Assert.Empty(list.Single(l => (int)l!["id"]! == cheap)!["matches"]!.AsArray());
    }

    [Fact]
    public async Task TransfersArePreviewedScheduledAndRecorded()
    {
        var owner = await OwnerToken();
        var property = await NewProperty(owner);
        int from = await NewRoom(owner, property, "101", 2, 5000), to = await NewRoom(owner, property, "102", 2, 7000);
        await Ok("PATCH", $"admin/rooms/{to}", owner, new { propertyId = property, number = "102", floor = 1, capacity = 2, rent = 7000, isAc = false, deposit = 14000 });
        var resident = await NewResident(owner, from, 1, deposit: 10000);
        var preview = await Ok("GET", $"transfers/preview?residentId={resident}&roomId={to}&bed=2&effectiveOn={On(4)}", owner);
        Assert.Equal((5000m, 7000m, 2000m, 4000m, true), ((decimal)preview["currentRent"]!, (decimal)preview["newRent"]!, (decimal)preview["monthlyDifference"]!, (decimal)preview["depositDifference"]!, (bool)preview["available"]!));
        foreach (var bad in new object[] { new { residentId = resident, roomId = to, bed = 9, effectiveOn = On(4), reason = "x" }, new { residentId = resident, roomId = to, bed = 2, effectiveOn = On(-1), reason = "x" }, new { residentId = resident, roomId = to, bed = 2, effectiveOn = On(4), reason = "" } })
            Assert.InRange(await Status("POST", "transfers", owner, bad), 400, 409);
        var plan = await Ok("POST", "transfers", owner, new { residentId = resident, roomId = to, bed = 2, effectiveOn = On(4), reason = "Closer to work" });
        Assert.Equal("Scheduled", plan["status"]!.ToString());
        // Still in the old bed, with the new one kept for them.
        Assert.Equal(5000m, (decimal)(await Ok("GET", $"residents?residentId={resident}", owner))[0]!["rent"]!);
        Assert.Equal([1], (await Ok("GET", $"rooms/{to}/free-beds", owner)).AsArray().Select(x => (int)x!));
        Assert.Equal(409, await Status("POST", "transfers", owner, new { residentId = resident, roomId = to, bed = 1, effectiveOn = On(5), reason = "Again" }));
        Assert.Equal(409, await Status("DELETE", $"admin/records/transfers/{plan["id"]}", owner));
        await RunScheduler();
        Assert.Equal("Scheduled", (await Ok("GET", "transfers", owner))["items"]![0]!["status"]!.ToString());
        var due = Day(0);
        var id = (int)plan["id"]!;
        Database(db => db.Transfers.IgnoreQueryFilters().Where(t => t.RecordId == id).ExecuteUpdate(s => s.SetProperty(t => t.EffectiveOn, due)));
        await Task.WhenAll(RunScheduler(), RunScheduler());
        var row = (await Ok("GET", "transfers", owner))["items"]![0]!;
        Assert.Equal(("Completed", 5000m, 7000m, 4000m), (row["status"]!.ToString(), (decimal)row["oldRent"]!, (decimal)row["newRent"]!, (decimal)row["depositDifference"]!));
        var profile = await Ok("GET", $"residents/{resident}/profile", owner);
        Assert.Equal(["102 2 7000 open", "101 1 5000 closed"], profile["stays"]!.AsArray().Select(s => $"{s!["room"]} {s["bed"]} {(decimal)s["rent"]!:0} {(s["toDate"] == null ? "open" : "closed")}"));
        // The past is untouched: the first invoice and the deposit are as they were.
        Assert.Equal(5000m, (decimal)(await Ok("GET", "invoices", owner))[0]!["amount"]!);
        Assert.Equal(10000m, (decimal)profile["profile"]!["deposit"]!);
        Assert.Equal(["Requested", "Scheduled", "Completed"], (await Ok("GET", $"transfers/{id}/events", owner)).AsArray().Select(e => e!["toStatus"]!.ToString()));

        // A resident's own request: refused with a reason, then approved for a later day and cancelled, which frees the bed.
        async Task<int> Ask() => (int)(await Ok("POST", "records/transfers", owner, new { residentId = resident, data = new { roomId = from.ToString(), bed = "1", reason = "Back" } }))["id"]!;
        var asked = await Ask();
        Assert.Equal(400, await Status("POST", $"transfers/{asked}/reject", owner, new { }));
        Assert.Equal(204, await Status("POST", $"transfers/{asked}/reject", owner, new { reason = "Room is full soon" }));
        asked = await Ask();
        await Ok("POST", $"transfers/{asked}/approve", owner, new { effectiveOn = On(9), rent = 5200 });
        Assert.DoesNotContain(1, (await Ok("GET", $"rooms/{from}/free-beds", owner)).AsArray().Select(x => (int)x!));
        await Ok("POST", $"transfers/{asked}/cancel", owner, new { reason = "Changed mind" });
        Assert.Contains(1, (await Ok("GET", $"rooms/{from}/free-beds", owner)).AsArray().Select(x => (int)x!));
        // Leaving cancels a planned move and gives its bed back.
        asked = await Ask();
        await Ok("POST", $"transfers/{asked}/approve", owner, new { effectiveOn = On(9) });
        await Ok("POST", $"residents/{resident}/checkout", owner, new { checkoutDate = today, applyRent = 5000, refund = 5000 });
        Assert.Equal(2, (await Ok("GET", $"rooms/{from}/free-beds", owner)).AsArray().Count);
        Assert.Equal(0, Database(db => db.Occupancies.IgnoreQueryFilters().Count(o => o.ResidentId == resident && o.ToDate == null)));
    }

    [Fact]
    public async Task NoticesFeedTheVacancyForecastWithoutFreeingTheBedEarly()
    {
        var owner = await OwnerToken();
        var property = await NewProperty(owner);
        var room = await NewRoom(owner, property, "101", 4);
        int a = await NewResident(owner, room, 1, "Asha"), b = await NewResident(owner, room, 2, "Bela", "9222222222"), c = await NewResident(owner, room, 3, "Chitra", "9333333333");
        async Task<int> Notice(int resident, int days) => (int)(await Ok("POST", "move-outs", owner, new { residentId = resident, date = On(days), reason = "Leaving" }))["id"]!;
        int first = await Notice(a, 5), second = await Notice(b, 25);
        Assert.Equal(409, await Status("POST", "move-outs", owner, new { residentId = a, date = On(9), reason = "Again" }));
        await Ok("PATCH", $"residents/{c}/stay", owner, new { expectedVacating = On(50) });
        async Task<string> Windows() => string.Join(" ", (await Ok("GET", $"vacancies?propertyId={property}", owner))["windows"]!.AsArray().Select(w => $"{w!["days"]}:{w["confirmed"]}+{w["expected"]}"));
        Assert.Equal("7:0+0 15:0+0 30:0+0 60:0+1", await Windows());
        var decided = await Ok("POST", $"move-outs/{first}/approve", owner, new { });
        Assert.Equal((true, 30), ((bool)decided["shortNotice"]!, (int)decided["noticeDays"]!));
        // The general records screen reaches the same result.
        await Ok("PATCH", $"records/vacating/{second}", owner, new { status = "Approved" });
        Assert.Equal("7:1+0 15:1+0 30:2+0 60:2+1", await Windows());
        Assert.Equal(On(25), (await Ok("GET", $"residents?residentId={b}", owner))[0]!["expectedVacating"]!.ToString());
        // Occupied until they leave, whatever the forecast says.
        Assert.Equal([4], (await Ok("GET", $"rooms/{room}/free-beds", owner)).AsArray().Select(x => (int)x!));
        Assert.Equal(409, await Status("POST", "residents", owner, new { name = "Dia", phone = "9", roomId = room, bed = 1, joinedOn = today, deposit = 0 }));
        Assert.Equal(1, (int)(await Ok("GET", $"vacancies?propertyId={property}", owner))["freeNow"]!);

        await Ok("POST", $"move-outs/{first}/extend", owner, new { date = On(40), note = "Needs more time" });
        Assert.Equal("7:0+0 15:0+0 30:1+0 60:2+1", await Windows());
        await Ok("POST", $"move-outs/{second}/cancel", owner, new { note = "Staying" });
        Assert.Equal("7:0+0 15:0+0 30:0+0 60:1+1", await Windows());
        Assert.Null((await Ok("GET", $"residents?residentId={b}", owner))[0]!["expectedVacating"]);
        Assert.Equal(409, await Status("POST", $"move-outs/{second}/extend", owner, new { date = On(40) }));
        var third = await Notice(b, 10);
        Assert.Equal(400, await Status("POST", $"move-outs/{third}/reject", owner, new { }));
        await Ok("POST", $"move-outs/{third}/reject", owner, new { note = "Contract runs to June" });
        Assert.Equal(["", "Approved", "Approved"], (await Ok("GET", $"move-outs/{first}", owner))["events"]!.AsArray().Select((e, i) => i == 0 ? e!["fromStatus"]!.ToString() : e!["toStatus"]!.ToString()));
        // Past the date but still here: an alert, not a free bed.
        var past = Day(-2);
        Database(db => db.Residents.IgnoreQueryFilters().Where(r => r.Id == a).ExecuteUpdate(s => s.SetProperty(r => r.ExpectedVacating, past)));
        Database(db => db.Records.IgnoreQueryFilters().Where(r => r.Id == first).ExecuteUpdate(s => s.SetProperty(r => r.RecordDate, past)));
        Assert.Single((await Ok("GET", $"vacancies?propertyId={property}", owner))["overdue"]!.AsArray());
        Assert.Contains("1 resident past their checkout date", (await Ok("GET", "notifications/summary", owner)).ToJsonString());
    }

    [Fact]
    public async Task ResidentsWithdrawAPendingNoticeThemselves()
    {
        var owner = await TokenFor("owner@neststay.local");
        var me = await ResidentToken();
        Assert.Equal(409, await Status("POST", "resident/notice/withdraw", me));
        await Ok("POST", "resident/requests/vacating", me, new { data = new { date = On(30), details = "Moving" } });
        Assert.Equal(204, await Status("POST", "resident/notice/withdraw", me));
        await Ok("POST", "resident/requests/vacating", me, new { data = new { date = On(31), details = "Moving after all" } });
        var notice = (await Ok("GET", "records/vacating?page=1&status=Requested", owner))["items"]!.AsArray().Single()!["id"]!;
        await Ok("POST", $"move-outs/{notice}/approve", owner, new { });
        // Once approved, others may be relying on the date.
        Assert.Equal(409, await Status("POST", "resident/notice/withdraw", me));
    }

    [Fact]
    public async Task RentFollowsThePropertysBillingPreferences()
    {
        var owner = await OwnerToken();
        var property = await NewProperty(owner);
        var room = await NewRoom(owner, property, "101", 2, 3100);
        await Ok("PUT", $"properties/{property}/profile", owner, new { prorateFirstMonth = true });
        var joined = Day(0).AddMonths(-1);
        joined = new DateOnly(joined.Year, joined.Month, 11);
        await Ok("POST", "residents", owner, new { name = "Asha", phone = "9", roomId = room, bed = 1, joinedOn = joined, deposit = 0 });
        var days = DateTime.DaysInMonth(joined.Year, joined.Month);
        Assert.Equal(Math.Round(3100m * (days - 10) / days, 2, MidpointRounding.AwayFromZero), (decimal)(await Ok("GET", "invoices", owner))[0]!["amount"]!);
        await Ok("PUT", $"properties/{property}/profile", owner, new { rentDueDay = 28 });
        await Ok("PUT", "automations/rent-invoices", owner, new { enabled = true, dueDay = 3 });
        await Ok("POST", "automations/rent-invoices/run", owner);
        var due = new DateOnly(Day(0).Year, Day(0).Month, 28);
        Assert.Equal((due < Day(0) ? Day(0) : due).ToString("yyyy-MM-dd"), (await Ok("GET", $"invoices?month={today[..7]}", owner))[0]!["dueDate"]!.ToString());
    }
}
