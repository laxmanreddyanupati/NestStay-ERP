using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Modules.Saas;

// Amounts that earlier versions got wrong. Weekly rent is used where it can be, so that the sums do not depend on the month.
public partial class Workflows
{
    async Task<int> Weekly(string owner, int room, int bed, int joined, decimal rent = 700, decimal deposit = 0) =>
        (int)(await Ok("POST", "residents", owner, new { name = "Resident " + bed, phone = "912345678" + bed, roomId = room, bed, joinedOn = On(joined), deposit, rent, rentPlan = "Weekly" }))["id"]!;
    async Task<JsonNode> Settle(string owner, int resident, int day = 0) => await Ok("POST", "settlements/preview", owner, new { residentId = resident, checkoutOn = On(day) });
    static decimal Unused(JsonNode preview) => preview["lines"]!.AsArray().Where(l => l!["label"]!.ToString().StartsWith("Unused rent")).Sum(l => (decimal)l!["amount"]!);
    async Task<int> Leave(string owner, int resident, int day = 0, decimal payable = 0, decimal refundable = 0)
    {
        var id = (int)(await Ok("POST", "settlements", owner, new { residentId = resident, checkoutOn = On(day) }))["id"]!;
        await Ok("POST", $"settlements/{id}/approve", owner, new { payable, refundable });
        await Ok("POST", $"settlements/{id}/complete", owner, payable > 0 ? new { payment = new { amount = payable, method = "Cash", receivedOn = today, reference = "" } } : new { });
        return id;
    }
    async Task<int> QuietProperty(string owner, string cycle = "Calendar")
    {
        var property = await NewProperty(owner);
        await Ok("PUT", $"billing/settings/{property}", owner, Billing(cycle, shortNotice: false));
        return property;
    }

    // ---- Checkout ----

    [Fact]
    public async Task UnusedRentIsReturnedAtThePriceThatWasReallyCharged()
    {
        var owner = await OwnerToken();
        var property = await QuietProperty(owner);
        int room = await NewRoom(owner, property, "101", 4, 700), dear = await NewRoom(owner, property, "102", 2, 1400);

        // 700 less a discount of 70 is 90 a day. Six of the seven days are not used.
        var discounted = await Weekly(owner, room, 1, 0, deposit: 1000);
        var invoice = (int)(await Ok("GET", $"invoices?residentId={discounted}", owner))[0]!["id"]!;
        await Ok("POST", $"billing/invoices/{invoice}/credit", owner, new { amount = 70, reason = "Friend", discount = true });
        var preview = await Settle(owner, discounted);
        Assert.Equal((540m, 0m, 910m), (Unused(preview), (decimal)preview["payable"]!, (decimal)preview["refundable"]!));
        await Leave(owner, discounted, refundable: 910);
        Assert.Equal((0m, 0m), await Owes(owner, discounted));

        // The rent went up after this week was billed at the old one.
        var raised = await Weekly(owner, room, 2, 0);
        await Ok("PUT", $"billing/plans/{raised}", owner, new { rentPlan = "Weekly", rent = 1400 });
        Assert.Equal(600m, Unused(await Settle(owner, raised)));

        // Three days at 100 and four at 200 is 1100, less a discount of 110. The three days that are left cost 200 each, less a tenth.
        var moved = await Weekly(owner, room, 3, -3);
        await Ok("POST", $"residents/{moved}/transfer", owner, new { roomId = dear, bed = 1, rent = 1400, effectiveDate = today });
        Assert.Equal((1100m, 0m), await Owes(owner, moved));
        invoice = (int)(await Ok("GET", $"invoices?residentId={moved}", owner))[0]!["id"]!;
        await Ok("POST", $"billing/invoices/{invoice}/credit", owner, new { amount = 110, reason = "Friend", discount = true });
        preview = await Settle(owner, moved);
        Assert.Equal((540m, 450m), (Unused(preview), (decimal)preview["payable"]!));
        await Leave(owner, moved, payable: 450);
        Assert.Equal((0m, 0m), await Owes(owner, moved));
    }

