using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Modules.Billing;
using NestStay.Domain;

public partial class Workflows
{
    static readonly DateOnly MonthStart = new(Day(0).Year, Day(0).Month, 1);
    static string NextMonth => MonthStart.AddMonths(1).ToString("yyyy-MM");
    static int DaysThisMonth => DateTime.DaysInMonth(Day(0).Year, Day(0).Month);
    static decimal Part(decimal rent, int days, int of) => decimal.Round(rent * days / of, 2, MidpointRounding.AwayFromZero);

    static object Billing(string cycle = "Calendar", string lateFee = "None", decimal fee = 0, int grace = 0, decimal cap = 0, bool prorateFirst = false, bool transfers = true, bool unused = true, bool shortNotice = true, decimal approvalOver = 0) => new
    {
        billingCycle = cycle, rentDueDay = 5, paymentDueDays = 3, prorateFirstMonth = prorateFirst, prorateTransfers = transfers, creditUnusedDays = unused, chargeShortNotice = shortNotice,
        lateFeeMode = lateFee, lateFeeAmount = fee, lateFeeGraceDays = grace, lateFeeCap = cap, expenseApprovalOver = approvalOver
    };
    async Task<JsonNode> Account(string token, int resident) => await Ok("GET", $"accounts/{resident}", token);
    async Task<(decimal Due, decimal Advance)> Owes(string token, int resident) { var a = await Account(token, resident); return ((decimal)a["due"]!, (decimal)a["advance"]!); }
    // Sent together: exactly one succeeds and every other is refused.
    async Task Once(int times, int accepted, int refused, Func<Task<HttpResponseMessage>> send)
    {
        var codes = Codes(await Task.WhenAll(Enumerable.Range(0, times).Select(_ => send())));
        Assert.Equal(new[] { accepted }.Concat(Enumerable.Repeat(refused, times - 1)), codes);
    }
    async Task Refused(int status, string text, string method, string path, string token, object? body = null)
    {
        var response = await Send(method, path, token, body);
        var answer = await response.Content.ReadAsStringAsync();
        Assert.True((int)response.StatusCode == status && answer.Contains(text), $"{method} {path}: {(int)response.StatusCode} {answer}");
    }
    async Task<byte[]> Bytes(string path, string token) { var response = await Send("GET", path, token); Assert.Equal(200, (int)response.StatusCode); return await response.Content.ReadAsByteArrayAsync(); }

    [Fact]
    public void RentPeriodsFollowTheCalendarOrTheJoiningDay()
    {
        RentTerms Terms(string plan, string cycle, string joined, decimal rent) => new(plan, cycle, DateOnly.Parse(joined), rent, true, 3);
        DateOnly D(string text) => DateOnly.Parse(text);
        var calendar = Terms("Monthly", "Calendar", "2027-02-15", 2800);
        var february = calendar.PeriodAt(D("2027-02-20"));
        Assert.Equal(("rent:2027-02", D("2027-02-01"), D("2027-02-28")), (february.Key, february.Start, february.End));
        Assert.Equal((1400m, 2800m), (calendar.Charge(february, D("2027-02-15"), february.End), calendar.Charge(february, february.Start, february.End)));

        // Joined on the 31st: short months end early and the next long one starts on the 31st again.
        var joining = Terms("Monthly", "Joining", "2027-01-31", 3100);
        Assert.Equal((D("2027-02-28"), D("2027-03-30")), (joining.PeriodAt(D("2027-03-01")).Start, joining.PeriodAt(D("2027-03-01")).End));
        Assert.Equal(D("2027-03-31"), joining.PeriodAt(D("2027-04-02")).Start);
        // Every day belongs to one period, and the periods meet without a gap.
        for (var day = D("2027-01-31"); day < D("2029-04-01"); day = day.AddDays(1))
        {
            var period = joining.PeriodAt(day);
            Assert.True(period.Start <= day && day <= period.End && joining.PeriodAt(period.End.AddDays(1)).Start == period.End.AddDays(1), day.ToString());
        }

        var weekly = Terms("Weekly", "Joining", "2027-01-04", 700);
        var week = weekly.PeriodAt(D("2027-01-20"));
        Assert.Equal((D("2027-01-18"), D("2027-01-24"), 700m, 300m), (week.Start, week.End, weekly.Charge(week, week.Start, week.End), weekly.Charge(week, week.Start, D("2027-01-20"))));
        var daily = Terms("Daily", "Joining", "2027-01-04", 250);
        Assert.Equal(750m, daily.Charge(daily.PeriodAt(D("2027-01-04")), D("2027-01-04"), D("2027-01-06")));

        // Ten days at the old rent and twenty at the new one.
        var june = calendar.PeriodAt(D("2027-06-10"));
        Assert.Equal(5000m, calendar.Charge(june, june.Start, june.End, [(D("2027-02-15"), 3000), (D("2027-06-11"), 6000)]));
    }

