using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using NestStay.Domain;

public partial class Workflows
{
    int TenantOf(int property) => Database(db => db.Properties.IgnoreQueryFilters().Single(p => p.Id == property).TenantId);
    void Insert(params object[] rows) => Database(db => { db.AddRange(rows); return db.SaveChanges(); });
    static DateOnly Day(int offset) => DateOnly.Parse(today).AddDays(offset);

    [Fact]
    public async Task EveryListPagesSearchesSortsAndFiltersOnTheServer()
    {
        var owner = await OwnerToken();
        var (property, room, _, _) = await Tenancy(owner);
        var tenant = TenantOf(property);
        // 60 past residents, each with an invoice, half paid, and a deposit entry.
        var residents = Enumerable.Range(0, 60).Select(i => new Resident { TenantId = tenant, Name = $"Guest {i:D2}", Phone = $"90000000{i:D2}", RoomId = room, JoinedOn = Day(-100 + i), Rent = 100 + i, Status = "Checked out" }).ToArray();
        Insert(residents);
        Insert(residents.Select((r, i) => new Invoice { TenantId = tenant, ResidentId = r.Id, Month = "2025-01", DueDate = Day(-200 + i), Amount = 100 + i }).ToArray<object>());
        var invoices = Database(db => db.Invoices.IgnoreQueryFilters().Where(i => i.TenantId == tenant && i.Month == "2025-01").OrderBy(i => i.Id).ToList());
        Insert(invoices.Where((_, i) => i % 2 == 0).Select(i => new Payment { TenantId = tenant, InvoiceId = i.Id, Amount = i.Amount, Method = i.Amount % 4 == 0 ? "UPI" : "Cash", PaidOn = Day(-50), Reference = "R" + i.Id }).ToArray<object>());
        Insert(residents.Select(r => new DepositEntry { TenantId = tenant, ResidentId = r.Id, Kind = "Collection", Amount = r.Rent }).ToArray<object>());
        Insert(Enumerable.Range(0, 60).Select(i => new OperationalRecord { TenantId = tenant, PropertyId = property, Module = "laundry", Status = i % 3 == 0 ? "Requested" : "Collected", RecordDate = Day(-i), DataJson = JsonSerializer.Serialize(new { subject = $"Load {i:D2}", date = Day(-i), details = "x" }) }).ToArray<object>());

        async Task<JsonObject> Page(string path) => (JsonObject)await Ok("GET", path, owner);
        foreach (var (list, total) in new[] { ("residents", 61), ("invoices", 61), ("payments", 30), ("ledger", 60), ("records/laundry", 60), ("admin/audit", 4) })
        {
            var seen = new List<int>();
            for (var page = 1; ; page++)
            {
                var body = await Page($"{list}?page={page}&pageSize=25");
                Assert.Equal(total, (int)body["total"]!);
                var items = body["items"]!.AsArray();
                Assert.True(items.Count <= 25);
                seen.AddRange(items.Select(x => (int)x!["id"]!));
                if (items.Count < 25) break;
            }
            // Every row exactly once: ordering is stable across pages.
            Assert.Equal(total, seen.Distinct().Count());
            Assert.Equal(total, seen.Count);
        }
        Assert.Equal(100, (int)(await Page("residents?page=1&pageSize=5000"))["pageSize"]!);
        Assert.Empty((await Page("residents?page=99"))["items"]!.AsArray());

        async Task<string[]> Column(string path, string key) => (await Page(path))["items"]!.AsArray().Select(x => x![key]!.ToString()).ToArray();
        Assert.Equal(["Guest 07"], await Column("residents?page=1&search=guest%2007", "name"));
        Assert.Equal(["Guest 07"], await Column("residents?page=1&search=9000000007", "name"));
        Assert.Equal(["Guest 59", "Guest 58"], await Column("residents?page=1&pageSize=2&search=guest&sort=rent&dir=desc", "name"));
        Assert.Equal(["Guest 00", "Guest 01"], await Column("residents?page=1&pageSize=2&sort=joinedOn", "name"));
        Assert.Equal(["Asha"], await Column("residents?page=1&status=Active", "name"));
        Assert.Equal(30, (int)(await Page("invoices?page=1&status=Overdue"))["total"]!);
        Assert.Equal(30, (int)(await Page("invoices?page=1&status=Paid"))["total"]!);
        Assert.Equal(31, (int)(await Page("invoices?page=1&status=Due"))["total"]!);
        Assert.Equal(["1000", "159"], (await Column("invoices?page=1&pageSize=2&sort=balance&dir=desc", "balance")).Select(x => ((int)decimal.Parse(x)).ToString()).ToArray());
        Assert.All(await Column("payments?page=1&status=UPI", "method"), m => Assert.Equal("UPI", m));
        Assert.Equal(0, (int)(await Page($"payments?page=1&from={Day(-10):yyyy-MM-dd}"))["total"]!);
        Assert.Equal(20, (int)(await Page("records/laundry?page=1&status=Requested"))["total"]!);
        Assert.Equal(11, (int)(await Page($"records/laundry?page=1&from={Day(-10):yyyy-MM-dd}"))["total"]!);
        Assert.Equal(1, (int)(await Page("records/laundry?page=1&search=load%2033"))["total"]!);
        // A search matches values, not field names.
        Assert.Equal(0, (int)(await Page("records/laundry?page=1&search=subject"))["total"]!);
        Assert.Equal(0, (int)(await Page($"residents?page=1&propertyId={property + 1000}"))["total"]!);
        Assert.Equal(1, (int)(await Page("properties?page=1&search=city"))["total"]!);
        Assert.Equal(1, (int)(await Page("rooms?page=1&available=true"))["total"]!);
        // Clients that do not page still get a plain array.
        Assert.Equal(61, (await Ok("GET", "residents", owner)).AsArray().Count);
    }