    [Fact]
    public async Task RentPaidFromTheDepositGoesBackIntoTheDeposit()
    {
        var owner = await OwnerToken();
        var room = await NewRoom(owner, await QuietProperty(owner), "101", 2, 700);
        var resident = await Weekly(owner, room, 1, 0, deposit: 1000);
        await Ok("POST", "receipts", owner, new { residentId = resident, amount = 200, method = "Cash", receivedOn = today });
        await Ok("POST", $"deposits/{resident}/pay-dues", owner, new { amount = 500, reason = "Agreed" });
        // 600 is not used: 200 of it was paid in cash and 400 came from the deposit, which held 500 more.
        var preview = await Settle(owner, resident);
        Assert.Equal((600m, 0m, 900m, 200m, 900m), (Unused(preview), (decimal)preview["payable"]!, (decimal)preview["depositHeld"]!, (decimal)preview["advanceBack"]!, (decimal)preview["refundable"]! - 200));
        await Leave(owner, resident, refundable: 1100);
        var refunds = (await Ok("GET", $"refunds?residentId={resident}&page=1", owner))["items"]!.AsArray();
        Assert.Equal([("Advance", 200m), ("Deposit", 900m)], refunds.Select(r => (r!["source"]!.ToString(), (decimal)r["amount"]!)).Order());
        Assert.Equal((0m, 0m), await Owes(owner, resident));
    }

    [Fact]
    public async Task ElectricityAfterALateRecordedCheckoutIsChargedOnce()
    {
        var owner = await OwnerToken();
        var property = await QuietProperty(owner);
        var room = await NewRoom(owner, property, "101", 2, 700);
        int stays = await Weekly(owner, room, 1, -10), leaves = await Weekly(owner, room, 2, -10);
        var meter = (int)(await Ok("POST", "meters", owner, new { propertyId = property, scope = "Room", roomId = room, name = "Room 101", rate = 10, fixedCharge = 0, startReading = 0, startOn = On(-9), sharing = "Days" }))["id"]!;
        await Ok("POST", "meters/readings", owner, new { readings = new[] { new { meterId = meter, readOn = today, current = 100 } } });
        // 1000 for ten days. One stayed for all of them and the other for five.
        var preview = await Settle(owner, leaves, -5);
        var power = preview["lines"]!.AsArray().Single(l => l!["label"]!.ToString().StartsWith("Electricity"))!;
        Assert.Equal(333.33m, (decimal)power["amount"]!);
        await Leave(owner, leaves, -5, (decimal)preview["payable"]!, (decimal)preview["refundable"]!);
        var rest = await Ok("GET", $"meters/bill?propertyId={property}", owner);
        Assert.Equal((1, 666.67m), ((int)rest["count"]!, (decimal)rest["total"]!));
        await Ok("POST", "meters/bill", owner, new { propertyId = property, dueDate = On(7), expectedCount = 1, expectedTotal = 666.67m });
        Assert.Equal(1000m, Database(db => db.ElectricityShares.IgnoreQueryFilters().Sum(s => s.Amount)));
        Assert.True(Database(db => db.Invoices.IgnoreQueryFilters().Any(i => i.ResidentId == stays && i.Amount == 666.67m)));
    }

    [Fact]
    public async Task AShortNoticeChargeDoesNotGrowWhileTheSettlementWaits()
    {
        var owner = await OwnerToken();
        var property = await NewProperty(owner);
        await Ok("PUT", $"billing/settings/{property}", owner, Billing());
        var resident = await Weekly(owner, await NewRoom(owner, property, "101", 2, 700), 1, 0);
        decimal Notice(JsonNode p) => p["lines"]!.AsArray().Where(l => l!["label"]!.ToString().StartsWith("Short notice")).Sum(l => (decimal)l!["amount"]!);
        Assert.Equal(3000m, Notice(await Settle(owner, resident)));
        await Ok("POST", "settlements", owner, new { residentId = resident, checkoutOn = today });
        Database(db => db.Settlements.IgnoreQueryFilters().ExecuteUpdate(u => u.SetProperty(s => s.CreatedAt, s => s.CreatedAt.AddDays(-5))));
        // 30 days from the day it was first prepared, which are now 25.
        Assert.Equal(2500m, Notice(await Settle(owner, resident)));
    }

