using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Modules.Billing;
using NestStay.Api.Modules.Bookings;
using NestStay.Api.Modules.Properties;
using NestStay.Api.Modules.Saas;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Imports;

public sealed record ImportField(string Key, string Label, bool Required, string Sample, params string[] Aliases);
public sealed record ImportKind(string Key, string Title, string Help, ImportField[] Fields);

// Upload, match columns, preview, confirm. The preview and the import check every row with the same code, and the import
// checks again under the workspace lock. Anything already in the workspace is skipped, never overwritten.
public sealed class ImportService(NestStayDbContext db, ITenantContext tenant, ReconciliationService reconciliation, AuditScope audit, EntitlementService entitlements)
{
    public const int MaxBytes = 5 * 1024 * 1024;
    const int PreviewRows = 200;
    static readonly ImportField Building = new("property", "Property", true, "Palm Court", "building", "hostel", "pg", "branch", "property name");

    public static readonly ImportKind[] Kinds =
    [
        new("properties", "Properties", "One row for each building.", [new("name", "Property name", true, "Palm Court", "property", "name", "hostel"), new("location", "Location", true, "Madhapur, Hyderabad", "area"), new("type", "Type", false, "Co-living", "gender", "category"), new("phone", "Phone", false, "9876543210", "mobile", "contact"), new("city", "City", false, "Hyderabad"), new("address", "Address", false, "12 Lake Road")]),
        new("floors", "Floors", "Names for the levels of a building. Rooms create any level they need.", [Building, new("level", "Level", true, "1", "floor", "floor number"), new("name", "Floor name", true, "First floor", "name")]),
        new("rooms", "Rooms", "One row for each room. Beds are numbered from 1.", [Building, new("number", "Room number", true, "101", "room", "room no", "number"), new("floor", "Floor", true, "1", "level"), new("beds", "Beds", true, "3", "sharing", "capacity", "bed count"), new("rent", "Monthly rent", true, "9500", "rent", "price"), new("deposit", "Deposit", false, "15000", "security deposit"), new("cooling", "Cooling", false, "AC", "ac", "ac / non-ac"), new("amenities", "Amenities", false, "Wi-Fi, Desk", "facilities")]),
        new("beds", "Beds", "Only for beds with their own name or price.", [Building, new("room", "Room number", true, "101", "room", "room no"), new("bed", "Bed", true, "1", "bed number", "bed no"), new("label", "Bed label", false, "Window bed", "label", "name"), new("rent", "Monthly rent", false, "9800", "rent", "price")]),
        new("residents", "Residents", "People living with you now. No invoices are created for past months.", [new("name", "Full name", true, "Asha Rao", "name", "resident", "resident name", "tenant name"), new("phone", "Phone", true, "9876543210", "mobile", "mobile number", "contact"), new("email", "Email", false, "asha@example.com", "email address"), Building, new("room", "Room number", true, "101", "room", "room no"), new("bed", "Bed", true, "1", "bed number", "bed no"), new("joinedOn", "Joining date", true, "2026-06-01", "joined", "join date", "date of joining", "check in"), new("rent", "Monthly rent", false, "9500", "rent"), new("deposit", "Deposit held", false, "15000", "deposit", "security deposit"), new("organization", "Organization", false, "Infosys", "company", "college"), new("emergencyContact", "Emergency contact", false, "Ravi 9123456780", "guardian")]),
        new("balances", "Opening balances", "Rent still owed and deposits held when you started using NestStay. Import residents first.", [new("phone", "Phone", true, "9876543210", "mobile", "mobile number"), new("name", "Full name", false, "Asha Rao", "name", "resident"), new("month", "Rent month", false, "2026-12", "month", "billing month"), new("amount", "Rent owed", false, "4500", "balance", "due", "dues", "outstanding", "amount"), new("deposit", "Deposit held", false, "15000", "deposit", "security deposit")]),
        new("statement", "Bank or UPI statement", "Money received, to compare with your recorded payments. Importing it does not record any payment.", [new("date", "Date", true, "2026-12-05", "transaction date", "txn date", "value date", "posted on", "tran date"), new("amount", "Money received", true, "9500", "credit", "credit amount", "deposit", "deposit amt", "deposits", "amount", "amount credited"), new("reference", "Reference", false, "433512345678", "utr", "rrn", "ref no", "reference number", "transaction id", "chq ref no", "upi ref id"), new("description", "Description", false, "UPI Asha Rao", "narration", "particulars", "remarks", "details")])
    ];