    [Theory]
    [InlineData(100, new[] { 1, 1, 1 }, new[] { 33.34, 33.33, 33.33 })]
    [InlineData(1000, new[] { 31, 10 }, new[] { 756.10, 243.90 })]
    [InlineData(0.01, new[] { 1, 1 }, new[] { 0.01, 0 })]
    [InlineData(99999.99, new[] { 7, 11, 13, 1 }, new[] { 21874.99, 34374.99, 40625.00, 3125.00 })]
    public void AMeterBillIsSharedToTheLastPaisa(double total, int[] days, double[] expected)
    {
        var parts = MeterService.Split((decimal)total, days);
        Assert.Equal((decimal)total, parts.Sum());
        for (var i = 0; i < parts.Length; i++) Assert.InRange(parts[i], (decimal)expected[i] - 0.01m, (decimal)expected[i] + 0.01m);
    }

    [Fact]
    public async Task RentIsPreviewedWithServicesAndDiscountsThenBilledOnce()
    {
        var owner = await OwnerToken();
        var property = await NewProperty(owner);
        var room = await NewRoom(owner, property, "101", 2, 3000);
        int a = await NewResident(owner, room, 1, "Asha"), b = await NewResident(owner, room, 2, "Bina", "9123456781");
        var accountant = await Staff(owner, "Accountant", property);
        // More than is owed: the rest waits as an advance.
        await Ok("POST", "receipts", accountant.Token, new { residentId = a, amount = 5000, method = "UPI", receivedOn = today, reference = "UTR900001" });
        Assert.Equal((0m, 2000m), await Owes(owner, a));
        var first = MonthStart.AddMonths(1).ToString("yyyy-MM-dd");
        object Item(int resident, string kind, decimal amount, bool recurring, string mode = "Amount") => new { residentId = resident, kind, description = kind + " item", amount, recurring, mode, startsOn = first };
        await Ok("POST", "billing/items", accountant.Token, Item(a, "Food", 500, true));
        await Ok("POST", "billing/items", accountant.Token, Item(a, "Other", 200, false));
        Assert.Equal(403, await Status("POST", "billing/items", accountant.Token, Item(b, "Discount", 10, true, "Percent")));
        await Ok("POST", "billing/items", owner, Item(b, "Discount", 10, true, "Percent"));
        foreach (var bad in new[] { Item(b, "Discount", 101, true, "Percent"), Item(b, "Food", 10, true, "Percent"), Item(b, "Food", 1.005m, true), Item(b, "Rent", 10, true) }) Assert.Equal(400, await Status("POST", "billing/items", owner, bad));

        var run = new { month = NextMonth, propertyId = property };
        var preview = await Ok("POST", "billing/preview", accountant.Token, run);
        Assert.Equal((2, 6400m, 6000m, 700m, 300m, 2000m), ((int)preview["count"]!, (decimal)preview["total"]!, (decimal)preview["rent"]!, (decimal)preview["extras"]!, (decimal)preview["discounts"]!, (decimal)preview["advance"]!));
        Assert.Equal(0, Database(db => db.Invoices.IgnoreQueryFilters().Count(i => i.Month == NextMonth)));
        await Refused(409, "changed since the preview", "POST", "billing/confirm", accountant.Token, new { month = NextMonth, propertyId = property, expectedCount = 2, expectedTotal = 1 });
        await Once(4, 200, 409, () => Send("POST", "billing/confirm", accountant.Token, new { month = NextMonth, propertyId = property, expectedCount = 2, expectedTotal = 6400 }));

        // Every other way of creating the same invoices finds nothing left to do.
        Assert.Equal(0, (int)(await Ok("POST", "invoices/generate", owner, new { month = NextMonth, dueDate = first }))["added"]!);
        Assert.Equal(0, (int)(await Ok("POST", "billing/preview", owner, run))["count"]!);
        Assert.Equal((1700m, 0m), await Owes(owner, a));
        Assert.Equal((3000m + 2700m, 0m), await Owes(owner, b));
        var invoice = (await Ok("GET", $"invoices?residentId={a}&month={NextMonth}", owner))[0]!;
        Assert.Equal((3700m, 2000m, "Partial"), ((decimal)invoice["amount"]!, (decimal)invoice["paid"]!, invoice["status"]!.ToString()));
        Assert.Equal(["Rent", "Food", "Other"], (await Ok("GET", $"billing/invoices/{invoice["id"]}", owner))["lines"]!.AsArray().Select(l => l!["kind"]!.ToString()));
        // The one-off item is spent, and the database refuses a second invoice for the same period.
        Assert.Equal(1, Database(db => db.BillingItems.IgnoreQueryFilters().Count(i => i.InvoiceId != null)));
        Assert.Throws<DbUpdateException>(() => Database(db => { db.Invoices.Add(new Invoice { TenantId = TenantOf(property), ResidentId = a, Month = NextMonth, Amount = 1, DueDate = Day(0) }); return db.SaveChanges(); }));
    }