    // ---- Invoices ----

    [Fact]
    public async Task ACancelledOlderWeekIsBilledAgain()
    {
        var owner = await OwnerToken();
        var resident = await Weekly(owner, await NewRoom(owner, await QuietProperty(owner, "Joining"), "101", 2, 700), 1, -21);
        await Ok("PUT", "automations/rent-invoices", owner, new { enabled = true, dueDay = 5 });
        await Ok("POST", "automations/rent-invoices/run", owner);
        Assert.Equal((2800m, 0m), await Owes(owner, resident));
        var second = Database(db => db.Invoices.IgnoreQueryFilters().Single(i => i.ResidentId == resident && i.PeriodStart == Day(-14)).Id);
        await Ok("PUT", $"billing/plans/{resident}", owner, new { rentPlan = "Weekly", rent = 630 });
        await Ok("POST", $"billing/invoices/{second}/cancel", owner, new { reason = "Wrong rent", reissue = true });
        Assert.Equal((2100m, 0m), await Owes(owner, resident));
        foreach (var _ in new int[2]) { NextWindow("rent-invoices"); await Ok("POST", "automations/rent-invoices/run", owner); }
        Assert.Equal((2730m, 0m), await Owes(owner, resident));
        Assert.Equal((Day(-14), Day(-8), 630m), Database(db => db.Invoices.IgnoreQueryFilters().Where(i => i.ResidentId == resident).OrderByDescending(i => i.Id).Select(i => new ValueTuple<DateOnly, DateOnly, decimal>(i.PeriodStart!.Value, i.PeriodEnd!.Value, i.Amount)).First()));
    }

    [Fact]
    public async Task ARoomChangeCorrectsMonthsThatWereBilledAhead()
    {
        var owner = await OwnerToken();
        var property = await QuietProperty(owner);
        int cheap = await NewRoom(owner, property, "101", 1, 3000), dear = await NewRoom(owner, property, "102", 1, 6000);
        var resident = await NewResident(owner, cheap, 1);
        await Ok("POST", "billing/confirm", owner, new { month = NextMonth, propertyId = property, expectedCount = 1, expectedTotal = 3000 });
        await Ok("POST", $"residents/{resident}/transfer", owner, new { roomId = dear, bed = 1, rent = 6000, effectiveDate = today });
        var left = DaysThisMonth - Day(0).Day + 1;
        Assert.Equal(6000m, (decimal)(await Ok("GET", $"invoices?residentId={resident}&month={NextMonth}", owner))[0]!["amount"]!);
        Assert.Equal((3000 + Part(6000, left, DaysThisMonth) - Part(3000, left, DaysThisMonth) + 6000, 0m), await Owes(owner, resident));
    }

    [Fact]
    public async Task APlannedMoveStartsFromTheRentOfThatDay()
    {
        var owner = await OwnerToken();
        var property = await QuietProperty(owner);
        int room = await NewRoom(owner, property, "101", 2, 700), next = await NewRoom(owner, property, "102", 2, 1400);
        var resident = await Weekly(owner, room, 1, 0);
        var move = (int)(await Ok("POST", "transfers", owner, new { residentId = resident, roomId = next, bed = 1, effectiveOn = On(3), reason = "Bigger" }))["id"]!;
        await Ok("PUT", $"billing/plans/{resident}", owner, new { rentPlan = "Weekly", rent = 1050 });
        Assert.Equal(204, await Status("POST", $"transfers/{move}/complete", owner));
        // All seven days are left: from 1050 to 1400, and not from the 700 of the day it was planned.
        Assert.Equal((1050m, 350m), Database(db => (db.Transfers.IgnoreQueryFilters().Single().OldRent, db.InvoiceLines.IgnoreQueryFilters().Single(l => l.Description.StartsWith("Room change")).Amount)));
    }

