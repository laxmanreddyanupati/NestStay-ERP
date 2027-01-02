using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;

public partial class Workflows
{
    sealed record World(string Token, int Property, int Room, int Resident, int Invoice, int Payment, int Complaint, int Transfer, int Document, int Photo, int Attachment, int StaffId, int Activation);

    static MultipartFormDataContent Upload(string name, string type, byte[] bytes, params (string, string)[] fields)
    {
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue(type);
        var form = new MultipartFormDataContent { { file, "file", name } };
        foreach (var (key, value) in fields) form.Add(new StringContent(value), key);
        return form;
    }

    static byte[] RoomPhoto => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "room.jpg"));

    async Task<JsonNode> Ok(string method, string path, string token, object? body = null)
    {
        var response = await Send(method, path, token, body);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{method} {path}: {(int)response.StatusCode} {text}");
        return text.StartsWith('{') || text.StartsWith('[') ? JsonNode.Parse(text)! : new JsonObject();
    }

    // One of everything, with the marker in every human-readable field.
    async Task<World> Populate(string token, string marker, string? residentEmail = null)
    {
        var property = (int)(await Ok("POST", "properties", token, new { name = marker + " House", location = marker + " Road", gender = "Men" }))["id"]!;
        var room = (int)(await Ok("POST", "rooms", token, new { propertyId = property, number = marker + "1", floor = 1, capacity = 3, rent = 1000, isAc = false }))["id"]!;
        var resident = (int)(await Ok("POST", "residents", token, new { name = marker + " Resident", phone = "9111111111", email = residentEmail ?? $"{marker.ToLowerInvariant()}@example.test", roomId = room, bed = 1, joinedOn = today, rent = 1000, deposit = 500 }))["id"]!;
        var invoice = (int)(await Ok("GET", $"invoices?residentId={resident}", token))[0]!["id"]!;
        var payment = (int)(await Ok("POST", "payments", token, new { invoiceId = invoice, amount = 100, method = "Cash", paidOn = today, reference = marker }))["id"]!;
        var complaint = (int)(await Ok("POST", "records/complaints", token, new { propertyId = property, data = new { subject = marker + " leak", priority = "High", details = marker } }))["id"]!;
        var transfer = (int)(await Ok("POST", "records/transfers", token, new { residentId = resident, data = new { roomId = room.ToString(), bed = "2", reason = marker } }))["id"]!;
        await Ok("POST", "records/expenses", token, new { propertyId = property, data = new { category = marker, subject = marker, amount = "10", date = today } });
        await Ok("POST", "records/bookings", token, new { propertyId = property, data = new { name = marker, phone = "9", property = marker, sharing = "Single", date = today } });
        var document = (int)(await Ok("POST", $"resident-documents/resident/{resident}", token, Upload(marker + ".pdf", "application/pdf", "%PDF-1.7\nx"u8.ToArray(), ("documentType", "Identity"))))["id"]!;
        var photo = (int)(await Ok("POST", "property-photos", token, Upload("a.jpg", "image/jpeg", RoomPhoto, ("propertyId", property.ToString()), ("kind", "Property"), ("caption", marker))))["id"]!;
        var attachment = (int)(await Ok("POST", $"maintenance/{complaint}/photos", token, Upload(marker + ".jpg", "image/jpeg", RoomPhoto)))["id"]!;
        var staff = (int)(await Ok("POST", "staff-access", token, new { name = marker + " Staff", email = $"{marker.ToLowerInvariant()}-staff-{Guid.NewGuid():N}@example.test", temporaryPassword = "NestStay@123", role = "Warden" }))["id"]!;
        await Send("POST", "auth/resident-activation/request", null, new { email = residentEmail ?? $"{marker.ToLowerInvariant()}@example.test" });
        var activation = (int)(await Ok("GET", "auth/resident-activation/requests", token))[0]!["id"]!;
        return new World(token, property, room, resident, invoice, payment, complaint, transfer, document, photo, attachment, staff, activation);
    }

    async Task<string> OwnerToken()
    {
        var email = $"owner-{Guid.NewGuid():N}@example.test";
        // Create setup owners through the unconfigured base host so tests that install a
        // fake provider on `bare` do not add an unrelated sign-up email to their assertions.
        using var local = api.CreateClient();
        Assert.Equal(204, (int)(await local.PostAsJsonAsync("/api/auth/signup", new { name = "Owner", workspace = "Workspace", email, password = "NestStay@123" })).StatusCode);
        return await TokenFor(email);
    }

    static readonly string[] EveryList =
    [
        "properties", "rooms", "residents", "residents/lookup", "invoices", "payments", "ledger", "records/complaints", "records/transfers", "records/expenses", "records/bookings", "property-photos", "dashboard",
        "dashboard/action-center", "notifications/summary", "reports/daily-summary", "reports/summary", "staff-work"
    ];

    static object[] Reads(World a) =>
    [
        $"rooms/{a.Room}/history", $"rooms/{a.Room}/free-beds", $"residents/{a.Resident}/stay", $"invoices/{a.Invoice}/pdf", $"payments/{a.Payment}/receipt", $"admin/records/complaints/{a.Complaint}", $"maintenance/{a.Complaint}",
        $"maintenance/{a.Complaint}/assignees", $"maintenance/{a.Complaint}/photos", $"maintenance/{a.Complaint}/photos/{a.Attachment}", $"maintenance/{a.Complaint}/attachment", $"resident-documents/resident/{a.Resident}",
        $"resident-documents/{a.Document}/download", $"dashboard?propertyId={a.Property}", $"dashboard/action-center?propertyId={a.Property}"
    ];

    static (string Method, string Path, object Body)[] Writes(World a) =>
    [
        ("PATCH", $"admin/properties/{a.Property}", new { name = "Taken", location = "Taken", gender = "Men" }), ("DELETE", $"admin/properties/{a.Property}", new { }),
        ("POST", "rooms", new { propertyId = a.Property, number = "Taken", floor = 1, capacity = 1, rent = 1, isAc = false }), ("PATCH", $"admin/rooms/{a.Room}", new { propertyId = a.Property, number = "Taken", floor = 1, capacity = 3, rent = 1, isAc = false }),
        ("DELETE", $"admin/rooms/{a.Room}", new { }), ("PUT", $"rooms/{a.Room}/beds/2", new { status = "Reserved", note = "Taken", previousStatus = "Available", previousNote = "" }),
        ("POST", "residents", new { name = "Taken", phone = "9", roomId = a.Room, bed = 3, joinedOn = today, rent = 1, deposit = 0 }), ("PATCH", $"admin/residents/{a.Resident}", new { name = "Taken", phone = "9" }),
        ("PATCH", $"residents/{a.Resident}/stay", new { expectedVacating = "2099-01-01" }), ("POST", $"residents/{a.Resident}/transfer", new { roomId = a.Room, bed = 2, rent = 1 }), ("POST", $"residents/{a.Resident}/deposit", new { amount = 5 }),
        ("POST", $"residents/{a.Resident}/checkout", new { checkoutDate = today, applyRent = 900, damage = 0, refund = 0 }), ("POST", $"residents/{a.Resident}/portal", new { enabled = false }),
        ("POST", "payments", new { invoiceId = a.Invoice, amount = 1, method = "Cash", paidOn = today }), ("PUT", $"records/complaints/{a.Complaint}", new { data = new { subject = "Taken", priority = "Low", details = "Taken" } }),
        ("POST", "records/complaints", new { propertyId = a.Property, data = new { subject = "Taken", priority = "Low", details = "Taken" } }), ("PATCH", $"records/complaints/{a.Complaint}", new { status = "Resolved" }),
        ("PATCH", $"records/transfers/{a.Transfer}", new { status = "Approved" }), ("DELETE", $"admin/records/complaints/{a.Complaint}", new { }), ("POST", $"maintenance/{a.Complaint}/assign", new { userId = a.StaffId }),
        ("PATCH", $"resident-documents/{a.Document}/verify", new { status = "Rejected", notes = "Taken" }), ("DELETE", $"property-photos/{a.Photo}", new { }), ("PUT", $"staff-access/{a.StaffId}/access", new { role = "Manager", enabled = true }),
        ("PUT", $"staff-access/{a.StaffId}/properties", new[] { a.Property }), ("POST", $"staff-access/{a.StaffId}/reset-mfa", new { }), ("POST", $"auth/resident-activation/{a.Activation}/approve", new { }), ("POST", $"auth/resident-activation/{a.Activation}/reject", new { })
    ];

    // Every business row outside the caller's reach, as text, to prove refused writes changed nothing.
    string Fingerprint(int tenant) => Database(db => JsonSerializer.Serialize(new
    {
        p = db.Properties.IgnoreQueryFilters().Where(x => x.TenantId == tenant).OrderBy(x => x.Id).ToList(), r = db.Rooms.IgnoreQueryFilters().Where(x => x.TenantId == tenant).OrderBy(x => x.Id).ToList(),
        s = db.Residents.IgnoreQueryFilters().Where(x => x.TenantId == tenant).OrderBy(x => x.Id).ToList(), i = db.Payments.IgnoreQueryFilters().Where(x => x.TenantId == tenant).OrderBy(x => x.Id).ToList(),
        l = db.Ledger.IgnoreQueryFilters().Where(x => x.TenantId == tenant).OrderBy(x => x.Id).ToList(), c = db.Records.IgnoreQueryFilters().Where(x => x.TenantId == tenant).OrderBy(x => x.Id).ToList(),
        h = db.BedHolds.IgnoreQueryFilters().Count(x => x.TenantId == tenant), d = db.ResidentDocuments.IgnoreQueryFilters().Where(x => x.TenantId == tenant).Select(x => new { x.Id, x.Status }).ToList(),
        g = db.PropertyPhotos.IgnoreQueryFilters().Count(x => x.TenantId == tenant), u = db.Users.Where(x => x.TenantId == tenant).OrderBy(x => x.Id).Select(x => new { x.Id, x.Role, x.LockoutEnd }).ToList(),
        m = db.PropertyMemberships.IgnoreQueryFilters().Count(x => x.TenantId == tenant)
    }));

    async Task AssertOutOfReach(World target, string token, string marker, int tenant, Func<string, bool> readable)
    {
        var before = Fingerprint(tenant);
        var leaks = new List<string>();
        foreach (var list in EveryList)
            foreach (var query in new[] { "", "?page=1&pageSize=100", "?format=csv", $"?page=1&search={marker}" })
            {
                var response = await Send("GET", list + query, token);
                if (!response.IsSuccessStatusCode) { if (readable(list)) leaks.Add($"{list}{query} unexpectedly {(int)response.StatusCode}"); continue; }
                if ((await response.Content.ReadAsStringAsync()).Contains(marker, StringComparison.OrdinalIgnoreCase)) leaks.Add($"GET {list}{query} shows {marker}");
            }
        foreach (string path in Reads(target))
        {
            var response = await Send("GET", path, token);
            var text = await response.Content.ReadAsStringAsync();
            if (response.IsSuccessStatusCode && !path.StartsWith("dashboard?") || text.Contains(marker, StringComparison.OrdinalIgnoreCase)) leaks.Add($"GET {path} -> {(int)response.StatusCode}");
        }
        foreach (var (method, path, body) in Writes(target))
        {
            var response = await Send(method, path, token, body);
            if ((int)response.StatusCode is not (400 or 403 or 404)) leaks.Add($"{method} {path} -> {(int)response.StatusCode}");
        }
        var file = await Send("POST", $"maintenance/{target.Complaint}/photos", token, Upload("x.jpg", "image/jpeg", RoomPhoto));
        var document = await Send("POST", $"resident-documents/resident/{target.Resident}", token, Upload("x.pdf", "application/pdf", "%PDF-1.7\nx"u8.ToArray(), ("documentType", "Identity")));
        if (file.IsSuccessStatusCode || document.IsSuccessStatusCode) leaks.Add("an upload was accepted");
        Assert.True(leaks.Count == 0, string.Join("\n", leaks));
        Assert.Equal(before, Fingerprint(tenant));
    }

    [Fact]
    public async Task OneWorkspaceCannotReadOrChangeAnother()
    {
        var a = await Populate(await OwnerToken(), "ZEBRA");
        var tenant = Database(db => db.Properties.IgnoreQueryFilters().Single(p => p.Id == a.Property).TenantId);
        var b = await OwnerToken();
        await Populate(b, "YAK");
        await AssertOutOfReach(a, b, "ZEBRA", tenant, _ => true);
    }

    [Fact]
    public async Task StaffCannotReachPropertiesTheyAreNotAssigned()
    {
        var owner = await OwnerToken();
        var mine = await Populate(owner, "YAK");
        var other = await Populate(owner, "ZEBRA");
        var tenant = Database(db => db.Properties.IgnoreQueryFilters().Single(p => p.Id == other.Property).TenantId);
        var manager = (await Staff(owner, "Manager", mine.Property)).Token;
        Assert.Contains("YAK", (await Ok("GET", "residents", manager)).ToJsonString());
        await AssertOutOfReach(other, manager, "ZEBRA", tenant, p => p != "property-photos");
        var accountant = (await Staff(owner, "Accountant", mine.Property)).Token;
        await AssertOutOfReach(other, accountant, "ZEBRA", tenant, p => p is "invoices" or "payments" or "ledger");
        var warden = (await Staff(owner, "Warden", mine.Property)).Token;
        await AssertOutOfReach(other, warden, "ZEBRA", tenant, p => p is "records/complaints");
    }

    [Fact]
    public async Task ResidentsCannotReachEachOther()
    {
        var owner = await TokenFor("owner@neststay.local");
        var other = await Populate(owner, "ZEBRA");
        // The other resident's own request, with a photo.
        var complaint = (int)(await Ok("POST", "records/complaints", owner, new { residentId = other.Resident, data = new { subject = "ZEBRA private", priority = "Low", details = "ZEBRA" } }))["id"]!;
        var photo = (int)(await Ok("POST", $"maintenance/{complaint}/photos", owner, Upload("p.jpg", "image/jpeg", RoomPhoto)))["id"]!;
        var me = await ResidentToken();
        foreach (var path in new[]
        {
            $"resident/receipts/{other.Payment}", $"resident/payments/{other.Payment}/receipt", $"resident/invoices/{other.Invoice}/pdf", $"resident/complaints/{complaint}/photos/{photo}", $"resident/complaints/{complaint}/attachment",
            $"resident-documents/{other.Document}/download", $"resident-documents/resident/{other.Resident}", $"property-photos/{other.Photo}", $"payments/{other.Payment}/receipt", $"maintenance/{complaint}/photos/{photo}"
        })
            Assert.True((int)(await Send("GET", path, me)).StatusCode is 403 or 404, path);
        Assert.Equal(404, (int)(await Send("POST", $"resident/complaints/{complaint}/photos", me, Upload("p.jpg", "image/jpeg", RoomPhoto))).StatusCode);
        Assert.Equal(403, (int)(await Send("POST", $"resident-documents/resident/{other.Resident}", me, Upload("p.pdf", "application/pdf", "%PDF-1.7\nx"u8.ToArray(), ("documentType", "Identity")))).StatusCode);
        Assert.DoesNotContain("ZEBRA", (await Ok("GET", "resident/dashboard", me)).ToJsonString());
        Assert.DoesNotContain("ZEBRA", (await Ok("GET", "property-photos", me)).ToJsonString());
    }
}