    [Fact]
    public async Task TheScheduledRunBillsWeeklyAndJoiningDatePlans()
    {
        var owner = await OwnerToken();
        var property = await NewProperty(owner);
        await Ok("PUT", $"billing/settings/{property}", owner, Billing("Joining"));
        var room = await NewRoom(owner, property, "101", 4, 3000);
        object Admission(string name, int bed, string plan, decimal rent, int joined) => new { name, phone = "900000000" + bed, roomId = room, bed, joinedOn = On(joined), deposit = 0, rent, rentPlan = plan };
        int weekly = (int)(await Ok("POST", "residents", owner, Admission("Weekly", 1, "Weekly", 700, -15)))["id"]!, monthly = (int)(await Ok("POST", "residents", owner, Admission("Monthly", 2, "Monthly", 3000, 0)))["id"]!, daily = (int)(await Ok("POST", "residents", owner, Admission("Daily", 3, "Daily", 100, -7)))["id"]!;
        Assert.Equal(400, await Status("POST", "residents", owner, Admission("Yearly", 4, "Yearly", 1, 0)));
        await Ok("PUT", "automations/rent-invoices", owner, new { enabled = true, dueDay = 5 });
        await Ok("POST", "automations/rent-invoices/run", owner);
        // Day 15 is in the third week, and day 7 in the second. The month that starts today is billed already.
        foreach (var (resident, count, total) in new[] { (weekly, 3, 2100m), (monthly, 1, 3000m), (daily, 2, 1400m) })
        {
            var invoices = (await Ok("GET", $"invoices?residentId={resident}", owner)).AsArray();
            Assert.Equal((count, total), (invoices.Count, invoices.Sum(i => (decimal)i!["amount"]!)));
        }
        NextWindow("rent-invoices");
        await Ok("POST", "automations/rent-invoices/run", owner);
        Assert.Equal(6, (await Ok("GET", "invoices", owner)).AsArray().Count);
    }