    // ---- Where money belongs ----

    [Fact]
    public async Task MovingToAnotherPropertyLeavesItsPastFiguresAlone()
    {
        var owner = await OwnerToken();
        int first = await QuietProperty(owner), second = await QuietProperty(owner);
        int room = await NewRoom(owner, first, "101", 2, 1000), other = await NewRoom(owner, second, "201", 2, 1000);
        var resident = await NewResident(owner, room, 1, deposit: 500);
        await Ok("POST", "receipts", owner, new { residentId = resident, amount = 400, method = "Cash", receivedOn = today });
        await Ok("POST", $"deposits/{resident}/deduct", owner, new { amount = 50, reason = "Broken lamp" });
        async Task<(decimal Revenue, decimal Collected, decimal Cash)> Of(int property)
        {
            var report = await Ok("GET", $"finance/reports/property-revenue?from={On(-40)}&to={On(40)}&propertyId={property}", owner);
            var keys = report["columns"]!.AsArray().Select(c => c!["key"]!.ToString()).ToList();
            var row = report["rows"]![0]!.AsArray();
            return ((decimal)row[keys.IndexOf("revenue")]!, (decimal)row[keys.IndexOf("collected")]!, (await Ok("GET", $"cashbook?propertyId={property}&from={today}&to={today}", owner))["items"]!.AsArray().Sum(r => (decimal)r!["amount"]!));
        }
        var before = await Of(first);
        Assert.Equal((1050m, 400m, 900m), before);
        await Ok("POST", $"residents/{resident}/transfer", owner, new { roomId = other, bed = 1, rent = 1000, effectiveDate = today });
        Assert.Equal((before, (0m, 0m, 0m)), (await Of(first), await Of(second)));
        // From now on it is the new property's.
        await Ok("POST", "receipts", owner, new { residentId = resident, amount = 100, method = "Cash", receivedOn = today });
        Assert.Equal((before, (0m, 100m, 100m)), (await Of(first), await Of(second)));
        // A payment that bounced is taken from where it was counted.
        var receipt = Database(db => db.Receipts.IgnoreQueryFilters().Single(r => r.ResidentId == resident && r.Amount == 400).Id);
        await Ok("POST", $"receipts/{receipt}/reverse", owner, new { reason = "Bounced" });
        Assert.Equal((0m, 100m), ((await Of(first)).Collected, (await Of(second)).Collected));
    }

    [Fact]
    public async Task CheapStockAndABookingDepositAreRecordedInFull()
    {
        var owner = await OwnerToken();
        var property = await QuietProperty(owner);
        var salt = await Item(owner, property, "Salt", "g");
        await Ok("POST", "stock/purchases", owner, new { propertyId = property, itemId = salt, quantity = 1_000_000, amount = 333, payment = "Paid", method = "Cash" });
        Assert.Equal((333m, 333m), Database(db => (db.StockBatches.IgnoreQueryFilters().Single(b => b.ItemId == salt).UnitCost * 1_000_000, db.StockMovements.IgnoreQueryFilters().Single(m => m.ItemId == salt && m.Kind == "Purchase").Value)));

        var room = await NewRoom(owner, property, "101", 2, 1000);
        var lead = await NewLead(owner, property);
        await Ok("POST", $"bookings/{lead}/advances", owner, new { amount = 1000, method = "UPI", paidOn = today });
        await Ok("POST", $"bookings/{lead}/check-in", owner, new { roomId = room, bed = 1, joinedOn = today, deposit = 5000, depositMethod = "Cash" });
        async Task<decimal> By(string method) => (await Ok("GET", $"cashbook?propertyId={property}&from={today}&to={today}&method={method}", owner))["items"]!.AsArray().Where(r => r!["kind"]!.ToString() != "Expense").Sum(r => (decimal)r!["amount"]!);
        Assert.Equal((1000m, 4000m), (await By("UPI"), await By("Cash")));
    }