    sealed class Line(int row, Dictionary<string, string> values)
    {
        public int Row { get; } = row;
        public Dictionary<string, string> Values { get; } = values;
        public string State { get; private set; } = "Ready";
        public string Message { get; private set; } = "";
        public Action? Apply { get; set; }
        public string this[string key] => Values.GetValueOrDefault(key, "");
        public bool Ready => State == "Ready";
        public void Error(string message) { if (State != "Error") (State, Message) = ("Error", message); else Message += " " + message; }
        public void Duplicate(string message) { if (Ready) (State, Message) = ("Duplicate", message); }
    }

    public static ImportKind Kind(string key) => Kinds.SingleOrDefault(k => k.Key == key) ?? throw ApiException.NotFound("Choose what to import.");
    static string Plain(string text) => new(text.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
    async Task<ImportBatch> Find(int id) => await db.ImportBatches.SingleOrDefaultAsync(b => b.Id == id) ?? throw ApiException.NotFound("Import not found.");

    public async Task<object> Upload(string kindKey, IFormFile? file, CancellationToken cancellationToken)
    {
        var kind = Kind(kindKey);
        if (file == null || file.Length == 0 || file.Length > MaxBytes) throw ApiException.Invalid("Choose an .xlsx or .csv file up to 5 MB.");
        using var stream = new MemoryStream();
        await file.CopyToAsync(stream, cancellationToken);
        var bytes = stream.ToArray();
        var (headers, rows) = SheetReader.Read(file.FileName, bytes);
        var mapping = new Dictionary<string, string>();
        foreach (var field in kind.Fields)
            if (headers.FirstOrDefault(h => !mapping.ContainsValue(h) && (Plain(h) == Plain(field.Label) || Plain(h) == Plain(field.Key) || field.Aliases.Any(a => Plain(a) == Plain(h)))) is { } match) mapping[field.Key] = match;
        var name = Path.GetFileName(file.FileName);
        var batch = new ImportBatch { Kind = kind.Key, FileName = name.Length > 120 ? name[^120..] : name, FileHash = Convert.ToHexString(SHA256.HashData(bytes)), HeadersJson = JsonSerializer.Serialize(headers), RowsJson = JsonSerializer.Serialize(rows), MappingJson = JsonSerializer.Serialize(mapping), RowCount = rows.Count, UserId = tenant.UserId };
        db.ImportBatches.Add(batch);
        await db.SaveChangesAsync(cancellationToken);
        (audit.EntityId, audit.Details) = (batch.Id, $"{kind.Key}: {rows.Count} rows");
        return await Preview(batch.Id);
    }

    public async Task<object> Map(int id, Dictionary<string, string> mapping)
    {
        var batch = await Find(id);
        if (batch.Status != "Uploaded") throw ApiException.Conflict("This import is finished.");
        var headers = JsonSerializer.Deserialize<string[]>(batch.HeadersJson)!;
        var chosen = mapping.Where(m => !string.IsNullOrEmpty(m.Value)).ToDictionary(m => m.Key, m => m.Value);
        if (chosen.Keys.Except(Kind(batch.Kind).Fields.Select(f => f.Key)).Any() || chosen.Values.Except(headers).Any() || chosen.Values.Distinct().Count() != chosen.Count) throw ApiException.Invalid("Match each field to a different column of the file.");
        batch.MappingJson = JsonSerializer.Serialize(chosen);
        await db.SaveChangesAsync();
        return await Preview(id);
    }

    public async Task<object> Preview(int id)
    {
        var batch = await Find(id);
        var kind = Kind(batch.Kind);
        var mapping = JsonSerializer.Deserialize<Dictionary<string, string>>(batch.MappingJson)!;
        var fields = kind.Fields.Select(f => new { f.Key, f.Label, f.Required });
        if (batch.Status != "Uploaded") return new { batch.Id, batch.Kind, kind.Title, batch.FileName, batch.Status, batch.RowCount, batch.Imported, batch.Skipped, batch.Failed, batch.CompletedAt, fields, mapping };
        var missing = kind.Fields.Where(f => f.Required && !mapping.ContainsKey(f.Key)).Select(f => f.Label).ToArray();
        var lines = missing.Length > 0 ? [] : await Check(batch);
        return new
        {
            batch.Id, batch.Kind, kind.Title, batch.FileName, batch.Status, batch.RowCount, fields, headers = JsonSerializer.Deserialize<string[]>(batch.HeadersJson), mapping, missing, ready = lines.Count(l => l.Ready), duplicates = lines.Count(l => l.State == "Duplicate"), errors = lines.Count(l => l.State == "Error"),
            // The same file, already imported. The rows would be skipped anyway, but it is usually a mistake.
            alreadyImported = await db.ImportBatches.Where(b => b.Kind == batch.Kind && b.FileHash == batch.FileHash && b.Status == "Completed").OrderByDescending(b => b.Id).Select(b => b.CompletedAt).FirstOrDefaultAsync(),
            rows = lines.OrderBy(l => l.State == "Error" ? 0 : l.State == "Duplicate" ? 1 : 2).ThenBy(l => l.Row).Take(PreviewRows).Select(l => new { l.Row, state = l.State, message = l.Message, values = l.Values })
        };
    }

    public async Task<object> Confirm(int id, ImportConfirmation input)
    {
        var batch = await Find(id);
        if (batch.Status != "Uploaded") throw ApiException.Conflict(batch.Status == "Completed" ? "This import has already been done." : "This import was discarded.");
        if (!input.Repeat && await db.ImportBatches.AnyAsync(b => b.Kind == batch.Kind && b.FileHash == batch.FileHash && b.Status == "Completed")) throw ApiException.Conflict("This exact file was imported before. Confirm that you want to import it again.");
        var mapping = JsonSerializer.Deserialize<Dictionary<string, string>>(batch.MappingJson)!;
        if (Kind(batch.Kind).Fields.Any(f => f.Required && !mapping.ContainsKey(f.Key))) throw ApiException.Invalid("Match every required field to a column first.");
        await db.ReleaseExpired(tenant.TenantId);
        var lines = await Check(batch);
        var errors = lines.Where(l => l.State == "Error").ToList();
        if (errors.Count > 0 && !input.SkipErrors) throw ApiException.Invalid($"{errors.Count} row{(errors.Count == 1 ? " has" : "s have")} problems. Fix the file, or choose to leave those rows out.");
        var ready = lines.Where(l => l.Ready).ToList();
        if (ready.Count == 0) throw ApiException.Conflict("There is nothing new to import.");
        await entitlements.Within(Saas.Limit.Properties, () => entitlements.Within(Saas.Limit.Beds, () =>
        {
            foreach (var line in ready) line.Apply!();
            return db.SaveChangesAsync();
        }));
        await AfterResidents();
        var matched = batch.Kind == "statement" ? await reconciliation.AutoMatch() : 0;
        // The file may hold personal details, so once it has been used only the problem rows are kept for the report.
        (batch.Status, batch.Imported, batch.Skipped, batch.Failed, batch.CompletedAt, batch.RowsJson) = ("Completed", ready.Count, lines.Count(l => l.State == "Duplicate"), errors.Count, DateTimeOffset.UtcNow, "[]");
        batch.ErrorsJson = Report(lines);
        audit.Details = $"{batch.Kind}: {ready.Count} imported, {batch.Skipped} already here, {errors.Count} with problems{(matched > 0 ? $", {matched} matched" : "")}";
        await db.SaveChangesAsync();
        return new { batch.Id, batch.Imported, batch.Skipped, batch.Failed, matched };
    }

    static string Report(List<Line> lines) => JsonSerializer.Serialize(lines.Where(l => !l.Ready).Select(l => new ProblemRow(l.Row, l.State, l.Message, l.Values)));

    public async Task Discard(int id)
    {
        var batch = await Find(id);
        if (batch.Status != "Uploaded") throw ApiException.Conflict("This import is finished.");
        (batch.Status, batch.RowsJson) = ("Discarded", "[]");
        await db.SaveChangesAsync();
    }

    public IQueryable<ImportRow> History(ListQuery query)
    {
        var rows = db.ImportBatches.AsNoTracking();
        if (query.Status is { Length: > 0 } status) rows = rows.Where(b => b.Status == status);
        if (query.Term is { } term) rows = rows.Where(b => b.FileName.ToLower().Contains(term) || b.Kind.Contains(term));
        return rows.OrderByDescending(b => b.Id).Select(b => new ImportRow { Id = b.Id, Kind = b.Kind, FileName = b.FileName, Status = b.Status, RowCount = b.RowCount, Imported = b.Imported, Skipped = b.Skipped, Failed = b.Failed, CreatedAt = b.CreatedAt, CompletedAt = b.CompletedAt, User = db.Users.Where(u => u.Id == b.UserId).Select(u => u.Name).FirstOrDefault() });
    }

    public async Task<FileContentResult> Errors(int id)
    {
        var batch = await Find(id);
        var rows = JsonSerializer.Deserialize<List<ProblemRow>>(batch.Status == "Uploaded" ? Report(await Check(batch)) : batch.ErrorsJson) ?? [];
        var fields = Kind(batch.Kind).Fields;
        return Csv.File($"import-{id}-problems", ["Row", "Result", "Problem", .. fields.Select(f => f.Label)], rows.Select(r => new object?[] { r.Row, r.State, r.Message }.Concat(fields.Select(f => (object?)r.Values.GetValueOrDefault(f.Key)))));
    }

    // ---- Checking rows ----

    async Task<List<Line>> Check(ImportBatch batch)
    {
        var kind = Kind(batch.Kind);
        var headers = JsonSerializer.Deserialize<string[]>(batch.HeadersJson)!;
        var columns = JsonSerializer.Deserialize<Dictionary<string, string>>(batch.MappingJson)!.ToDictionary(m => m.Key, m => Array.IndexOf(headers, m.Value));
        var lines = JsonSerializer.Deserialize<List<string[]>>(batch.RowsJson)!.Select((cells, i) => new Line(i + 2, columns.ToDictionary(c => c.Key, c => cells[c.Value]))).ToList();
        foreach (var line in lines)
            foreach (var field in kind.Fields.Where(f => f.Required && line[f.Key] == "")) line.Error($"{field.Label} is missing.");
        switch (batch.Kind)
        {
            case "properties": await Properties(lines); break;
            case "floors": await Floors(lines); break;
            case "rooms": await Rooms(lines); break;
            case "beds": await Beds(lines); break;
            case "residents": await Residents(lines); break;
            case "balances": await Balances(lines, batch.Id); break;
            case "statement": await Statement(lines, batch.Id); break;
        }
        return lines;
    }

    static bool Amount(Line line, string key, out decimal value)
    {
        value = 0;
        if (line[key] == "") return false;
        if (decimal.TryParse(line[key].Replace("₹", "").Replace("Rs.", "", StringComparison.OrdinalIgnoreCase).Replace("INR", "", StringComparison.OrdinalIgnoreCase).Trim(), NumberStyles.AllowThousands | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value) && Money.Valid(value)) return true;
        line.Error($"\"{line[key]}\" is not a valid amount.");
        return false;
    }
    static int Whole(Line line, string key, int least, int most, string what)
    {
        if (int.TryParse(line[key], NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n >= least && n <= most) return n;
        if (line[key] != "") line.Error($"{what} must be a number from {least} to {most}.");
        return -1;
    }
    static void Limit(Line line, params (string Key, int Length)[] limits) { foreach (var (key, length) in limits) if (line[key].Length > length) line.Error($"Use up to {length} characters for {key}."); }
    static DateOnly? Date(string text) => DateOnly.TryParseExact(text, ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy", "d-M-yyyy", "d MMM yyyy", "d-MMM-yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    // Names are compared without regard to capitals. Null marks a name that two places share, which only a person can sort out.
    static Dictionary<string, T?> ByName<T>(IEnumerable<T> items, Func<T, string> name) where T : class => items.GroupBy(name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count() == 1 ? g.First() : null, StringComparer.OrdinalIgnoreCase);
    async Task<Dictionary<string, Property?>> Buildings() => ByName(await db.Properties.Where(p => !p.IsArchived).ToListAsync(), p => p.Name.Trim());
    static Property? BuildingOf(Line line, Dictionary<string, Property?> buildings)
    {
        if (line["property"] == "") return null;
        if (!buildings.TryGetValue(line["property"], out var property)) line.Error($"There is no property called \"{line["property"]}\".");
        else if (property == null) line.Error($"Two properties are called \"{line["property"]}\". Rename one of them first.");
        return property;
    }
    static string RoomKey(int property, string number) => $"{property}/{number.Trim().ToLowerInvariant()}";

    async Task Properties(List<Line> lines)
    {
        var names = (await db.Properties.Select(p => p.Name).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines)
        {
            Limit(line, ("name", 120), ("location", 300), ("phone", 30), ("city", 80), ("address", 300));
            var type = Plain(line["type"]) switch { "" or "coliving" or "mixed" or "unisex" => "Co-living", "men" or "mens" or "boys" or "gents" or "male" => "Men", "women" or "womens" or "girls" or "ladies" or "female" => "Women", "student" or "students" => "Student", _ => "" };
            if (type == "") line.Error("Type must be Men, Women, Co-living or Student.");
            if (line["name"] != "" && !names.Add(line["name"])) line.Duplicate("A property with this name already exists.");
            line.Apply = () => db.Properties.Add(new Property { Name = line["name"], Location = line["location"], Gender = type, Phone = line["phone"], City = line["city"], Address = line["address"] });
        }
    }

    async Task Floors(List<Line> lines)
    {
        var buildings = await Buildings();
        var taken = (await db.Floors.Select(f => new { f.PropertyId, f.Level }).ToListAsync()).Select(f => (f.PropertyId, f.Level)).ToHashSet();
        foreach (var line in lines)
        {
            Limit(line, ("name", 60));
            var level = line["level"].Equals("ground", StringComparison.OrdinalIgnoreCase) ? 0 : Whole(line, "level", 0, 100, "Level");
            if (BuildingOf(line, buildings) is not { } property) continue;
            if (!taken.Add((property.Id, level))) line.Duplicate("This floor already has a name.");
            line.Apply = () => db.Floors.Add(new Floor { PropertyId = property.Id, Level = level, Name = line["name"] });
        }
    }

    async Task Rooms(List<Line> lines)
    {
        var buildings = await Buildings();
        var taken = (await db.Rooms.Select(r => new { r.PropertyId, r.Number }).ToListAsync()).Select(r => RoomKey(r.PropertyId, r.Number)).ToHashSet();
        foreach (var line in lines)
        {
            int floor = line["floor"].Equals("ground", StringComparison.OrdinalIgnoreCase) ? 0 : Whole(line, "floor", 0, 100, "Floor"), beds = Whole(line, "beds", 1, 10, "Beds");
            Amount(line, "rent", out var rent);
            Amount(line, "deposit", out var deposit);
            Limit(line, ("number", 40), ("amenities", 500));
            var cooling = Plain(line["cooling"]);
            if (cooling is not ("" or "ac" or "nonac" or "yes" or "no")) line.Error("Cooling must be AC or Non-AC.");
            if (BuildingOf(line, buildings) is not { } property) continue;
            if (line["number"] != "" && !taken.Add(RoomKey(property.Id, line["number"]))) line.Duplicate("This room already exists.");
            line.Apply = () => db.Rooms.Add(new Room { PropertyId = property.Id, Number = line["number"], Floor = floor, Capacity = beds, Rent = rent, Deposit = deposit, IsAc = cooling is "ac" or "yes", Amenities = BulkService.CleanList(line["amenities"]) });
        }
    }

    async Task<Dictionary<string, Room?>> RoomsByKey() => ByName(await db.Rooms.Where(r => !r.IsArchived).ToListAsync(), r => RoomKey(r.PropertyId, r.Number));
    static (Room? Room, int Bed) Place(Line line, Dictionary<string, Property?> buildings, Dictionary<string, Room?> rooms)
    {
        var bed = Whole(line, "bed", 1, 10, "Bed");
        if (BuildingOf(line, buildings) is not { } property || line["room"] == "") return (null, bed);
        if (!rooms.TryGetValue(RoomKey(property.Id, line["room"]), out var room)) { line.Error($"There is no room {line["room"]} at {property.Name}."); return (null, bed); }
        if (room == null) { line.Error($"Two rooms at {property.Name} are numbered {line["room"]}. Rename one of them first."); return (null, bed); }
        if (bed > room.Capacity) line.Error($"Room {room.Number} has {room.Capacity} bed{(room.Capacity == 1 ? "" : "s")}.");
        return (room, bed);
    }

    async Task Beds(List<Line> lines)
    {
        var (buildings, rooms) = (await Buildings(), await RoomsByKey());
        var taken = (await db.BedProfiles.Select(b => new { b.RoomId, b.Bed }).ToListAsync()).Select(b => (b.RoomId, b.Bed)).ToHashSet();
        var labels = (await db.BedProfiles.Where(b => b.Label != "").Select(b => new { b.RoomId, b.Label }).ToListAsync()).Select(b => (b.RoomId, b.Label.ToLowerInvariant())).ToHashSet();
        foreach (var line in lines)
        {
            Limit(line, ("label", 40));
            var priced = Amount(line, "rent", out var rent);
            if (line["label"] == "" && line["rent"] == "") line.Error("Give the bed a label or a rent.");
            var (room, bed) = Place(line, buildings, rooms);
            if (room == null) continue;
            if (!taken.Add((room.Id, bed))) line.Duplicate("This bed already has its own details.");
            else if (line["label"] != "" && !labels.Add((room.Id, line["label"].ToLowerInvariant()))) line.Error("Another bed in this room has that label.");
            line.Apply = () => db.BedProfiles.Add(new BedProfile { RoomId = room.Id, Bed = bed, Label = line["label"], Rent = priced ? rent : null });
        }
    }

    readonly List<(Resident Resident, decimal Deposit)> arrivals = [];

    async Task Residents(List<Line> lines)
    {
        var (buildings, rooms) = (await Buildings(), await RoomsByKey());
        var people = await db.Residents.Where(r => r.Status == "Active").Select(r => new { r.Phone, r.Email, r.RoomId, r.Bed }).ToListAsync();
        var phones = people.Select(p => BookingService.PhoneKey(p.Phone)).Where(p => p.Length == 10).ToHashSet();
        var emails = people.Where(p => !string.IsNullOrEmpty(p.Email)).Select(p => p.Email!.ToLowerInvariant()).ToHashSet();
        var beds = people.Where(p => p.RoomId != null).Select(p => (p.RoomId!.Value, p.Bed ?? 0)).Concat((await db.BedHolds.Select(h => new { h.RoomId, h.Bed }).ToListAsync()).Select(h => (h.RoomId, h.Bed))).ToHashSet();
        var prices = (await db.BedProfiles.Where(b => b.Rent != null).ToListAsync()).ToDictionary(b => (b.RoomId, b.Bed), b => b.Rent!.Value);
        foreach (var line in lines)
        {
            Limit(line, ("name", 150), ("phone", 30), ("email", 256), ("organization", 200), ("emergencyContact", 200));
            var phone = BookingService.PhoneKey(line["phone"]);
            if (line["phone"] != "" && phone.Length != 10) line.Error("The phone number needs 10 digits.");
            if (line["email"] != "" && !new System.ComponentModel.DataAnnotations.EmailAddressAttribute().IsValid(line["email"])) line.Error("The email address is not valid.");
            var joined = Date(line["joinedOn"]);
            if (line["joinedOn"] != "" && joined == null) line.Error("Write the joining date as 2026-06-01 or 01/06/2026.");
            if (joined > Clock.Today || joined < new DateOnly(2000, 1, 1)) line.Error("The joining date must be in the past.");
            var priced = Amount(line, "rent", out var rent);
            Amount(line, "deposit", out var deposit);
            var (room, bed) = Place(line, buildings, rooms);
            // The same person is a duplicate; a different person in a taken bed is a mistake someone must sort out.
            if (phone.Length == 10 && !phones.Add(phone)) { line.Duplicate("A current resident already has this phone number."); continue; }
            if (line["email"] != "" && !emails.Add(line["email"].ToLowerInvariant())) { line.Duplicate("A current resident already has this email address."); continue; }
            if (room == null || joined == null) continue;
            if (!beds.Add((room.Id, bed))) line.Error($"Room {room.Number}, bed {bed} is already taken.");
            line.Apply = () =>
            {
                var resident = new Resident { Name = line["name"], Phone = line["phone"], Email = line["email"] == "" ? null : line["email"], RoomId = room.Id, Bed = bed, JoinedOn = joined.Value, Rent = priced ? rent : prices.GetValueOrDefault((room.Id, bed), room.Rent), Deposit = deposit, Organization = line["organization"], EmergencyContact = line["emergencyContact"] };
                db.Residents.Add(resident);
                arrivals.Add((resident, deposit));
            };
        }
    }

    // History and deposit entries need the residents' ids.
    async Task AfterResidents()
    {
        foreach (var (resident, deposit) in arrivals)
        {
            db.StartStay(resident, resident.JoinedOn, "Imported");
            if (deposit > 0) db.Ledger.Add(new DepositEntry { ResidentId = resident.Id, Kind = "Collection", Amount = deposit, IdempotencyKey = $"import:opening:{resident.Id}" });
        }
        if (arrivals.Count > 0) await db.SaveChangesAsync();
    }

    async Task Statement(List<Line> lines, int batchId)
    {
        var known = (await db.StatementLines.Select(l => l.LineKey).ToListAsync()).ToHashSet();
        var seen = new Dictionary<string, int>();
        string[] formats = ["yyyy-MM-dd", "dd-MM-yyyy", "dd/MM/yyyy", "d/M/yyyy", "dd-MMM-yyyy", "dd MMM yyyy", "dd/MM/yy", "dd-MM-yy"];
        foreach (var line in lines)
        {
            if (!DateOnly.TryParseExact(line["date"], formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var on)) { if (line["date"] != "") line.Error("Write the date as 2026-12-05 or 05/12/2026."); }
            else if (on > Clock.Today) line.Error("The date is in the future.");
            var text = line["amount"].Replace(",", "").Replace("INR", "", StringComparison.OrdinalIgnoreCase).Replace("Rs.", "", StringComparison.OrdinalIgnoreCase).Trim();
            if (text.EndsWith("Cr", StringComparison.OrdinalIgnoreCase)) text = text[..^2].Trim();
            if (!decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount) || !Money.Valid(Math.Abs(amount))) { if (line["amount"] != "") line.Error("Enter the amount as a number with up to two decimal places."); }
            if (line["reference"].Length > 200 || line["description"].Length > 500) line.Error("The reference or description is too long.");
            if (!line.Ready) continue;
            if (amount <= 0) { line.Duplicate("This is not money received."); continue; }
            // Two identical entries on one day are both real. The same file, or an overlapping one, adds neither again.
            var content = $"{on:yyyy-MM-dd}|{amount:0.00}|{Plain(line["reference"])}|{Plain(line["description"])}";
            var key = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{content}|{seen[content] = seen.GetValueOrDefault(content) + 1}")));
            if (known.Contains(key)) { line.Duplicate("This entry was imported before."); continue; }
            line.Apply = () => db.StatementLines.Add(new StatementLine { BatchId = batchId, PostedOn = on, Amount = amount, Reference = line["reference"], Description = line["description"], LineKey = key });
        }
    }

    async Task Balances(List<Line> lines, int batchId)
    {
        var people = (await db.Residents.Where(r => r.Status == "Active").ToListAsync()).GroupBy(r => BookingService.PhoneKey(r.Phone)).Where(g => g.Key.Length == 10).ToDictionary(g => g.Key, g => g.ToList());
        var billed = (await db.Invoices.Select(i => new { i.ResidentId, i.Month }).ToListAsync()).Select(i => (i.ResidentId, i.Month)).ToHashSet();
        var deposits = new HashSet<int>();
        foreach (var line in lines)
        {
            bool owes = Amount(line, "amount", out var amount) && amount > 0, holds = Amount(line, "deposit", out var deposit) && deposit > 0;
            if (line.Ready && !owes && !holds) line.Error("Give the rent owed or the deposit held.");
            if (!people.TryGetValue(BookingService.PhoneKey(line["phone"]), out var matches)) { if (line["phone"] != "") line.Error("No current resident has this phone number."); continue; }
            if (matches.Count > 1) { line.Error("More than one resident has this phone number."); continue; }
            var resident = matches[0];
            if (line["name"] != "" && !string.Equals(line["name"], resident.Name, StringComparison.OrdinalIgnoreCase)) line.Error($"This phone number belongs to {resident.Name}.");
            var month = DateOnly.TryParseExact(line["month"].Length == 7 ? line["month"] + "-01" : line["month"], "yyyy-MM-dd", out var m) ? m : (DateOnly?)null;
            if (owes && month == null) line.Error("Write the rent month as 2026-12.");
            if (owes && (month > Clock.Today || month < new DateOnly(resident.JoinedOn.Year, resident.JoinedOn.Month, 1))) line.Error("The rent month must be during the stay and not in the future.");
            if (!line.Ready) continue;
            var key = month?.ToString("yyyy-MM") ?? "";
            // Amounts already in the books are never replaced, and half a row is never imported.
            var already = new List<string>();
            if (owes && !billed.Add((resident.Id, key))) already.Add($"{resident.Name} already has an invoice for {key}.");
            if (holds && (resident.Deposit != 0 || !deposits.Add(resident.Id))) already.Add($"{resident.Name} already has a deposit recorded.");
            if (already.Count > 0) { if (already.Count == (owes ? 1 : 0) + (holds ? 1 : 0)) line.Duplicate(string.Join(" ", already)); else line.Error(string.Join(" ", already) + " Remove that amount from this row."); continue; }
            line.Apply = () =>
            {
                if (owes) db.Invoices.Add(new Invoice { ResidentId = resident.Id, Kind = "Opening balance", Month = key, DueDate = month!.Value < resident.JoinedOn ? resident.JoinedOn : month.Value, Amount = amount });
                if (!holds) return;
                resident.Deposit = deposit;
                db.Ledger.Add(new DepositEntry { ResidentId = resident.Id, Kind = "Collection", Amount = deposit, IdempotencyKey = $"import:{batchId}:{line.Row}" });
            };
        }
    }
}

public sealed record ProblemRow(int Row, string State, string Message, Dictionary<string, string> Values);
public sealed record ImportConfirmation(bool SkipErrors = false, bool Repeat = false);
public sealed class ImportRow
{
    public int Id { get; init; }
    public string Kind { get; init; } = "";
    public string FileName { get; init; } = "";
    public string Status { get; init; } = "";
    public int RowCount { get; init; }
    public int Imported { get; init; }
    public int Skipped { get; init; }
    public int Failed { get; init; }
    public string? User { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? CompletedAt { get; init; }
}
