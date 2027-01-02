using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;

public partial class Workflows
{
    // Anonymous calls that carry a secret link's token.
    async Task<HttpResponseMessage> WithToken(string method, string path, string header, string? secret, object? body = null)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), "/api/" + path);
        if (secret != null) request.Headers.Add(header, secret);
        if (body is HttpContent content) request.Content = content; else if (body != null) request.Content = JsonContent.Create(body);
        return await (bare ??= api.CreateClient()).SendAsync(request);
    }
    Task<HttpResponseMessage> Register(string method, string path, string? secret, object? body = null) => WithToken(method, "public/registration" + path, "X-Registration-Token", secret, body);
    static byte[] PdfFile => "%PDF-1.7\nx"u8.ToArray();
    static object Details(string phone = "9000044444", string? born = null) => new { name = "Ila Sen", phone, email = "ila@example.test", dateOfBirth = born, address = "4 Hill Street", occupation = "Student", organization = "City College", emergencyName = "Ravi Sen", emergencyPhone = "9000055555", joiningOn = On(0), roomPreference = "Double sharing, non-AC", policyAccepted = true };
    async Task<(int Id, string Secret)> Invited(string owner, int property, object? extra = null)
    {
        var body = JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(extra ?? new { }))!.AsObject();
        (body["propertyId"], body["name"]) = (property, body["name"]?.DeepClone() ?? "Ila");
        var invite = await Ok("POST", "onboarding", owner, body);
        return ((int)invite["id"]!, invite["link"]!.ToString().Split("/#/join/")[1]);
    }
    async Task SendDocuments(string secret) { foreach (var (type, name, mime, bytes) in new[] { ("Identity", "id.pdf", "application/pdf", PdfFile), ("Photo", "me.jpg", "image/jpeg", RoomPhoto) }) Assert.Equal(200, (int)(await Register("POST", "/documents", secret, Upload(name, mime, bytes, ("documentType", type)))).StatusCode); }

    [Fact]
    public async Task SomeoneRegistersOnlineAndMovesIn()
    {
        var owner = await OwnerToken();
        var property = await NewProperty(owner);
        var room = await NewRoom(owner, property, "101", 2, 6000);
        var lead = await NewLead(owner, property, "Ila", "9000044444");
        await Ok("POST", $"bookings/{lead}/reserve", owner, new { roomId = room, bed = 2 });
        var (id, secret) = await Invited(owner, property, new { bookingId = lead, phone = "9000044444" });
        Assert.Equal(409, await Status("POST", "onboarding", owner, new { propertyId = property, name = "Ila", bookingId = lead }));
        // Only a hash is stored, so the database cannot open the link.
        Assert.DoesNotContain(secret, Database(db => db.Onboardings.IgnoreQueryFilters().Single(o => o.Id == id).TokenHash));
        Assert.Equal(404, (int)(await Register("GET", "", null)).StatusCode);
        Assert.Equal(404, (int)(await Register("GET", "", secret + "x")).StatusCode);

        var form = await Body(await Register("GET", "", secret));
        Assert.Equal(["Identity", "Photo"], form["kinds"]!.AsArray().Where(k => (bool)k!["required"]!).Select(k => k!["type"]!.ToString()));
        Assert.Equal(["Double sharing, non-AC"], form["roomOptions"]!.AsArray().Select(x => x!.ToString()));
        // Documents first, then the form. Each refusal says what is wrong.
        Assert.Contains("identity proof", (await Body(await Register("POST", "", secret, Details())))["message"]!.ToString());
        foreach (var (type, mime, bytes) in new[] { ("Identity", "application/pdf", "<script>"u8.ToArray()), ("Identity", "text/html", PdfFile), ("Agreement", "application/pdf", PdfFile), ("../x", "application/pdf", PdfFile), ("Photo", "application/pdf", PdfFile), ("Identity", "application/pdf", Array.Empty<byte>()) })
            Assert.Equal(400, (int)(await Register("POST", "/documents", secret, Upload("a", mime, bytes, ("documentType", type)))).StatusCode);
        await SendDocuments(secret);
        foreach (var bad in new[] { Details("12"), Details("9000055555"), Details(born: On(-365 * 16)), Details(born: On(-100)) }) Assert.Equal(400, (int)(await Register("POST", "", secret, bad)).StatusCode);
        // Pressing Send several times sends it once.
        Assert.Equal(new[] { 200, 409, 409 }, Codes(await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Register("POST", "", secret, Details())))));
        var sent = await Body(await Register("GET", "", secret));
        Assert.Equal(("Submitted", false), (sent["status"]!.ToString(), (bool)sent["editable"]!));
        Assert.DoesNotContain("Hill Street", sent.ToJsonString());
        Assert.Equal(409, (int)(await Register("POST", "/documents", secret, Upload("b.pdf", "application/pdf", PdfFile, ("documentType", "Identity")))).StatusCode);

        Assert.Contains("1 registration to review", (await Ok("GET", "notifications/summary", owner)).ToJsonString());
        var review = await Ok("GET", $"onboarding/{id}", owner);
        var documents = review["documents"]!.AsArray().ToDictionary(d => d!["documentType"]!.ToString(), d => (int)d!["id"]!);
        Assert.Equal(PdfFile, await (await Send("GET", $"onboarding/{id}/documents/{documents["Identity"]}", owner)).Content.ReadAsByteArrayAsync());
        Assert.Equal(409, await Status("POST", $"onboarding/{id}/review", owner, new { decision = "approve" }));
        Assert.Equal(400, await Status("POST", $"onboarding/{id}/documents/{documents["Identity"]}/verify", owner, new { status = "Rejected" }));
        await Ok("POST", $"onboarding/{id}/documents/{documents["Identity"]}/verify", owner, new { status = "Rejected", notes = "Blurred" });
        await Ok("POST", $"onboarding/{id}/review", owner, new { decision = "changes", note = "Send a clearer ID" });
        // The same link opens again, and the rejected file has to be replaced.
        Assert.Equal(400, (int)(await Register("POST", "", secret, Details())).StatusCode);
        Assert.Equal(200, (int)(await Register("POST", "/documents", secret, Upload("id2.pdf", "application/pdf", "%PDF-1.7\ny"u8.ToArray(), ("documentType", "Identity")))).StatusCode);
        Assert.Equal(200, (int)(await Register("POST", "", secret, Details())).StatusCode);
        foreach (var document in documents.Values) await Ok("POST", $"onboarding/{id}/documents/{document}/verify", owner, new { status = "Verified" });
        Assert.Equal(409, await Status("POST", $"onboarding/{id}/allocate", owner, new { roomId = room, bed = 2 }));
        await Ok("POST", $"onboarding/{id}/review", owner, new { decision = "approve" });
        Assert.Equal(409, await Status("POST", $"onboarding/{id}/check-in", owner, new { joinedOn = today, deposit = 0 }));
        // The bed held for the booking is offered, and becomes the registration's.
        Assert.Equal((room, 2), ((int)review["held"]!["id"]!, (int)review["held"]!["bed"]!));
        await Ok("POST", $"onboarding/{id}/allocate", owner, new { roomId = room, bed = 2 });
        Assert.Equal(new[] { 201, 409, 409 }, Codes(await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Send("POST", $"onboarding/{id}/check-in", owner, new { joinedOn = today, deposit = 5000 })))));

        var done = await Ok("GET", $"onboarding/{id}", owner);
        var profile = await Ok("GET", $"residents/{done["residentId"]}/profile", owner);
        Assert.Equal(("Verified", "4 Hill Street", "Ravi Sen 9000055555"), (profile["verification"]!.ToString(), profile["profile"]!["address"]!.ToString(), profile["profile"]!["emergencyContact"]!.ToString()));
        var vault = (await Ok("GET", $"resident-documents/resident/{done["residentId"]}", owner)).AsArray();
        Assert.Equal("%PDF-1.7\ny"u8.ToArray(), await (await Send("GET", $"resident-documents/{vault.Single(d => d!["documentType"]!.ToString() == "Identity")!["id"]}/download", owner)).Content.ReadAsByteArrayAsync());
        Assert.Equal("Checked in", (await Lead(owner, lead))["status"]!.ToString());
        Assert.Equal(["Invited", "Submitted", "Under review", "Changes requested", "Submitted", "Under review", "Under review", "Approved", "Bed allocated", "Checked in"], done["events"]!.AsArray().Select(e => e!["status"]!.ToString()));
        // The link is finished.
        Assert.Equal(404, (int)(await Register("GET", "", secret)).StatusCode);
    }

    [Fact]
    public async Task RegistrationLinksExpireAreReplacedAndStayInTheirWorkspace()
    {
        var owner = await OwnerToken();
        var property = await NewProperty(owner);
        var (id, old) = await Invited(owner, property);
        var fresh = (await Ok("POST", $"onboarding/{id}/link", owner, new { days = 3 }))["link"]!.ToString().Split("/#/join/")[1];
        Assert.Equal((404, 200), ((int)(await Register("GET", "", old)).StatusCode, (int)(await Register("GET", "", fresh)).StatusCode));
        var past = DateTimeOffset.UtcNow.AddMinutes(-1);
        Database(db => db.Onboardings.IgnoreQueryFilters().Where(o => o.Id == id).ExecuteUpdate(s => s.SetProperty(o => o.ExpiresAt, past)));
        Assert.Equal(404, (int)(await Register("GET", "", fresh)).StatusCode);
        Assert.Equal(404, (int)(await Register("POST", "/documents", fresh, Upload("a.pdf", "application/pdf", PdfFile, ("documentType", "Identity")))).StatusCode);
        Assert.Equal(1, (int)(await Ok("GET", "onboarding?status=Expired", owner))["total"]!);
        Assert.Contains("1 registration link expired", (await Ok("GET", "notifications/summary", owner)).ToJsonString());
        Assert.Equal(400, await Status("POST", $"onboarding/{id}/link", owner, new { days = 90 }));
        await Ok("POST", $"onboarding/{id}/review", owner, new { decision = "cancel" });
        Assert.Equal(409, await Status("POST", $"onboarding/{id}/link", owner, new { days = 3 }));

        // A signed-in owner of another workspace gains nothing by also holding a link: the link's own workspace decides.
        var (_, mine) = await Invited(owner, property, new { name = "ZEBRA" });
        var other = await OwnerToken();
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/public/registration");
        request.Headers.Authorization = new("Bearer", other);
        request.Headers.Add("X-Registration-Token", mine);
        Assert.Equal(200, (int)(await bare!.SendAsync(request)).StatusCode);
        Assert.DoesNotContain("ZEBRA", (await Ok("GET", "onboarding", other)).ToJsonString());
    }

    [Fact]
    public async Task OwnersDecideWhichDocumentsAreNeeded()
    {
        var owner = await OwnerToken();
        var (_, _, resident, _) = await Tenancy(owner);
        foreach (var bad in new object[] { new[] { new { type = "<b>", enabled = true, required = true } }, new[] { new { type = "Visa", enabled = true, required = true }, new { type = "visa", enabled = true, required = true } }, new[] { new { type = "Photo", enabled = false, required = false } } })
            Assert.Equal(400, await Status("PUT", "resident-documents/kinds", owner, bad));
        var kinds = (await Ok("PUT", "resident-documents/kinds", owner, new[] { new { type = "Photo", enabled = true, required = false }, new { type = "Police verification", enabled = true, required = true }, new { type = "Hostel card", enabled = true, required = false }, new { type = "Supporting", enabled = false, required = false } })).AsArray();
        Assert.Equal(["Identity", "Police verification"], kinds.Where(k => (bool)k!["required"]!).Select(k => k!["type"]!.ToString()));
        Task<int> Add(string type) => Status("POST", $"resident-documents/resident/{resident}", owner, Upload("a.pdf", "application/pdf", PdfFile, ("documentType", type)));
        Assert.Equal((201, 201, 400, 400), (await Add("Hostel card"), await Add("Police verification"), await Add("Supporting"), await Add("Unknown")));
        // Another workspace keeps its own rules.
        Assert.DoesNotContain("Hostel card", (await Ok("GET", "resident-documents/kinds", await OwnerToken())).ToJsonString());

        var pending = (await Ok("GET", "resident-documents/pending", owner))["items"]!.AsArray();
        Assert.Equal(2, pending.Count);
        var card = pending.Single(d => d!["documentType"]!.ToString() == "Hostel card")!["id"]!;
        Assert.Equal(400, await Status("PATCH", $"resident-documents/{card}/verify", owner, new { status = "Rejected" }));
        await Ok("PATCH", $"resident-documents/{card}/verify", owner, new { status = "Rejected", notes = "Out of date" });
        await Add("Hostel card");
        var list = (await Ok("GET", $"resident-documents/resident/{resident}", owner)).AsArray();
        Assert.Equal(["Pending", "Rejected"], list.Single(d => (int)d!["id"]! == (int)card)!["history"]!.AsArray().Select(h => h!["status"]!.ToString()));
        Assert.Equal(2, (int)(await Ok("GET", "resident-documents/pending", owner))["total"]!);
    }

    [Fact]
    public async Task ResidentNotesAndProfilesRespectWhoIsAsking()
    {
        var owner = await OwnerToken();
        var (property, _, resident, _) = await Tenancy(owner);
        var manager = (await Staff(owner, "Manager", property)).Token;
        await Ok("POST", $"residents/{resident}/notes", owner, new { text = "Late twice", ownerOnly = true });
        await Ok("POST", $"residents/{resident}/notes", manager, new { text = "Likes the top bunk" });
        Assert.Equal(403, await Status("POST", $"residents/{resident}/notes", manager, new { text = "x", ownerOnly = true }));
        Assert.Equal(2, (await Ok("GET", $"residents/{resident}/profile", owner))["notes"]!.AsArray().Count);
        var seen = await Ok("GET", $"residents/{resident}/profile", manager);
        Assert.Equal("Likes the top bunk", seen["notes"]!.AsArray().Single()!["text"]!.ToString());
        Assert.Equal(($"RES-{resident:D6}", "No documents", "Not set up"), (seen["code"]!.ToString(), seen["verification"]!.ToString(), seen["portal"]!.ToString()));
        await Ok("PATCH", $"admin/residents/{resident}", owner, new { name = "Asha", phone = "9123456780", address = "1 Main Road", dateOfBirth = "2000-02-03" });
        await Ok("PATCH", $"admin/residents/{resident}", owner, new { name = "Asha R", phone = "9123456780" });
        Assert.Equal(("Asha R", "1 Main Road"), ((await Ok("GET", $"residents/{resident}/profile", owner))["profile"]!["name"]!.ToString(), (await Ok("GET", $"residents/{resident}/profile", owner))["profile"]!["address"]!.ToString()));
    }

    [Fact]
    public async Task ResidentsProveANewMobileNumberBeforeItCounts()
    {
        var me = await ResidentToken();
        Assert.Equal(400, await Status("POST", "resident/phone", me, new { phone = "9000000001" }));
        Assert.Equal(400, await Status("POST", "resident/phone", me, new { phone = "123" }));
        var code = (await Ok("POST", "resident/phone", me, new { phone = "98765 43210" }))["developmentCode"]!.ToString();
        // A code for changing the number is not a code for signing in.
        Assert.Equal(401, await Status("POST", "auth/otp/verify", null, new { phone = "9000000001", code }));
        Assert.Equal(400, await Status("POST", "resident/phone/verify", me, new { code = code == "000000" ? "111111" : "000000" }));
        Assert.Equal("9000000001", (await Ok("GET", "resident/dashboard", me))["profile"]!["phone"]!.ToString());
        Assert.Equal(204, await Status("POST", "resident/phone/verify", me, new { code }));
        Assert.Equal(400, await Status("POST", "resident/phone/verify", me, new { code }));
        Assert.Equal("9876543210", (await Ok("GET", "resident/dashboard", me))["profile"]!["phone"]!.ToString());
        Assert.Null((await Ok("POST", "auth/otp/request", "", new { phone = "9000000001" }))["developmentCode"]);
        var signIn = (await Ok("POST", "auth/otp/request", "", new { phone = "9876543210" }))["developmentCode"]!.ToString();
        Assert.Equal(200, await Status("POST", "auth/otp/verify", null, new { phone = "9876543210", code = signIn }));
    }

    [Fact]
    public async Task FormerResidentsReachOnlyTheirOwnReceipts()
    {
        var owner = await OwnerToken();
        var (_, room, resident, invoice) = await Tenancy(owner);
        var payment = (int)(await Ok("POST", "payments", owner, new { invoiceId = invoice, amount = 1000, method = "UPI", paidOn = today }))["id"]!;
        var other = await NewResident(owner, room, 2, "Bela", "9222222222");
        var theirs = (int)(await Ok("POST", "payments", owner, new { invoiceId = (int)(await Ok("GET", $"invoices?residentId={other}", owner))[0]!["id"]!, amount = 1, method = "UPI", paidOn = today }))["id"]!;
        Assert.Equal(409, await Status("POST", $"residents/{resident}/receipt-link", owner));
        await Ok("POST", $"residents/{resident}/checkout", owner, new { checkoutDate = today, refund = 0 });
        async Task<string> Share() => (await Ok("POST", $"residents/{resident}/receipt-link", owner))["link"]!.ToString().Split("/#/receipts/")[1];
        Task<HttpResponseMessage> Receipts(string secret, string path = "") => WithToken("GET", "public/receipts" + path, "X-Receipt-Token", secret);
        var first = await Share();
        var secret = await Share();
        Assert.Equal(404, (int)(await Receipts(first)).StatusCode);
        Assert.Equal(payment, (int)(await Body(await Receipts(secret)))["payments"]!.AsArray().Single()!["id"]!);
        Assert.StartsWith("%PDF", await (await Receipts(secret, $"/{payment}")).Content.ReadAsStringAsync());
        Assert.Equal(404, (int)(await Receipts(secret, $"/{theirs}")).StatusCode);
        Assert.Equal(204, await Status("DELETE", $"residents/{resident}/receipt-link", owner));
        Assert.Equal(404, (int)(await Receipts(secret)).StatusCode);
    }

    // ---- The public page ----

    async Task<int> Site(string owner, string slug)
    {
        var id = await NewProperty(owner, "Site " + slug);
        await Ok("PUT", $"properties/{id}/profile", owner, new { description = "Bright rooms", phone = "9876543210", city = "Hyderabad", slug, depositMonths = 2, isPublished = true });
        return id;
    }

    [Fact]
    public async Task ThePublicSiteShowsOnlyWhatIsMeantToBePublic()
    {
        var owner = await OwnerToken();
        var slug = "s" + Guid.NewGuid().ToString("N")[..10];
        var property = await Site(owner, slug);
        int room = await NewRoom(owner, property, "ROOM77", 3, 6000), ac = await NewRoom(owner, property, "ROOM78", 1, 9000, true);
        await NewResident(owner, room, 1, "Zebra Person", "9111122222", 7777);
        await Ok("PUT", $"rooms/{room}/beds/2", owner, new { status = "Reserved", note = "Secret guest", previousStatus = "Available", previousNote = "" });
        async Task<int> Photo(string caption) => (int)(await Ok("POST", "property-photos", owner, Upload("a.jpg", "image/jpeg", RoomPhoto, ("propertyId", property.ToString()), ("kind", "Property"), ("caption", caption))))["id"]!;
        int shown = await Photo("Front"), hidden = await Photo("Private office");
        await Ok("PUT", $"property-photos/{shown}/public", owner, new { isPublic = true });
        var page = await Ok("GET", "public/stays/" + slug, "");
        foreach (var secret in new[] { "Zebra", "9111122222", "7777", "Secret guest", "ROOM77", "Private office", "tenant", "residentId" }) Assert.DoesNotContain(secret, page.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        var categories = page["categories"]!.AsArray();
        Assert.Equal(["Single, AC 1 9000 18000", "Triple sharing, non-AC 1 6000 12000"], categories.Select(c => $"{c!["name"]} {c["available"]} {(decimal)c["rentFrom"]!:0} {(decimal)c["deposit"]!:0}"));
        Assert.Equal("https://wa.me/919876543210", page["whatsApp"]!.ToString());
        Assert.Equal(shown, (int)page["photos"]!.AsArray().Single()!["id"]!);
        var image = await Send("GET", $"public/stays/{slug}/photos/{shown}", null);
        Assert.Equal((200, "image/jpeg"), ((int)image.StatusCode, image.Content.Headers.ContentType!.MediaType));
        Assert.Equal(404, await Status("GET", $"public/stays/{slug}/photos/{hidden}", null));
        // Another property's published address does not open this one's photos.
        var second = "s" + Guid.NewGuid().ToString("N")[..10];
        await Site(owner, second);
        Assert.Equal(404, await Status("GET", $"public/stays/{second}/photos/{shown}", null));
        _ = ac;
    }

    [Fact]
    public async Task WebsiteRequestsBecomeLeadsAndSpamDoesNot()
    {
        var owner = await OwnerToken();
        var slug = "s" + Guid.NewGuid().ToString("N")[..10];
        var property = await Site(owner, slug);
        await NewRoom(owner, property);
        var path = $"public/stays/{slug}/requests";
        object Ask(string kind, string phone = "9000066666", string website = "", int seconds = 20, string? date = null, object? visitAt = null, string? sharing = null) => new { kind, name = "Noor", phone, website, seconds, date, visitAt, sharing, message = "Near the metro?" };
        foreach (var bad in new[] { Ask("Enquiry", seconds: 0), Ask("Enquiry", phone: "12"), Ask("Spam"), Ask("Visit"), Ask("Visit", visitAt: DateTimeOffset.UtcNow.AddDays(-1)), Ask("Booking"), Ask("Enquiry", date: On(-3)) }) Assert.Equal(400, await Status("POST", path, null, bad));
        Assert.Equal(202, await Status("POST", path, null, Ask("Enquiry", website: "http://spam.example")));
        Assert.Equal(0, (int)(await Ok("GET", "bookings", owner))["total"]!);

        Assert.Equal(202, await Status("POST", path, null, Ask("Booking", date: On(6), sharing: "Double")));
        var visit = new DateTimeOffset(Day(2).ToDateTime(new TimeOnly(11, 0)), TimeSpan.FromMinutes(330));
        Assert.Equal(202, await Status("POST", path, null, Ask("Visit", phone: "+91 9000066666", visitAt: visit)));
        var lead = (await Ok("GET", "bookings", owner))["items"]!.AsArray().Single()!;
        Assert.Equal(("Visit scheduled", "Website", "Double"), (lead["status"]!.ToString(), lead["source"]!.ToString(), lead["sharing"]!.ToString()));
        Assert.Equal(2, (await Ok("GET", $"bookings/{lead["id"]}", owner))["events"]!.AsArray().Count);
        Assert.Contains("Visit booked online", (await Ok("GET", "notifications", owner)).ToJsonString());
        for (var i = 0; i < 3; i++) Assert.Equal(202, await Status("POST", path, null, Ask("Enquiry")));
        Assert.Equal(429, await Status("POST", path, null, Ask("Enquiry")));
    }

    [Fact]
    public async Task PublicFormsAreRateLimited()
    {
        using var server = api.WithWebHostBuilder(b => b.UseSetting("RateLimits:Public", "5"));
        bare = server.CreateClient();
        var codes = new List<int>();
        for (var i = 0; i < 7; i++) codes.Add((int)(await Register("GET", "", "guess" + i)).StatusCode);
        Assert.Equal([404, 404, 404, 404, 404, 429, 429], codes);
    }

    // ---- Imports ----

    static byte[] Sheet(params object[][] rows)
    {
        using var book = new XLWorkbook();
        var sheet = book.AddWorksheet("Data");
        for (var r = 0; r < rows.Length; r++) for (var c = 0; c < rows[r].Length; c++) sheet.Cell(r + 1, c + 1).Value = XLCellValue.FromObject(rows[r][c]);
        using var stream = new MemoryStream();
        book.SaveAs(stream);
        return stream.ToArray();
    }
    async Task<HttpResponseMessage> Import(string token, string kind, byte[] bytes, string name = "data.xlsx") => await Send("POST", "imports", token, Upload(name, "application/octet-stream", bytes, ("kind", kind)));
    async Task<JsonNode> Preview(string token, string kind, byte[] bytes, string name = "data.xlsx") { var response = await Import(token, kind, bytes, name); Assert.True(201 == (int)response.StatusCode, await response.Content.ReadAsStringAsync()); return await Body(response); }

    [Fact]
    public async Task AWholeBusinessIsImportedInOrderAndNeverTwice()
    {
        var owner = await OwnerToken();
        async Task<JsonNode> Run(string kind, byte[] bytes, bool skip = false)
        {
            var preview = await Preview(owner, kind, bytes);
            return await Ok("POST", $"imports/{preview["id"]}/confirm", owner, new { skipErrors = skip });
        }
        await Run("properties", Sheet(["Hostel", "Area", "Category"], ["Palm Court", "Madhapur", "Girls"], ["Lake House", "Kondapur", "Mens"]));
        await Run("floors", Sheet(["Property", "Floor number", "Name"], ["palm court", 1, "First"]));
        await Run("rooms", Sheet(["Building", "Room No", "Level", "Sharing", "Rent", "AC"], ["Palm Court", 101, 1, 3, 9500, "AC"], ["Palm Court", "102", "ground", 2, "8,500", "Non-AC"]));
        await Run("beds", Sheet(["Property", "Room", "Bed", "Label", "Rent"], ["Palm Court", 101, 3, "Window", 9900]));

        // A file with one good row, one from a spreadsheet date, and three mistakes.
        var people = Sheet(["Resident", "Mobile", "Building", "Room", "Bed", "Date of joining", "Security deposit"],
            ["Asha Rao", "98765 43210", "Palm Court", 101, 1, new DateTime(2026, 6, 1), 15000], ["Bela Roy", 9876543211, "Palm Court", 101, 3, "15/07/2026", 0],
            ["Chitra", "9876543212", "Palm Court", 101, 1, "2026-06-01", 0], ["Dia", "12", "Nowhere", 5, 9, "soon", -4], ["Asha again", "+91 9876543210", "Palm Court", 102, 1, "2026-06-01", 0]);
        var preview = await Preview(owner, "residents", people);
        Assert.Equal((2, 1, 2), ((int)preview["ready"]!, (int)preview["duplicates"]!, (int)preview["errors"]!));
        Assert.Equal("Mobile", preview["mapping"]!["phone"]!.ToString());
        Assert.Contains(preview["rows"]!.AsArray(), r => (int)r!["row"]! == 4 && r["message"]!.ToString().Contains("already taken"));
        Assert.Equal(0, Database(db => db.Residents.IgnoreQueryFilters().Count(r => r.Name == "Asha Rao")));
        Assert.Equal(400, await Status("POST", $"imports/{preview["id"]}/confirm", owner, new { }));
        // Confirmed by two people at once: done once.
        Assert.Equal(new[] { 200, 409 }, Codes(await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Send("POST", $"imports/{preview["id"]}/confirm", owner, new { skipErrors = true })))));
        var residents = (await Ok("GET", "residents", owner)).AsArray();
        Assert.Equal(["Asha Rao 101 1 9500 15000", "Bela Roy 101 3 9900 0"], residents.Select(r => $"{r!["name"]} {r["room"]} {r["bed"]} {(decimal)r["rent"]!:0} {(decimal)r["deposit"]!:0}"));
        Assert.Empty((await Ok("GET", "invoices", owner)).AsArray());
        Assert.Equal(15000m, (decimal)(await Ok("GET", "ledger", owner)).AsArray().Single()!["amount"]!);
        Assert.Equal("Imported", (await Ok("GET", $"residents/{residents[0]!["id"]}/profile", owner))["stays"]!.AsArray().Single()!["reason"]!.ToString());
        // Personal details are dropped once used, except the rows the report needs.
        Assert.Equal("[]", Database(db => db.ImportBatches.IgnoreQueryFilters().Where(b => b.Kind == "residents").Select(b => b.RowsJson).Single()));
        var report = await (await Send("GET", $"imports/{preview["id"]}/errors", owner)).Content.ReadAsStringAsync();
        Assert.Equal(4, report.TrimEnd().Split("\r\n").Length);
        Assert.DoesNotContain("Bela Roy", report);

        // The same file again is stopped, and even when insisted upon changes nothing.
        var again = await Preview(owner, "residents", people);
        Assert.NotNull(again["alreadyImported"]);
        Assert.Equal(409, await Status("POST", $"imports/{again["id"]}/confirm", owner, new { skipErrors = true }));
        Assert.Equal(409, await Status("POST", $"imports/{again["id"]}/confirm", owner, new { skipErrors = true, repeat = true }));
        Assert.Equal(2, (await Ok("GET", "residents", owner)).AsArray().Count);

        // Balances never replace money that is already recorded.
        await Run("balances", Sheet(["Phone", "Month", "Outstanding", "Deposit"], ["9876543210", "2026-11", 4500, ""], ["9876543211", "2026-12", 1200.5, 8000]));
        Assert.Equal(5700.5m, (decimal)(await Ok("GET", "reports/summary", owner))["outstanding"]!);
        var second = await Preview(owner, "balances", Sheet(["Phone", "Month", "Outstanding", "Deposit"], ["9876543210", "2026-11", 9999, ""], ["9876543210", "2026-12", 10, 500], ["9876543211", "2026-10", 1, ""], ["9876543211", "", "", ""]));
        Assert.Equal((1, 1, 2), ((int)second["ready"]!, (int)second["duplicates"]!, (int)second["errors"]!));
        Assert.Equal(5700.5m, (decimal)(await Ok("GET", "reports/summary", owner))["outstanding"]!);
        Assert.Equal((6, 1), ((int)(await Ok("GET", "imports?status=Completed", owner))["total"]!, (int)(await Ok("GET", "imports?search=residents&status=Uploaded", owner))["total"]!));
    }

    [Fact]
    public async Task ImportFilesAreCheckedAndColumnsCanBeMatchedByHand()
    {
        var owner = await OwnerToken();
        foreach (var (name, bytes) in new[] { ("a.exe", "MZ"u8.ToArray()), ("a.xlsx", "not a workbook"u8.ToArray()), ("a.csv", new byte[] { 0, 1, 2 }), ("a.csv", "Only headings"u8.ToArray()), ("a.csv", "A,A\n1,2"u8.ToArray()), ("a.csv", Encoding.UTF8.GetBytes("N\n" + string.Concat(Enumerable.Repeat("x\n", 3001)))) })
            Assert.Equal(400, (int)(await Import(owner, "properties", bytes, name)).StatusCode);
        Assert.Equal(404, (int)(await Import(owner, "secrets", "A\n1"u8.ToArray(), "a.csv")).StatusCode);
        var preview = await Preview(owner, "properties", Encoding.UTF8.GetBytes("\uFEFFWhat,Where\r\n\"Palm, Court\",\"=CMD()\"\r\n"), "odd.csv");
        Assert.Equal(["Property name", "Location"], preview["missing"]!.AsArray().Select(x => x!.ToString()));
        Assert.Equal(400, await Status("POST", $"imports/{preview["id"]}/confirm", owner, new { }));
        foreach (var bad in new object[] { new { name = "What", location = "What" }, new { name = "Missing" }, new { password = "What" } }) Assert.Equal(400, await Status("PUT", $"imports/{preview["id"]}/mapping", owner, bad));
        Assert.Equal(1, (int)(await Ok("PUT", $"imports/{preview["id"]}/mapping", owner, new { name = "What", location = "Where" }))["ready"]!);
        await Ok("POST", $"imports/{preview["id"]}/confirm", owner, new { });
        Assert.Equal("Palm, Court", (await Ok("GET", "properties", owner))[0]!["name"]!.ToString());
        // Every template can be read back by the importer that made it.
        foreach (var kind in (await Ok("GET", "imports/kinds", owner)).AsArray().Select(k => k!["key"]!.ToString()))
            foreach (var format in new[] { "xlsx", "csv" })
            {
                var template = await (await Send("GET", $"imports/templates/{kind}?format={format}", owner)).Content.ReadAsByteArrayAsync();
                Assert.Empty((await Preview(owner, kind, template, "t." + format))["missing"]!.AsArray());
            }
    }

    // ---- Everything new, from outside ----

    [Fact]
    public async Task Phase2DataStaysInsideItsWorkspaceAndProperty()
    {
        var owner = await OwnerToken();
        int mine = await NewProperty(owner, "YAK House"), theirs = await NewProperty(owner, "ZEBRA House");
        int room = await NewRoom(owner, theirs, "ZEBRA1", 4);
        var resident = await NewResident(owner, room, 1, "ZEBRA Person");
        var lead = await NewLead(owner, theirs, "ZEBRA Lead");
        await Ok("POST", $"bookings/{lead}/reserve", owner, new { roomId = room, bed = 2 });
        var advance = (int)(await Ok("POST", $"bookings/{lead}/advances", owner, new { amount = 10, method = "Cash", paidOn = today }))["id"]!;
        var (registration, secret) = await Invited(owner, theirs, new { name = "ZEBRA Guest" });
        await SendDocuments(secret);
        Assert.Equal(200, (int)(await Register("POST", "", secret, Details())).StatusCode);
        var document = (int)(await Ok("GET", $"onboarding/{registration}", owner))["documents"]![0]!["id"]!;
        var notice = (int)(await Ok("POST", "move-outs", owner, new { residentId = resident, date = On(9), reason = "ZEBRA" }))["id"]!;
        await Ok("POST", $"move-outs/{notice}/approve", owner, new { });
        var transfer = (int)(await Ok("POST", "transfers", owner, new { residentId = resident, roomId = room, bed = 3, effectiveOn = On(3), reason = "ZEBRA" }))["id"]!;
        await Ok("PUT", $"properties/{theirs}/floors/1", owner, new { name = "ZEBRA floor" });
        var import = (int)(await Preview(owner, "properties", "Name,Location\nZEBRA import,x"u8.ToArray(), "zebra.csv"))["id"]!;
        var photo = (int)(await Ok("POST", "property-photos", owner, Upload("a.jpg", "image/jpeg", RoomPhoto, ("propertyId", theirs.ToString()), ("kind", "Property"), ("caption", "ZEBRA"))))["id"]!;

        string Everything() => Database(db => System.Text.Json.JsonSerializer.Serialize(new
        {
            a = db.Records.IgnoreQueryFilters().OrderBy(x => x.Id).ToList(), b = db.Bookings.IgnoreQueryFilters().OrderBy(x => x.Id).ToList(), c = db.BookingAdvances.IgnoreQueryFilters().OrderBy(x => x.Id).ToList(), d = db.Onboardings.IgnoreQueryFilters().OrderBy(x => x.Id).ToList(),
            e = db.OnboardingDocuments.IgnoreQueryFilters().OrderBy(x => x.Id).Select(x => x.Status).ToList(), f = db.Transfers.IgnoreQueryFilters().OrderBy(x => x.Id).ToList(), g = db.Floors.IgnoreQueryFilters().OrderBy(x => x.Id).ToList(), h = db.BedHolds.IgnoreQueryFilters().OrderBy(x => x.Id).ToList(),
            i = db.Residents.IgnoreQueryFilters().OrderBy(x => x.Id).ToList(), j = db.ImportBatches.IgnoreQueryFilters().OrderBy(x => x.Id).Select(x => x.Status).ToList(), k = db.Properties.IgnoreQueryFilters().OrderBy(x => x.Id).ToList(), l = db.ResidentNotes.IgnoreQueryFilters().Count(), m = db.BedProfiles.IgnoreQueryFilters().Count(), n = db.PropertyPhotos.IgnoreQueryFilters().Count(x => x.IsPublic)
        }));
        async Task AssertClosed(string token, bool staff)
        {
            var before = Everything();
            var leaks = new List<string>();
            foreach (var list in new[] { "bookings", "bookings/board", "bookings/waitlist", "bookings/free-beds", "bookings/report", "bookings?format=csv", "onboarding", "beds/board", "vacancies", "transfers", "resident-documents/pending", staff ? "properties" : "imports" })
                if ((await (await Send("GET", list, token)).Content.ReadAsStringAsync()).Contains("ZEBRA", StringComparison.OrdinalIgnoreCase)) leaks.Add("GET " + list);
            foreach (var path in new[] { $"bookings/{lead}", $"onboarding/{registration}", $"onboarding/{registration}/documents/{document}", $"properties/{theirs}", $"properties/{theirs}/summary", $"properties/{theirs}/floors", $"move-outs/{notice}", $"transfers/{transfer}/events", $"transfers/preview?residentId={resident}&roomId={room}&bed=4", $"residents/{resident}/profile", $"imports/{import}", $"imports/{import}/errors" })
                if (await Status("GET", path, token) is not (400 or 403 or 404)) leaks.Add("GET " + path);
            foreach (var (method, path, body) in new (string, string, object)[]
            {
                ("PUT", $"bookings/{lead}", new { name = "Taken", phone = "9000000000", propertyId = theirs }), ("POST", $"bookings/{lead}/stage", new { status = "Contacted" }), ("POST", $"bookings/{lead}/notes", new { kind = "Note", note = "x" }), ("POST", $"bookings/{lead}/reserve", new { roomId = room, bed = 4 }),
                ("POST", $"bookings/{lead}/advances", new { amount = 1, method = "Cash", paidOn = today }), ("POST", $"bookings/{lead}/advances/{advance}/refund", new { }), ("POST", $"bookings/{lead}/check-in", new { joinedOn = today, deposit = 10 }), ("POST", "bookings", new { name = "x", phone = "9000000000", propertyId = theirs }),
                ("POST", "onboarding", new { propertyId = theirs, name = "x" }), ("POST", $"onboarding/{registration}/link", new { days = 2 }), ("POST", $"onboarding/{registration}/review", new { decision = "cancel" }), ("POST", $"onboarding/{registration}/documents/{document}/verify", new { status = "Verified" }), ("POST", $"onboarding/{registration}/allocate", new { roomId = room, bed = 4 }),
                ("POST", $"onboarding/{registration}/check-in", new { joinedOn = today, deposit = 0 }), ("PUT", $"properties/{theirs}/profile", new { description = "Taken" }), ("PUT", $"properties/{theirs}/floors/1", new { name = "Taken" }), ("DELETE", $"properties/{theirs}/floors/1", new { }), ("POST", $"properties/{theirs}/bulk/preview", new { action = "price", mode = "set", value = 1 }),
                ("PUT", $"rooms/{room}/beds/4/profile", new { label = "Taken" }), ("POST", "transfers", new { residentId = resident, roomId = room, bed = 4, effectiveOn = today, reason = "x" }), ("POST", $"transfers/{transfer}/complete", new { }), ("POST", $"transfers/{transfer}/cancel", new { reason = "x" }), ("POST", $"move-outs/{notice}/cancel", new { }), ("POST", $"move-outs/{notice}/extend", new { date = On(20) }),
                ("POST", "move-outs", new { residentId = resident, date = On(3), reason = "x" }), ("POST", $"residents/{resident}/notes", new { text = "x" }), ("POST", $"residents/{resident}/receipt-link", new { }), ("PUT", $"property-photos/{photo}/public", new { isPublic = true }), ("POST", $"imports/{import}/confirm", new { }), ("POST", $"imports/{import}/discard", new { }), ("PUT", $"imports/{import}/mapping", new { name = "Name" })
            })
                if (await Status(method, path, token, body) is var code and not (400 or 403 or 404 or 409)) leaks.Add($"{method} {path} -> {code}");
            Assert.True(leaks.Count == 0, string.Join("\n", leaks));
            Assert.Equal(before, Everything());
        }
        await AssertClosed(await OwnerToken(), staff: false);
        await AssertClosed((await Staff(owner, "Manager", mine)).Token, staff: true);
        await AssertClosed((await Staff(owner, "Receptionist", mine)).Token, staff: true);
        // Assigned to the property, the front desk can do its part.
        var desk = (await Staff(owner, "Receptionist", theirs)).Token;
        Assert.Equal(200, await Status("GET", $"bookings/{lead}", desk));
    }
}