    // ---- What a business pays NestStay ----

    [Fact]
    public void SubscriptionTaxIsRoundedLikeEveryOtherAmount()
    {
        var q = SubscriptionService.Total(new(1, 1, "P", "Monthly", "Now", "New", Day(0), Day(30), 12.25m, 0, 0, "", "", 18, 0, 0, 0, []), 1);
        Assert.Equal((2.21m, 1m, 13.46m), (q.Tax, q.Credit, q.Total));
    }

    [Fact]
    public async Task AnOldOrderPaidAfterThePlanEndedGivesEveryDayThatWasPaidFor()
    {
        var bank = new TestBank();
        using var server = Selling(bank);
        var platform = await PlatformToken();
        int small = await NewPlan(platform, "small", Terms(monthly: 600)), large = await NewPlan(platform, "large", Terms(monthly: 1500));
        var owner = await OwnerToken();
        var tenant = TenantOf(owner);
        await Buy(bank, owner, small);
        var upgrade = (int)(await Ok("POST", "subscription/order", owner, new { planId = large, cycle = "Monthly" }))["id"]!;
        // Forty days go by: the month ended, then the days of grace.
        Database(db => db.Subscriptions.IgnoreQueryFilters().Where(s => s.TenantId == tenant).ExecuteUpdate(u => u.SetProperty(s => s.StartsOn, Day(-40)).SetProperty(s => s.EndsOn, Day(-11))));
        Database(db => db.SubscriptionInvoices.IgnoreQueryFilters().Where(i => i.TenantId == tenant).ExecuteUpdate(u => u.SetProperty(i => i.PeriodStart, Day(-40)).SetProperty(i => i.PeriodEnd, Day(-11))));
        await OnDay(server, Day(-10));
        await OnDay(server, Day(0));
        Assert.Equal("Expired", PlanOf(tenant).Status);
        // The upgrade was priced with days that no longer exist. The renewal can still be paid.
        string State(int id) => Database(db => db.SubscriptionInvoices.IgnoreQueryFilters().Single(i => i.Id == id).Status);
        Assert.Equal("Void", State(upgrade));
        var renewal = Database(db => db.SubscriptionInvoices.IgnoreQueryFilters().AsNoTracking().Single(i => i.TenantId == tenant && i.Status == "Open"));
        Assert.Equal((Day(-10), 600m), (renewal.PeriodStart, renewal.Total));
        await PayInvoice(bank, owner, renewal.Id);
        Assert.Equal(("Active", Day(0), Day(0).AddMonths(1).AddDays(-1)), (PlanOf(tenant).Status, PlanOf(tenant).StartsOn, PlanOf(tenant).EndsOn!.Value));
        Assert.Equal(Day(0), Database(db => db.SubscriptionInvoices.IgnoreQueryFilters().Single(i => i.Id == renewal.Id).PeriodStart));
    }

