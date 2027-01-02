using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;

public partial class Workflows
{
    async Task<(int Property, int Room, int Resident, int Invoice)> Tenancy(string token, decimal rent = 1000, decimal deposit = 0, int capacity = 4)
    {
        var property = (int)(await Ok("POST", "properties", token, new { name = "P" + Guid.NewGuid().ToString("N")[..8], location = "City", gender = "Men" }))["id"]!;
        var room = (int)(await Ok("POST", "rooms", token, new { propertyId = property, number = "1", floor = 1, capacity, rent, isAc = false }))["id"]!;
        var resident = (int)(await Ok("POST", "residents", token, new { name = "Asha", phone = "9123456780", roomId = room, bed = 1, joinedOn = today, rent, deposit }))["id"]!;
        return (property, room, resident, (int)(await Ok("GET", $"invoices?residentId={resident}", token))[0]!["id"]!);
    }

    static int[] Codes(IEnumerable<HttpResponseMessage> responses) => responses.Select(r => (int)r.StatusCode).Order().ToArray();

    [Fact]
    public async Task APaymentKeyRecordsOnePaymentHoweverOftenItIsSent()
    {
        var owner = await OwnerToken();
        var (_, _, resident, invoice) = await Tenancy(owner);
        var body = new { invoiceId = invoice, amount = 400, method = "UPI", paidOn = today, reference = "UTR 991" };
        var first = await Send("POST", "payments", owner, body, "key-1");
        Assert.Equal(201, (int)first.StatusCode);
        var again = await Send("POST", "payments", owner, body, "key-1");
        Assert.Equal(200, (int)again.StatusCode);
        Assert.Equal((await first.Content.ReadFromJsonAsync<JsonObject>())!["id"]!.ToString(), (await again.Content.ReadFromJsonAsync<JsonObject>())!["id"]!.ToString());
        Assert.Equal(409, (int)(await Send("POST", "payments", owner, new { invoiceId = invoice, amount = 401, method = "UPI", paidOn = today }, "key-1")).StatusCode);
        // Eight copies at once: one payment, and every caller is told about that same payment.
        var burst = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Send("POST", "payments", owner, body, "key-2")));
        Assert.Single(burst, r => (int)r.StatusCode == 201);
        Assert.All(burst, r => Assert.True((int)r.StatusCode is 200 or 201));
        var payments = (await Ok("GET", "payments", owner)).AsArray();
        Assert.Equal(2, payments.Count);
        Assert.All(payments, p => Assert.Equal("UTR 991", p!["reference"]!.ToString()));
        Assert.Equal(200m, (decimal)(await Ok("GET", $"residents?residentId={resident}", owner))[0]!["balance"]!);

        // Another workspace may use the same key.
        var other = await OwnerToken();
        var theirs = await Tenancy(other);
        Assert.Equal(201, (int)(await Send("POST", "payments", other, body with { invoiceId = theirs.Invoice }, "key-1")).StatusCode);

        Assert.Equal(200, (int)(await Send("POST", $"residents/{resident}/deposit", owner, new { amount = 250 }, "dep-1")).StatusCode);
        Assert.Equal(200, (int)(await Send("POST", $"residents/{resident}/deposit", owner, new { amount = 250 }, "dep-1")).StatusCode);
        Assert.Equal(409, (int)(await Send("POST", $"residents/{resident}/deposit", owner, new { amount = 999 }, "dep-1")).StatusCode);
        Assert.Equal(250m, (decimal)(await Ok("GET", $"residents?residentId={resident}", owner))[0]!["deposit"]!);
        Assert.Single((await Ok("GET", "ledger", owner)).AsArray());
    }

    // Separate businesses working at the same moment must not see each other's transactions as conflicts.
    [Fact]
    public async Task UnrelatedWorkspacesNeverBlockEachOther()
    {
        var owners = new List<string>();
        for (var i = 0; i < 12; i++) owners.Add(await OwnerToken());
        var stays = await Task.WhenAll(owners.Select(o => Tenancy(o)));
        var payments = await Task.WhenAll(owners.Zip(stays).SelectMany(x => Enumerable.Range(0, 3).Select(_ => Send("POST", "payments", x.First, new { invoiceId = x.Second.Invoice, amount = 100, method = "Cash", paidOn = today }))));
        Assert.All(payments, p => Assert.Equal(201, (int)p.StatusCode));
        foreach (var owner in owners) Assert.Equal(300m, (decimal)(await Ok("GET", "invoices", owner))[0]!["paid"]!);
    }

    [Fact]
    public async Task ConcurrentPaymentsNeverExceedTheBalance()
    {
        var owner = await OwnerToken();
        var (_, _, _, invoice) = await Tenancy(owner);
        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Send("POST", "payments", owner, new { invoiceId = invoice, amount = 300, method = "Cash", paidOn = today })));
        // 1,000 is owed: three payments of 300 fit and the rest are told why they do not.
        Assert.Equal([201, 201, 201, 400, 400, 400, 400, 400, 400, 400], Codes(responses));
        var row = (await Ok("GET", "invoices", owner))[0]!;
        Assert.Equal(900m, (decimal)row["paid"]!);
        Assert.Equal(100m, (decimal)row["balance"]!);
        Assert.Equal("Partial", row["status"]!.ToString());
        foreach (var amount in new[] { 0m, -5m, 100.001m, 100.01m }) Assert.Equal(400, await Status("POST", "payments", owner, new { invoiceId = invoice, amount, method = "Cash", paidOn = today }));
        Assert.Equal(400, await Status("POST", "payments", owner, new { invoiceId = invoice, amount = 1, method = "Barter", paidOn = today }));
        Assert.Equal(400, await Status("POST", "payments", owner, new { invoiceId = invoice, amount = 1, method = "Cash", paidOn = "2099-01-01" }));
    }

    [Fact]
    public async Task OneBedNeverHoldsTwoPeople()
    {
        var owner = await OwnerToken();
        var (property, room, resident, _) = await Tenancy(owner);
        object Guest(int bed) => new { name = "Guest", phone = "9", roomId = room, bed, joinedOn = today, rent = 1, deposit = 0 };
        // Ten admissions, a transfer and a reservation all want bed 2.
        var attempts = Enumerable.Range(0, 10).Select(_ => Send("POST", "residents", owner, Guest(2)))
            .Append(Send("POST", $"residents/{resident}/transfer", owner, new { roomId = room, bed = 2, rent = 1000 }))
            .Append(Send("PUT", $"rooms/{room}/beds/2", owner, new { status = "Reserved", note = "Hold", previousStatus = "Available", previousNote = "" }));
        var codes = Codes(await Task.WhenAll(attempts));
        Assert.Single(codes, c => c is 200 or 201 or 204);
        Assert.All(codes, c => Assert.True(c is 200 or 201 or 204 or 409, c.ToString()));
        Assert.Equal(1, Database(db => db.Residents.IgnoreQueryFilters().Count(r => r.RoomId == room && r.Bed == 2 && r.Status == "Active") + db.BedHolds.IgnoreQueryFilters().Count(h => h.RoomId == room && h.Bed == 2)));
        // Refused admissions leave no invoice, ledger or history behind.
        Assert.Equal(Database(db => db.Residents.IgnoreQueryFilters().Count(r => r.RoomId == room)), Database(db => db.Invoices.IgnoreQueryFilters().Count(i => i.Resident!.RoomId == room)));
        Assert.DoesNotContain(2, (await Ok("GET", $"rooms/{room}/free-beds", owner)).AsArray().Select(x => (int)x!));
        _ = property;
    }

    [Fact]
    public async Task ConcurrentCheckoutSettlesOnce()
    {
        var owner = await OwnerToken();
        var (_, _, resident, _) = await Tenancy(owner, rent: 1000, deposit: 1500);
        var settle = new { checkoutDate = today, applyRent = 1000, damage = 200, refund = 300 };
        Assert.Equal(400, await Status("POST", $"residents/{resident}/checkout", owner, new { checkoutDate = today, applyRent = 1000, damage = 200, refund = 301 }));
        var codes = Codes(await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Send("POST", $"residents/{resident}/checkout", owner, settle))));
        Assert.Single(codes, 200);
        Assert.All(codes, c => Assert.True(c is 200 or 404 or 409, c.ToString()));
        var ledger = (await Ok("GET", $"ledger?residentId={resident}", owner)).AsArray();
        Assert.Equal(["Collection 1500", "Damage 200", "Refund 300", "Rent 1000"], ledger.Select(x => $"{x!["kind"]} {(decimal)x["amount"]!:0}").Order());
        // What came in equals what went out.
        Assert.Equal(1500m, ledger.Where(x => x!["kind"]!.ToString() != "Collection").Sum(x => (decimal)x!["amount"]!));
        Assert.Equal("Paid", (await Ok("GET", "invoices", owner))[0]!["status"]!.ToString());
        Assert.Equal("Deposit", (await Ok("GET", "payments", owner)).AsArray().Single()!["method"]!.ToString());
        Assert.Equal(409, await Status("DELETE", "admin/properties/" + (await Ok("GET", "properties", owner))[0]!["id"], owner));
    }

    [Fact]
    public async Task ConcurrentInvoiceRunsBillEachResidentOnce()
    {
        var owner = await OwnerToken();
        var (_, room, _, _) = await Tenancy(owner);
        foreach (var bed in new[] { 2, 3 }) await Ok("POST", "residents", owner, new { name = "R" + bed, phone = "9", roomId = room, bed, joinedOn = today, rent = 500, deposit = 0 });
        var due = DateTime.Parse(today).AddMonths(1).ToString("yyyy-MM-05");
        Assert.All(await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Send("POST", "invoices/generate", owner, new { month = due[..7], dueDate = due }))), r => Assert.Equal(200, (int)r.StatusCode));
        var rows = (await Ok("GET", $"invoices?month={due[..7]}", owner)).AsArray();
        Assert.Equal(3, rows.Count);
        Assert.Equal(3, rows.Select(r => (int)r!["residentId"]!).Distinct().Count());
        Assert.Equal(400, await Status("POST", "invoices/generate", owner, new { month = "2027-13", dueDate = due }));
    }

    [Fact]
    public async Task ReceiptsAndInvoicesAreStoredOnceAndNeverChange()
    {
        var owner = await OwnerToken();
        var (_, _, resident, invoice) = await Tenancy(owner);
        var payment = (int)(await Ok("POST", "payments", owner, new { invoiceId = invoice, amount = 1234.5m - 234.5m, method = "UPI", paidOn = today, reference = "UTR (55)" }))["id"]!;
        var response = await Send("GET", $"payments/{payment}/receipt", owner);
        var first = await response.Content.ReadAsByteArrayAsync();
        Assert.Equal("application/pdf", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal($"NestStay-receipt-{payment}.pdf", response.Content.Headers.ContentDisposition!.FileNameStar ?? response.Content.Headers.ContentDisposition.FileName);
        Assert.Contains("sandbox", response.Headers.GetValues("Content-Security-Policy").Single());
        var text = Encoding.Latin1.GetString(first);
        Assert.StartsWith("%PDF-1.4", text);
        Assert.Contains("(Asha)", text);
        Assert.Contains("(INR 1,000.00)", text);
        Assert.Contains(@"(UTR \(55\))", text);
        // The cross-reference table must point at real objects, or readers report a damaged file.
        var start = int.Parse(text[(text.LastIndexOf("startxref\n") + 10)..].Split('\n')[0]);
        Assert.StartsWith("xref", text[start..]);
        foreach (var (line, index) in text[start..].Split('\n').Skip(3).Take(6).Select((l, i) => (l, i))) Assert.StartsWith($"{index + 1} 0 obj", text[int.Parse(line[..10])..]);
        await Ok("PATCH", $"admin/residents/{resident}", owner, new { name = "Renamed", phone = "9" });
        Assert.Equal(first, await (await Send("GET", $"payments/{payment}/receipt", owner)).Content.ReadAsByteArrayAsync());
        Assert.Contains("Rent invoice", Encoding.Latin1.GetString(await (await Send("GET", $"invoices/{invoice}/pdf", owner)).Content.ReadAsByteArrayAsync()));
        Assert.Equal(2, Database(db => db.Attachments.IgnoreQueryFilters().Count(a => a.OwnerId == payment && a.OwnerType == "receipt" || a.OwnerId == invoice && a.OwnerType == "invoice")));
    }
}