    [Fact]
    public async Task PaymentsAreSharedBetweenInvoicesAndNeverCountedTwice()
    {
        var owner = await OwnerToken();
        var property = await NewProperty(owner);
        var room = await NewRoom(owner, property, "101", 2, 1000);
        var resident = await NewResident(owner, room, 1);
        await Ok("POST", "invoices/generate", owner, new { month = NextMonth, dueDate = MonthStart.AddMonths(1).AddDays(4).ToString("yyyy-MM-dd") });
        var invoices = (await Ok("GET", $"invoices?residentId={resident}", owner)).AsArray().OrderBy(i => (int)i!["id"]!).Select(i => (int)i!["id"]!).ToArray();
        object Money(decimal amount, string reference = "", string method = "UPI", object[]? allocations = null, bool again = false) => new { residentId = resident, amount, method, receivedOn = today, reference, allocations, allowDuplicate = again };

        // The same key, eight times at once, is one receipt.
        var same = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Send("POST", "receipts", owner, Money(600, "UTR-700001"), "key-1")));
        Assert.Equal(7, same.Count(r => (int)r.StatusCode == 200));
        Assert.Single((await Task.WhenAll(same.Select(Body))).Select(r => (int)r["id"]!).Distinct());
        Assert.Equal(409, (int)(await Send("POST", "receipts", owner, Money(601, "UTR-700001"), "key-1")).StatusCode);
        // The same UTR from several people at once, however it is typed, is one receipt too.
        await Once(6, 201, 409, () => Send("POST", "receipts", owner, Money(100, "utr 700 002")));
        await Refused(409, "already recorded for Asha", "POST", "receipts", owner, Money(100, "UTR700002"));
        await Ok("POST", "receipts", owner, Money(50, "UTR700002", again: true));
        Assert.Equal((1250m, 0m), await Owes(owner, resident));

        foreach (var (body, text) in new[] { (Money(10, allocations: [new { invoiceId = invoices[0], amount = 11 }]), "fit within"), (Money(900, allocations: [new { invoiceId = invoices[0], amount = 900 }]), "left to pay"), (Money(0), "Enter an amount"), (Money(-5), "Enter an amount"), (Money(1.234m), "Enter an amount"), (Money(5, method: "Online"), "Choose UPI"), (Money(5, method: "Deposit"), "Choose UPI") })
            await Refused(400, text, "POST", "receipts", owner, body);
        await Refused(400, "future", "POST", "receipts", owner, new { residentId = resident, amount = 5, method = "Cash", receivedOn = On(1) });
        // One payment over two invoices, with the rest kept as an advance.
        var split = (int)(await Ok("POST", "receipts", owner, Money(700, "UTR700003", allocations: [new { invoiceId = invoices[0], amount = 250 }, new { invoiceId = invoices[1], amount = 300 }])))["id"]!;
        Assert.Equal((700m, 150m), await Owes(owner, resident));
        Assert.Equal(150m, (decimal)(await Ok("POST", $"accounts/{resident}/apply-advance", owner))["applied"]!);
        Assert.Equal((550m, 0m), await Owes(owner, resident));
        Assert.Equal(3, (await Ok("GET", $"receipts/{split}", owner))["invoices"]!.AsArray().Count);

        // Only the owner can take a payment back, once, and both entries stay.
        var accountant = await Staff(owner, "Accountant", property);
        Assert.Equal(403, await Status("POST", $"receipts/{split}/reverse", accountant.Token, new { reason = "Bounced" }));
        Assert.Equal(400, await Status("POST", $"receipts/{split}/reverse", owner, new { }));
        await Once(4, 200, 409, () => Send("POST", $"receipts/{split}/reverse", owner, new { reason = "Transfer bounced" }));
        Assert.Equal((1250m, 0m), await Owes(owner, resident));
        var list = (await Ok("GET", $"receipts?residentId={resident}&page=1", owner))["items"]!.AsArray();
        Assert.Equal((5, 750m), (list.Count, list.Sum(r => (decimal)r!["amount"]!)));
        Assert.Contains("Transfer bounced", (await Ok("GET", "admin/audit?page=1&search=receipts", owner)).ToJsonString());
        // The corrected entry can use the reference again.
        await Ok("POST", "receipts", owner, Money(700, "UTR700003"));

        // The account adds up line by line, in every format.
        var account = await Account(owner, resident);
        Assert.Equal(((decimal)account["due"]!, 0m), ((decimal)account["closing"]!, (decimal)account["opening"]!));
        Assert.Equal((decimal)account["closing"]!, account["entries"]!.AsArray().Sum(e => (decimal)e!["charge"]! - (decimal)e["credit"]!));
        Assert.Equal("%PDF"u8.ToArray(), (await Bytes($"accounts/{resident}/statement", accountant.Token))[..4]);
        Assert.Equal("PK"u8.ToArray(), (await Bytes($"accounts/{resident}/statement?format=xlsx", owner))[..2]);
        Assert.Contains("Payment reversed", System.Text.Encoding.UTF8.GetString(await Bytes($"accounts/{resident}/statement?format=csv", owner)));
        Assert.Equal("%PDF"u8.ToArray(), (await Bytes($"receipts/{split}/pdf", owner))[..4]);
        Assert.Equal(400, await Status("GET", $"accounts/{resident}/statement?format=exe", owner));
    }

    [Fact]
    public async Task FinishedEntriesCannotBeRewritten()
    {
        var owner = await OwnerToken();
        var (_, _, resident, invoice) = await Tenancy(owner, 1000, 500);
        await Ok("POST", "receipts", owner, new { residentId = resident, amount = 1000, method = "Cash", receivedOn = today });
        foreach (var change in new Action<NestStay.Infrastructure.NestStayDbContext>[]
        {
            db => db.Invoices.IgnoreQueryFilters().First(i => i.Id == invoice).Amount = 1, db => db.InvoiceLines.IgnoreQueryFilters().First().Amount = 1, db => db.Payments.IgnoreQueryFilters().First().Amount = 1, db => db.Receipts.IgnoreQueryFilters().First().Amount = 1,
            db => db.Ledger.IgnoreQueryFilters().First().Amount = 1, db => db.Remove(db.Receipts.IgnoreQueryFilters().First()), db => db.Remove(db.Payments.IgnoreQueryFilters().First()), db => db.Remove(db.Ledger.IgnoreQueryFilters().First()), db => db.Remove(db.InvoiceLines.IgnoreQueryFilters().First())
        })
            Assert.ThrowsAny<Exception>(() => Database(db => { change(db); return db.SaveChanges(); }));
        Assert.Equal((0m, 0m), await Owes(owner, resident));
    }

    [Fact]
    public async Task InvoicesAreCreditedCancelledAndChargedLateOnTheRecord()
    {
        var owner = await OwnerToken();
        var property = await NewProperty(owner);
        var room = await NewRoom(owner, property, "101", 3, 1000);
        int a = await NewResident(owner, room, 1), b = await NewResident(owner, room, 2, "Bina", "9123456781");
        var accountant = await Staff(owner, "Accountant", property);
        async Task<int> Invoice(int resident) => (int)(await Ok("GET", $"invoices?residentId={resident}", owner))[0]!["id"]!;
        int first = await Invoice(a), second = await Invoice(b);
        await Ok("POST", "receipts", owner, new { residentId = a, amount = 1000, method = "Cash", receivedOn = today });
        Assert.Equal(403, await Status("POST", $"billing/invoices/{first}/credit", accountant.Token, new { amount = 100, reason = "Water problem" }));
        await Refused(400, "cannot be reduced", "POST", $"billing/invoices/{first}/credit", owner, new { amount = 1001, reason = "Too much" });
        // A credit on a paid invoice becomes an advance.
        await Ok("POST", $"billing/invoices/{first}/credit", owner, new { amount = 100, reason = "Water problem" });
        Assert.Equal((0m, 100m), await Owes(owner, a));
        await Once(3, 200, 409, () => Send("POST", $"billing/invoices/{first}/cancel", owner, new { reason = "Wrong rent", reissue = true }));
        Assert.Equal((0m, 1000m), await Owes(owner, a));
        Assert.Equal("Cancelled", (await Ok("GET", $"invoices?residentId={a}", owner))[0]!["status"]!.ToString());
        // The period is open again, and the new invoice takes the advance.
        Assert.Equal(1, (int)(await Ok("POST", "invoices/generate", owner, new { month = MonthStart.ToString("yyyy-MM"), dueDate = On(0) }))["added"]!);
        Assert.Equal((0m, 0m), await Owes(owner, a));
        Assert.Equal(2, (await Ok("GET", $"invoices?residentId={a}", owner)).AsArray().Count);

        // A charge that cannot wait, asked for twice with one key.
        var charge = new { residentId = b, kind = "Service", description = "Laundry", amount = 150 };
        var ids = new List<int>();
        foreach (var _ in new int[2]) ids.Add((int)(await Body(await Send("POST", "billing/charges", accountant.Token, charge, "laundry-1")))["invoice"]!["id"]!);
        Assert.Single(ids.Distinct());
        Assert.Equal((1150m, 0m), await Owes(owner, b));

        // Late fees start the day they are switched on, charge each late invoice once, and stop at the cap.
        await Ok("PUT", $"billing/settings/{property}", owner, Billing(lateFee: "Percent", fee: 5));
        await Ok("PUT", "automations/late-fees", owner, new { enabled = true });
        await Ok("POST", "automations/late-fees/run", owner);
        Assert.Equal((1150m, 0m), await Owes(owner, b));
        void Overdue(int days) { var (due, from) = (Day(-days), Day(-60)); Database(db => db.Invoices.IgnoreQueryFilters().Where(i => i.Id == second).ExecuteUpdate(s => s.SetProperty(i => i.DueDate, due)) + db.Properties.IgnoreQueryFilters().Where(p => p.Id == property).ExecuteUpdate(s => s.SetProperty(p => p.LateFeeFrom, from))); }
        Overdue(10);
        foreach (var _ in new int[3]) { NextWindow("late-fees"); await Ok("POST", "automations/late-fees/run", owner); }
        Assert.Equal((1200m, 0m), await Owes(owner, b));
        // By the day, after two days of grace, up to 120 in all including the 50 above.
        await Ok("PUT", $"billing/settings/{property}", owner, Billing(lateFee: "Daily", fee: 20, grace: 2, cap: 120));
        NextWindow("late-fees");
        await Ok("POST", "automations/late-fees/run", owner);
        Assert.Equal((1200m, 0m), await Owes(owner, b)); // Today is already covered by the fee charged today.
        var earlier = Day(-5);
        Database(db => db.InvoiceLines.IgnoreQueryFilters().Where(l => l.InvoiceId == second && l.Kind == "Late fee").ExecuteUpdate(s => s.SetProperty(l => l.OccurredOn, earlier)));
        foreach (var _ in new int[2]) { NextWindow("late-fees"); await Ok("POST", "automations/late-fees/run", owner); }
        Assert.Equal((1270m, 0m), await Owes(owner, b));
        Assert.Equal(400, await Status("PUT", $"billing/settings/{property}", owner, Billing(lateFee: "Percent", fee: 101)));
    }

    [Fact]
    public async Task ARoomChangeMovesTheRestOfTheMonthToTheNewRent()
    {
        var owner = await OwnerToken();
        var property = await NewProperty(owner);
        await Ok("PUT", $"billing/settings/{property}", owner, Billing());
        int cheap = await NewRoom(owner, property, "101", 1, 3000), dear = await NewRoom(owner, property, "102", 1, 6000);
        var resident = await NewResident(owner, cheap, 1);
        await Ok("POST", $"residents/{resident}/transfer", owner, new { roomId = dear, bed = 1, rent = 6000, effectiveDate = today });
        var left = DaysThisMonth - Day(0).Day + 1;
        var expected = 3000 + Part(6000, left, DaysThisMonth) - Part(3000, left, DaysThisMonth);
        Assert.Equal((expected, 0m), await Owes(owner, resident));
        var invoice = (await Ok("GET", $"invoices?residentId={resident}", owner)).AsArray().Single()!;
        Assert.Contains("Room change", (await Ok("GET", $"billing/invoices/{invoice["id"]}", owner))["lines"]![1]!["description"]!.ToString());
    }

    [Fact]
    public async Task DepositsStayApartAndAreReturnedOnce()
    {
        var owner = await OwnerToken();
        var property = await NewProperty(owner);
        var room = await NewRoom(owner, property, "101", 1, 1000);
        var resident = await NewResident(owner, room, 1, deposit: 3000);
        var accountant = await Staff(owner, "Accountant", property);
        var collect = new { amount = 2000, method = "Bank transfer", receivedOn = today, reference = "NEFT1" };
        foreach (var _ in new int[2]) Assert.Equal(200, (int)(await Send("POST", $"deposits/{resident}/collect", accountant.Token, collect, "dep-1")).StatusCode);
        Assert.Equal(5000m, (decimal)(await Ok("GET", $"deposits/{resident}", accountant.Token))["held"]!);
        // Holding a deposit is not income and does not pay rent by itself.
        Assert.Equal((1000m, 0m), await Owes(owner, resident));
        Assert.Equal(403, await Status("POST", $"deposits/{resident}/deduct", accountant.Token, new { amount = 1, reason = "Broken chair" }));
        await Ok("POST", $"deposits/{resident}/deduct", owner, new { amount = 400, reason = "Broken chair" });
        await Refused(400, "what is owed and held", "POST", $"deposits/{resident}/pay-dues", owner, new { amount = 1001, reason = "Rent" });
        await Ok("POST", $"deposits/{resident}/pay-dues", owner, new { amount = 1000, reason = "Rent" });
        Assert.Equal((0m, 0m), await Owes(owner, resident));

        object Ask(decimal amount) => new { residentId = resident, source = "Deposit", amount, reason = "Smaller room" };
        // 3600 is left. Only one of these requests for 2000 fits beside the other.
        await Once(4, 201, 400, () => Send("POST", "refunds", accountant.Token, Ask(2000)));
        var refund = (int)(await Ok("GET", "refunds?status=Open&page=1", owner))["items"]![0]!["id"]!;
        await Refused(409, "not approved", "POST", $"refunds/{refund}/pay", accountant.Token, new { method = "UPI", paidOn = today });
        Assert.Equal(403, await Status("POST", $"refunds/{refund}/approve", accountant.Token));
        await Ok("POST", $"refunds/{refund}/approve", owner);
        await Once(5, 200, 409, () => Send("POST", $"refunds/{refund}/pay", accountant.Token, new { method = "UPI", paidOn = today, reference = "UPI-R1" }));
        var after = await Ok("GET", $"deposits/{resident}", owner);
        Assert.Equal((1600m, 1600m), ((decimal)after["held"]!, (decimal)after["available"]!));
        Assert.Equal(["Refund", "Rent", "Damage", "Collection", "Collection"], after["entries"]!.AsArray().Select(e => e!["kind"]!.ToString()));
        Assert.Equal(409, await Status("POST", $"refunds/{refund}/cancel", owner));

        // A wrong entry is corrected by an opposite one.
        var damage = (int)after["entries"]![2]!["id"]!;
        await Once(3, 200, 409, () => Send("POST", $"deposits/entries/{damage}/reverse", owner, new { reason = "Chair was fine" }));
        Assert.Equal(2000m, (decimal)(await Ok("GET", $"deposits/{resident}", owner))["held"]!);
        // An advance can be returned, but not one that is already promised.
        await Ok("POST", "receipts", owner, new { residentId = resident, amount = 300, method = "Cash", receivedOn = today });
        await Ok("POST", "refunds", owner, new { residentId = resident, source = "Advance", amount = 300, reason = "Paid twice" });
        Assert.Equal((0m, 0m), await Owes(owner, resident));
        Assert.Equal(400, await Status("POST", "refunds", owner, new { residentId = resident, source = "Advance", amount = 1, reason = "Again" }));
        var receipt = (int)(await Ok("GET", $"receipts?residentId={resident}&page=1", owner))["items"]![0]!["id"]!;
        await Refused(409, "already refunded", "POST", $"receipts/{receipt}/reverse", owner, new { reason = "Wrong" });
        Assert.Equal(409, await Status("POST", $"residents/{resident}/checkout", owner, new { checkoutDate = today, damage = 0, applyRent = 0, refund = 2000 }));
    }

    [Fact]
    public async Task ElectricityIsSharedByDaysAndBilledOnce()
    {
        var owner = await OwnerToken();
        var property = await NewProperty(owner);
        int room = await NewRoom(owner, property, "101", 2, 1000), other = await NewRoom(owner, property, "102", 1, 1000);
        async Task<int> Joined(int where, int bed, string name, int day) => (int)(await Ok("POST", "residents", owner, new { name, phone = "9" + Random.Shared.NextInt64(100000000, 999999999), roomId = where, bed, joinedOn = On(day), deposit = 0 }))["id"]!;
        int a = await Joined(room, 1, "Asha", -30), b = await Joined(room, 2, "Bina", -9), c = await Joined(other, 1, "Chitra", -30);
        object Meter(string scope, string name, int? where, string sharing = "Days", decimal rate = 10, decimal start = 100) => new { propertyId = property, scope, roomId = where, name, rate, fixedCharge = 0, startReading = start, startOn = On(-29), sharing };
        var shared = (int)(await Ok("POST", "meters", owner, Meter("Room", "Room 101", room)))["id"]!;
        var common = (int)(await Ok("POST", "meters", owner, Meter("Common", "Corridor", null)))["id"]!;
        var whole = (int)(await Ok("POST", "meters", owner, Meter("Property", "Water pump", null, "Equal", 3, 0)))["id"]!;
        Assert.Equal(409, await Status("POST", "meters", owner, Meter("Room", "Room 101", room)));
        foreach (var bad in new[] { Meter("Room", "X", null), Meter("Nothing", "X", room), Meter("Room", "X", room, rate: -1), Meter("Room", "X", room, "Random") }) Assert.Equal(400, await Status("POST", "meters", owner, bad));

        object Read(int meter, decimal current, int day = 0, bool accept = false) => new { readings = new[] { new { meterId = meter, readOn = On(day), current } }, acceptWarnings = accept };
        await Refused(400, "lower than the last one", "POST", "meters/readings", owner, Read(shared, 99));
        await Refused(400, "future", "POST", "meters/readings", owner, Read(shared, 200, 1));
        var check = (await Ok("POST", "meters/readings/check", owner, Read(shared, 90)))[0]!;
        Assert.Contains("lower", check["error"]!.ToString());
        // 120 units over 30 days at INR 10. Asha was there for all 30 and Bina for 10.
        await Once(3, 201, 400, () => Send("POST", "meters/readings", owner, Read(shared, 220)));
        await Ok("POST", "meters/readings", owner, new { readings = new[] { new { meterId = common, readOn = today, current = 150 }, new { meterId = whole, readOn = today, current = 100 } } });
        var reading = (int)(await Ok("GET", $"meters/readings?meterId={shared}&page=1", owner))["items"]![0]!["id"]!;
        await Ok("POST", $"meters/readings/{reading}/photos", owner, Upload("meter.jpg", "image/jpeg", RoomPhoto));
        Assert.Equal(400, await Status("POST", $"meters/readings/{reading}/photos", owner, Upload("meter.jpg", "image/jpeg", "MZ not a photo"u8.ToArray())));
        var photo = (int)(await Ok("GET", $"meters/readings/{reading}/photos", owner))[0]!["id"]!;
        Assert.Equal(RoomPhoto, await Bytes($"meters/readings/{reading}/photos/{photo}", owner));

        var before = await Owes(owner, a);
        var preview = await Ok("GET", $"meters/bill?propertyId={property}", owner);
        // 1200 split 30:10 by days, and 300 split three ways. The corridor is the property's own cost.
        Assert.Equal((3, 1500m), ((int)preview["count"]!, (decimal)preview["total"]!));
        Assert.Equal([1000m, 400m, 100m], preview["residents"]!.AsArray().Select(r => (decimal)r!["total"]!));
        Assert.Equal(500m, (decimal)preview["common"]![0]!["amount"]!);
        object Bill(decimal total) => new { propertyId = property, dueDate = On(7), expectedCount = 3, expectedTotal = total };
        await Refused(409, "changed since the preview", "POST", "meters/bill", owner, Bill(1));
        await Once(4, 200, 409, () => Send("POST", "meters/bill", owner, Bill(1500)));
        Assert.Equal(before.Due + 1000, (await Owes(owner, a)).Due);
        Assert.Equal(3, Database(db => db.Invoices.IgnoreQueryFilters().Count(i => i.Kind == "Electricity")));
        Assert.Equal(409, await Status("PUT", $"meters/{shared}", owner, Meter("Room", "Room 101", other)));

        // A wrong reading is taken back with credit notes, and the right one continues from the same place.
        var accountant = await Staff(owner, "Accountant", property);
        Assert.Equal(403, await Status("POST", $"meters/readings/{reading}/cancel", accountant.Token, new { reason = "Misread" }));
        await Ok("POST", $"meters/readings/{reading}/cancel", owner, new { reason = "Misread" });
        Assert.Equal(before.Due + 100, (await Owes(owner, a)).Due);
        await Ok("POST", "meters/readings", owner, Read(shared, 180));
        Assert.Equal(800m, (decimal)(await Ok("GET", "meters/bill", owner))["total"]!);
    }

    [Fact]
    public async Task ACheckoutIsSettledApprovedAndPaidOnce()
    {
        var owner = await OwnerToken();
        var property = await NewProperty(owner);
        await Ok("PUT", $"billing/settings/{property}", owner, Billing());
        var notice = (int)(await Ok("GET", "billing/settings", owner)).AsArray().Single()!["noticeDays"]!;
        var room = await NewRoom(owner, property, "101", 1, 3000);
        var resident = await NewResident(owner, room, 1, deposit: 5000);
        var accountant = await Staff(owner, "Accountant", property);
        var meter = (int)(await Ok("POST", "meters", owner, new { propertyId = property, scope = "Room", roomId = room, name = "Room 101", rate = 10, fixedCharge = 0, startReading = 100, startOn = today, sharing = "Days" }))["id"]!;
        await Ok("POST", "meters/readings", owner, new { readings = new[] { new { meterId = meter, readOn = today, current = 150 } } });

        var input = new { residentId = resident, checkoutOn = today, damages = new[] { new { description = "Broken lamp", amount = 700 } }, charges = new[] { new { description = "Cleaning", amount = 300 } } };
        // Rent for the month, less the days after today, plus the notice that was not given, 500 of electricity and 300 of cleaning.
        decimal unused = Part(3000, DaysThisMonth - Day(0).Day, DaysThisMonth), shortNotice = Part(3000, notice, DaysThisMonth);
        decimal owed = 3000 - unused + shortNotice + 800, forDues = Math.Min(5000, owed), forDamage = Math.Min(5000 - forDues, 700), back = 5000 - forDues - forDamage, payable = owed - forDues + 700 - forDamage;
        var preview = await Ok("POST", "settlements/preview", accountant.Token, input);
        Assert.Equal((payable, back, forDamage), ((decimal)preview["payable"]!, (decimal)preview["refundable"]!, (decimal)preview["usedForDamage"]!));
        Assert.Equal(0, Database(db => db.Settlements.IgnoreQueryFilters().Count()));

        var id = (int)(await Ok("POST", "settlements", accountant.Token, input))["id"]!;
        Assert.Equal(403, await Status("POST", $"settlements/{id}/approve", accountant.Token, new { payable, refundable = back }));
        await Refused(409, "not approved", "POST", $"settlements/{id}/complete", owner, new { });
        await Refused(409, "figures changed", "POST", $"settlements/{id}/approve", owner, new { payable = payable + 1, refundable = back });
        await Ok("POST", $"settlements/{id}/approve", owner, new { payable, refundable = back });
        // The room stays taken, and nothing is posted, until the checkout is completed.
        Assert.Empty((await Ok("GET", $"rooms/{room}/free-beds", owner)).AsArray());
        Assert.Equal((3000m, 0m), await Owes(owner, resident));
        Assert.Equal(409, await Status("POST", $"residents/{resident}/checkout", owner, new { checkoutDate = today, damage = 0, applyRent = 3000, refund = 2000 }));
        // A payment made in between sends it back to the owner.
        await Ok("POST", "receipts", accountant.Token, new { residentId = resident, amount = 1000, method = "Cash", receivedOn = today });
        await Refused(409, "approve the new figures", "POST", $"settlements/{id}/complete", owner, new { });
        (owed, var spare) = (Math.Max(0, owed - 1000), Math.Max(0, 1000 - owed));
        (forDues, forDamage) = (Math.Min(5000, owed), Math.Min(5000 - Math.Min(5000, owed), 700));
        (back, payable) = (5000 - forDues - forDamage + spare, owed - forDues + 700 - forDamage);
        var again = await Ok("GET", $"settlements/{id}", owner);
        Assert.True((bool)again["changed"]!);
        await Ok("POST", $"settlements/{id}/approve", owner, new { payable, refundable = back });
        object done = payable > 0 ? new { payment = new { amount = payable, method = "UPI", receivedOn = today, reference = "FINAL-0001" } } : new { };
        if (payable > 0) await Refused(409, "still to be paid", "POST", $"settlements/{id}/complete", owner, new { });
        await Once(4, 200, 409, () => Send("POST", $"settlements/{id}/complete", owner, done));

        Assert.Equal([1], (await Ok("GET", $"rooms/{room}/free-beds", owner)).AsArray().Select(x => (int)x!));
        Assert.Equal((0m, 0m), await Owes(owner, resident));
        var refunds = (await Ok("GET", $"refunds?residentId={resident}&page=1", owner))["items"]!.AsArray();
        Assert.Equal((back, back > 0), (refunds.Sum(r => (decimal)r!["amount"]!), refunds.All(r => r!["status"]!.ToString() == "Approved") && refunds.Count > 0));
        foreach (var refund in refunds)
        {
            Assert.Equal(409, await Status("POST", $"refunds/{refund!["id"]}/cancel", owner));
            await Once(3, 200, 409, () => Send("POST", $"refunds/{refund["id"]}/pay", accountant.Token, new { method = "UPI", paidOn = today }));
        }
        var account = await Account(owner, resident);
        Assert.Equal(("Checked out", 0m, 0m), (account["status"]!.ToString(), (decimal)account["closing"]!, (decimal)account["depositClosing"]!));
        Assert.Equal(409, await Status("POST", $"settlements/{id}/cancel", owner, new { reason = "Changed mind" }));
        var statement = await Bytes($"settlements/{id}/pdf", accountant.Token);
        Assert.Equal(statement, await Bytes($"settlements/{id}/pdf", owner));
        Assert.Contains("Broken lamp", System.Text.Encoding.Latin1.GetString(statement));
        Assert.Equal(0m, (decimal)(await Ok("GET", "meters/bill", owner))["total"]!);
    }
}