    [Fact]
    public async Task PayingOneOfTwoOpenOrdersClosesTheOther()
    {
        var bank = new TestBank();
        using var server = Selling(bank);
        var platform = await PlatformToken();
        int small = await NewPlan(platform, "small", Terms(monthly: 600)), large = await NewPlan(platform, "large", Terms(monthly: 1500));
        var owner = await OwnerToken();
        var tenant = TenantOf(owner);
        await Buy(bank, owner, small);
        var end = PlanOf(tenant).EndsOn!.Value;
        var upgrade = (int)(await Ok("POST", "subscription/order", owner, new { planId = large, cycle = "Monthly" }))["id"]!;
        await OnDay(server, end.AddDays(-2));
        List<(string Purpose, string Status)> Bills() => Database(db => db.SubscriptionInvoices.IgnoreQueryFilters().Where(i => i.TenantId == tenant).OrderBy(i => i.Id).Select(i => new { i.Purpose, i.Status }).ToList()).Select(i => (i.Purpose, i.Status)).ToList();
        Assert.Equal([("New", "Paid"), ("Upgrade", "Open"), ("Renewal", "Open")], Bills());
        var renewal = Database(db => db.SubscriptionInvoices.IgnoreQueryFilters().Single(i => i.TenantId == tenant && i.Purpose == "Renewal").Id);
        // Someone already has the renewal's payment page open.
        var late = await Ok("POST", $"subscription/invoices/{renewal}/pay", owner);
        await PayInvoice(bank, owner, upgrade);
        Assert.Equal([("New", "Paid"), ("Upgrade", "Paid"), ("Renewal", "Void")], Bills());
        Assert.Equal(409, await Status("POST", $"subscription/invoices/{renewal}/pay", owner));
        // That page is used all the same. The money is kept for them and the plan does not change.
        await Hook("public/platform-gateway", bank.Message("payment.captured", bank.PayFor(late["providerOrderId"]!.ToString())), eventId: "evt_late");
        Assert.Equal((600m, 1500m), (Database(db => db.SubscriptionCredits.IgnoreQueryFilters().Where(c => c.TenantId == tenant).Sum(c => c.Amount)), PlanOf(tenant).Price));
    }

    [Fact]
    public async Task MoneyKeptAsCreditIsNotAlsoReturned()
    {
        var bank = new TestBank();
        using var server = Selling(bank);
        var platform = await PlatformToken();
        var plan = await NewPlan(platform, "grow", Terms(monthly: 1000));
        var owner = await OwnerToken();
        var tenant = TenantOf(owner);
        var invoice = (int)(await Ok("POST", "subscription/order", owner, new { planId = plan, cycle = "Monthly" }))["id"]!;
        var early = await Ok("POST", $"subscription/invoices/{invoice}/pay", owner);
        Database(db => db.SubscriptionPayments.IgnoreQueryFilters().ExecuteUpdate(u => u.SetProperty(p => p.CreatedAt, p => p.CreatedAt.AddHours(-1))));
        var (settled, _) = await PayInvoice(bank, owner, invoice);
        // The first page was still open, and is paid as well.
        await Hook("public/platform-gateway", bank.Message("payment.captured", bank.PayFor(early["providerOrderId"]!.ToString())), eventId: "evt_twice");
        decimal Credit() => Database(db => db.SubscriptionCredits.IgnoreQueryFilters().Where(c => c.TenantId == tenant).Sum(c => c.Amount));
        Assert.Equal(1000m, Credit());
        var path = $"super-admin/businesses/{tenant}/payments/{early["id"]}/refund";
        // The provider says no: the credit is theirs again.
        bank.RefuseRefunds = true;
        Assert.Equal("Failed", (await Ok("POST", path, platform, new { amount = 400, reason = "Asked" }))["status"]!.ToString());
        Assert.Equal(1000m, Credit());
        bank.RefuseRefunds = false;
        await Ok("POST", path, platform, new { amount = 400, reason = "Asked" });
        Assert.Equal(600m, Credit());
        // Some of it is spent, so no more than the rest can be returned.
        Assert.Equal(204, await Status("POST", $"super-admin/businesses/{tenant}/credit", platform, new { amount = -500, reason = "Used" }));
        await Refused(409, "INR 100.00", "POST", path, platform, new { amount = 600, reason = "Asked" });
        await Ok("POST", path, platform, new { amount = 100, reason = "Asked" });
        Assert.Equal(0m, Credit());
        // The payment that bought the plan has nothing to do with credit.
        await Ok("POST", $"super-admin/businesses/{tenant}/payments/{settled}/refund", platform, new { amount = 1000, reason = "Agreed" });
        Assert.Equal((0m, 1500m), (Credit(), Database(db => db.SubscriptionRefunds.IgnoreQueryFilters().Where(r => r.Status == "Paid").Sum(r => r.Amount))));
    }
}