    [Fact]
    public async Task ExportsContainEveryMatchingRowAndCannotRunFormulas()
    {
        var owner = await OwnerToken();
        var (property, _, _, _) = await Tenancy(owner);
        foreach (var subject in new[] { "=HYPERLINK(\"http://x\")", "Plain, \"quoted\"" })
            await Ok("POST", "records/expenses", owner, new { propertyId = property, data = new { category = "Repairs", subject, amount = "10", date = today } });
        var response = await Send("GET", "records/expenses?format=csv", owner);
        Assert.Equal("text/csv", response.Content.Headers.ContentType!.MediaType);
        var csv = await response.Content.ReadAsStringAsync();
        Assert.Equal(3, csv.TrimEnd().Split("\r\n").Length);
        Assert.Contains("\"'=HYPERLINK(\"\"http://x\"\")\"", csv);
        Assert.Contains("\"Plain, \"\"quoted\"\"\"", csv);
        Assert.Contains("\"Asha\"", await (await Send("GET", "residents?format=csv", owner)).Content.ReadAsStringAsync());
    }

    // Recomputes every dashboard figure directly from the tables, without using the service's own queries.
    [Theory]
    [InlineData(false), InlineData(true)]
    public async Task DashboardFiguresMatchTheDatabase(bool oneProperty)
    {
        var owner = await OwnerToken();
        var properties = new List<int>();
        for (var n = 0; n < 2; n++)
        {
            var (property, room, resident, invoice) = await Tenancy(owner, rent: 1000 + n * 500, deposit: 2000, capacity: 5);
            properties.Add(property);
            var second = (int)(await Ok("POST", "residents", owner, new { name = "Bela", phone = "9", roomId = room, bed = 2, joinedOn = Day(-40), rent = 700, deposit = 0, expectedVacating = Day(9) }))["id"]!;
            var leaving = (int)(await Ok("POST", "residents", owner, new { name = "Chitra", phone = "9", roomId = room, bed = 3, joinedOn = Day(-70), rent = 800, deposit = 800 }))["id"]!;
            await Ok("POST", $"residents/{leaving}/checkout", owner, new { checkoutDate = today, applyRent = 800, damage = 0, refund = 0 });
            await Ok("PUT", $"rooms/{room}/beds/4", owner, new { status = "Reserved", note = "Guest", previousStatus = "Available", previousNote = "" });
            await Ok("PUT", $"rooms/{room}/beds/5", owner, new { status = "Maintenance", note = "", previousStatus = "Available", previousNote = "" });
            await Ok("POST", "payments", owner, new { invoiceId = invoice, amount = 250 + n, method = "UPI", paidOn = today });
            await Ok("POST", "payments", owner, new { invoiceId = invoice, amount = 100, method = "Cash", paidOn = Day(-3) });
            foreach (var (category, amount, offset) in new[] { ("Power", "120.50", 0), ("Power", "30", -2), ("Repairs", "75", -45) })
                await Ok("POST", "records/expenses", owner, new { propertyId = property, data = new { category, subject = "x", amount, date = Day(offset) } });
            var notice = (int)(await Ok("POST", "records/vacating", owner, new { residentId = resident, data = new { date = Day(5), details = "Leaving" } }))["id"]!;
            await Ok("PATCH", $"records/vacating/{notice}", owner, new { status = "Approved" });
            await Ok("POST", "records/vacating", owner, new { residentId = second, data = new { date = Day(20), details = "Later" } });
            await Ok("POST", "records/transfers", owner, new { residentId = second, data = new { roomId = room.ToString(), bed = "3", reason = "Quieter" } });
            foreach (var (name, offset, status) in new[] { ("Dia", 3, "Confirmed"), ("Esha", 40, "Confirmed"), ("Farah", 4, "New"), ("Gita", 4, "Contacted") })
            {
                var id = (int)(await Ok("POST", "records/bookings", owner, new { propertyId = property, data = new { name, phone = "9", property = "x", sharing = "Single", date = Day(offset) } }))["id"]!;
                if (status != "New") await Ok("PATCH", $"records/bookings/{id}", owner, new { status });
            }
            var urgent = (int)(await Ok("POST", "records/complaints", owner, new { propertyId = property, data = new { subject = "Gas", priority = "High", details = "x" } }))["id"]!;
            var closed = (int)(await Ok("POST", "records/complaints", owner, new { propertyId = property, data = new { subject = "Bulb", priority = "Low", details = "x" } }))["id"]!;
            await Ok("PATCH", $"records/complaints/{closed}", owner, new { status = "Resolved" });
            var opened = DateTimeOffset.UtcNow.AddHours(-10 - n);
            Database(db => db.MaintenanceTickets.IgnoreQueryFilters().Where(t => t.RecordId == closed).ExecuteUpdate(s => s.SetProperty(t => t.CreatedAt, opened)));
            Database(db => db.MaintenanceTickets.IgnoreQueryFilters().Where(t => t.RecordId == urgent).ExecuteUpdate(s => s.SetProperty(t => t.EscalatedAt, opened)));
            foreach (var (person, offset) in new[] { (resident, 12), (second, -3) })
                await Ok("POST", $"resident-documents/resident/{person}", owner, Upload("a.pdf", "application/pdf", "%PDF-1.7\nx"u8.ToArray(), ("documentType", "Agreement"), ("expiresOn", Day(offset).ToString("yyyy-MM-dd"))));
        }
        await Tenancy(await OwnerToken()); // another workspace, which must not appear anywhere

        var scope = oneProperty ? [properties[1]] : properties;
        var suffix = oneProperty ? $"&propertyId={properties[1]}" : "";
        DateOnly from = Day(-7), to = Day(0);
        var center = await Ok("GET", $"dashboard/action-center?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}{suffix}", owner);
        var plan = await Ok("GET", "dashboard" + suffix.Replace('&', '?'), owner);

        var rooms = Database(db => db.Rooms.IgnoreQueryFilters().AsNoTracking().Where(r => scope.Contains(r.PropertyId)).ToList());
        var ids = rooms.Select(r => r.Id).ToList();
        var residents = Database(db => db.Residents.IgnoreQueryFilters().AsNoTracking().Where(r => ids.Contains(r.RoomId!.Value)).ToList());
        var holds = Database(db => db.BedHolds.IgnoreQueryFilters().AsNoTracking().Where(h => ids.Contains(h.RoomId)).ToList());
        var people = residents.Select(r => r.Id).ToList();
        var invoices = Database(db => db.Invoices.IgnoreQueryFilters().AsNoTracking().Include(i => i.Payments).Where(i => people.Contains(i.ResidentId)).ToList());
        var payments = invoices.SelectMany(i => i.Payments).ToList();
        var records = Database(db => db.Records.IgnoreQueryFilters().AsNoTracking().Where(r => scope.Contains(r.PropertyId!.Value)).ToList());
        var tickets = Database(db => db.MaintenanceTickets.IgnoreQueryFilters().AsNoTracking().ToList()).Where(t => records.Any(r => r.Id == t.RecordId)).ToList();
        string Field(OperationalRecord r, string name) => JsonDocument.Parse(r.DataJson).RootElement.GetProperty(name).ToString();
        decimal Balance(Invoice i) => i.Amount - i.Payments.Sum(p => p.Amount);

        int beds = rooms.Sum(r => r.Capacity), active = residents.Count(r => r.Status == "Active");
        var totals = center["totals"]!;
        Assert.Equal((beds, active, holds.Count(h => h.Status == "Reserved"), holds.Count(h => h.Status != "Reserved"), beds - active - holds.Count, active),
            ((int)totals["beds"]!, (int)totals["occupied"]!, (int)totals["reserved"]!, (int)totals["blocked"]!, (int)totals["available"]!, (int)totals["residents"]!));
        foreach (var row in center["occupancy"]!.AsArray())
        {
            var own = rooms.Where(r => r.PropertyId == (int)row!["id"]!).ToList();
            Assert.Equal(residents.Count(r => r.Status == "Active" && own.Any(o => o.Id == r.RoomId)), (int)row!["occupied"]!);
            Assert.Equal(Math.Round((int)row["occupied"]! * 100m / own.Sum(r => r.Capacity), 1), (decimal)row["percent"]!);
        }

        var inRange = payments.Where(p => p.PaidOn >= from && p.PaidOn <= to).ToList();
        var spent = records.Where(r => r.Module == "expenses" && r.Status == "Recorded").Select(r => (Date: r.RecordDate, Category: Field(r, "category"), Amount: decimal.Parse(Field(r, "amount")))).ToList();
        var spentInRange = spent.Where(x => x.Date >= from && x.Date <= to).ToList();
        var due = invoices.Where(i => i.DueDate >= from && i.DueDate <= to).ToList();
        var finance = center["finance"]!;
        Assert.Equal(inRange.Sum(p => p.Amount), (decimal)finance["income"]!);
        Assert.Equal(spentInRange.Sum(x => x.Amount), (decimal)finance["expenses"]!);
        Assert.Equal(inRange.Sum(p => p.Amount) - spentInRange.Sum(x => x.Amount), (decimal)finance["net"]!);
        Assert.Equal(invoices.Sum(i => Math.Max(0, Balance(i))), (decimal)finance["outstanding"]!);
        Assert.Equal(invoices.Count(i => Balance(i) > 0), (int)finance["unpaid"]!);
        Assert.Equal(invoices.Count(i => Balance(i) > 0 && i.DueDate < Day(0)), (int)finance["overdue"]!);
        Assert.Equal(due.Sum(i => i.Amount), (decimal)finance["billed"]!);
        Assert.Equal(Math.Round(due.Sum(i => i.Payments.Sum(p => p.Amount)) * 100 / due.Sum(i => i.Amount), 1), (decimal)finance["collectionRate"]!);
        Assert.Equal(inRange.GroupBy(p => p.Method).ToDictionary(g => g.Key, g => g.Sum(p => p.Amount)), finance["byMethod"]!.AsArray().ToDictionary(x => x!["name"]!.ToString(), x => (decimal)x!["amount"]!));
        Assert.Equal(spentInRange.GroupBy(x => x.Category).ToDictionary(g => g.Key, g => g.Sum(x => x.Amount)), finance["byCategory"]!.AsArray().ToDictionary(x => x!["name"]!.ToString(), x => (decimal)x!["amount"]!));

        foreach (var row in center["trend"]!.AsArray())
        {
            var month = DateOnly.Parse(row!["month"] + "-01");
            var last = month.AddMonths(1).AddDays(-1) > Day(0) ? Day(0) : month.AddMonths(1).AddDays(-1);
            Assert.Equal(payments.Where(p => p.PaidOn.Year == month.Year && p.PaidOn.Month == month.Month).Sum(p => p.Amount), (decimal)row["income"]!);
            Assert.Equal(spent.Where(x => x.Date.Year == month.Year && x.Date.Month == month.Month).Sum(x => x.Amount), (decimal)row["expenses"]!);
            Assert.Equal(residents.Count(r => r.JoinedOn <= last && (r.CheckoutDate == null || r.CheckoutDate > last)), (int)row["residents"]!);
        }

        int Status(string module, params string[] statuses) => records.Count(r => r.Module == module && statuses.Contains(r.Status));
        Assert.Equal(records.Count(r => r.Module == "bookings" && r.Status == "Confirmed" && r.RecordDate >= Day(0) && r.RecordDate <= Day(14)), (int)center["checkIns"]!["count"]!);
        Assert.Equal(scope.Count * 2, (int)center["checkOuts"]!["count"]!); // one planned date and one approved notice each
        Assert.Equal(Status("bookings", "New", "Contacted"), (int)center["enquiries"]!["count"]!);
        Assert.Equal(Status("complaints", "Open", "Assigned", "In progress", "Reopened"), (int)center["maintenance"]!["count"]!);
        Assert.Equal(scope.Count * 2, (int)center["agreements"]!["count"]!);
        var resolved = tickets.Where(t => t.ResolvedAt != null).ToList();
        Assert.Equal(resolved.Count, (int)center["maintenance"]!["resolved"]!);
        Assert.Equal(Math.Round(resolved.Average(t => (t.ResolvedAt!.Value - t.CreatedAt).TotalHours), 1), (double)center["maintenance"]!["averageHours"]!);

        // Each alert opens a list that shows exactly the number it promised.
        var alerts = center["alerts"]!.AsArray();
        Assert.Equal(12, alerts.Count);
        // Each property has two unverified agreements and one approved notice.
        Assert.Equal($"{scope.Count * 2} resident documents to check", alerts.Single(a => a!["page"]!.ToString() == "Onboarding")!["title"]!.ToString());
        Assert.Equal($"{scope.Count} bed{(scope.Count == 1 ? "" : "s")} becoming free within 30 days", alerts.Single(a => a!["page"]!.ToString() == "Vacancies")!["title"]!.ToString());
        foreach (var (page, path, status) in new[] { ("Payments", "invoices", "Overdue"), ("Payments", "invoices", "Due soon"), ("Bookings", "records/bookings", "New"), ("Move-outs", "records/vacating", "Requested") })
        {
            var alert = alerts.Single(a => a!["page"]!.ToString() == page && a["status"]?.ToString() == status)!;
            Assert.Equal(alert["title"]!.ToString().Split(' ')[0], (await Ok("GET", $"{path}?page=1&status={alert["status"]}{suffix}", owner))["total"]!.ToString());
        }
        Assert.Equal(alerts.Single(a => a!["status"]?.ToString() == "Escalated")!["title"]!.ToString().Split(' ')[0], (await Ok("GET", $"records/complaints?page=1&status=Escalated{suffix}", owner))["total"]!.ToString());
        if (!oneProperty) Assert.Equal(alerts.ToJsonString(), (await Ok("GET", "notifications/summary", owner))["alerts"]!.ToJsonString());

        Assert.Equal(beds, (int)plan["beds"]!);
        Assert.Equal(active, (int)plan["occupied"]!);
        Assert.Equal(residents.Where(r => r.Status == "Active").Sum(r => r.Rent), (decimal)plan["floorPlan"]!["expectedRent"]!);
        Assert.Equal((decimal)finance["outstanding"]!, (decimal)plan["pendingDues"]!);
        Assert.Equal(payments.Where(p => p.PaidOn.Year == Day(0).Year && p.PaidOn.Month == Day(0).Month).Sum(p => p.Amount), (decimal)plan["monthlyCollections"]!);
        var summary = await Ok("GET", "reports/daily-summary" + suffix.Replace('&', '?'), owner);
        Assert.Equal($"{active} of {beds}", summary["rows"]!.AsArray().Single(r => r!["label"]!.ToString() == "Occupied beds")!["value"]!.ToString());
        Assert.StartsWith("%PDF", Encoding.Latin1.GetString(await (await Send("GET", "reports/daily-summary?format=pdf", owner)).Content.ReadAsByteArrayAsync()));
    }
}
