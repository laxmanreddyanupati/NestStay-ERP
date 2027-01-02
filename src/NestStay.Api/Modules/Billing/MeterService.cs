using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Billing;

// Electricity from meter to invoice. A reading continues from the one before it, its cost is shared between the people
// who were there, and the shares are billed once.
public sealed class MeterService(NestStayDbContext db, InvoiceService invoices, ITenantContext tenant, AuditScope audit)
{
    static readonly string[] Scopes = ["Room", "Individual", "Property", "Common"];
    int? User => tenant.UserId == 0 ? null : tenant.UserId;

    // ---- Meters ----

    // Finance staff place a meter without opening the room pages, so this gives only the numbers.
    public async Task<object> Rooms(int propertyId) => await db.Rooms.AsNoTracking().Where(r => r.PropertyId == propertyId && !r.IsArchived).OrderBy(r => r.Number).Select(r => new { r.Id, r.Number }).ToListAsync();

    public async Task<object> List(int? propertyId, bool archived) => await db.Meters.AsNoTracking().Where(m => m.IsArchived == archived && (propertyId == null || m.PropertyId == propertyId)).OrderBy(m => m.PropertyId).ThenBy(m => m.Name).Select(m => new
    {
        m.Id, m.PropertyId, Property = db.Properties.Where(p => p.Id == m.PropertyId).Select(p => p.Name).FirstOrDefault(), m.Scope, m.RoomId, Room = db.Rooms.Where(r => r.Id == m.RoomId).Select(r => r.Number).FirstOrDefault(), m.Bed, m.Name, m.Serial, m.Sharing, m.Rate, m.FixedCharge, m.StartReading, m.StartOn, m.IsArchived,
        Last = db.MeterReadings.Where(r => r.MeterId == m.Id && r.Status != "Cancelled").OrderByDescending(r => r.ReadOn).Select(r => new { r.ReadOn, r.Current }).FirstOrDefault()
    }).ToListAsync();

    public async Task<object> Save(MeterRequest input, int? id)
    {
        if (!Scopes.Contains(input.Scope) || input.Sharing is not ("Equal" or "Days")) throw ApiException.Invalid("Choose what the meter measures and how its cost is shared.");
        if (input.Rate is < 0 or > 1000 || decimal.Round(input.Rate, 4) != input.Rate || !Money.Valid(input.FixedCharge) || !Money.Valid(input.StartReading)) throw ApiException.Invalid("Check the rate, the fixed charge and the first reading.");
        if (!await db.Properties.AnyAsync(p => p.Id == input.PropertyId && !p.IsArchived)) throw ApiException.Invalid("Choose an active property.");
        var own = input.Scope is "Room" or "Individual";
        if (own && !await db.Rooms.AnyAsync(r => r.Id == input.RoomId && r.PropertyId == input.PropertyId && !r.IsArchived && (input.Scope == "Room" || input.Bed >= 1 && input.Bed <= r.Capacity))) throw ApiException.Invalid(input.Scope == "Room" ? "Choose the room this meter is for." : "Choose the room and bed this meter is for.");
        if (input.StartOn == default || input.StartOn > Clock.Today) throw ApiException.Invalid("The first reading cannot be in the future.");
        var name = input.Name.Trim();
        if (await db.Meters.AnyAsync(m => m.PropertyId == input.PropertyId && m.Name == name && m.Id != id)) throw ApiException.Conflict("This property already has a meter with that name.");
        Meter meter;
        if (id is { } existing)
        {
            meter = await db.Meters.SingleOrDefaultAsync(m => m.Id == existing) ?? throw ApiException.NotFound("Meter not found.");
            var fixedNow = await db.MeterReadings.AnyAsync(r => r.MeterId == existing);
            if (fixedNow && (meter.PropertyId != input.PropertyId || meter.Scope != input.Scope || meter.RoomId != (own ? input.RoomId : null) || meter.Bed != (input.Scope == "Individual" ? input.Bed : null) || meter.StartReading != input.StartReading || meter.StartOn != input.StartOn))
                throw ApiException.Conflict("This meter already has readings. Archive it and add a new one to change what it measures.");
        }
        else db.Meters.Add(meter = new Meter());
        (meter.PropertyId, meter.Scope, meter.RoomId, meter.Bed) = (input.PropertyId, input.Scope, own ? input.RoomId : null, input.Scope == "Individual" ? input.Bed : null);
        (meter.Name, meter.Serial, meter.Sharing, meter.Rate, meter.FixedCharge, meter.StartReading, meter.StartOn, meter.IsArchived) = (name, input.Serial?.Trim() ?? "", input.Sharing, input.Rate, input.FixedCharge, input.StartReading, input.StartOn, input.IsArchived);
        await db.SaveChangesAsync();
        audit.EntityId = meter.Id;
        audit.Details = $"{meter.Name}, INR {meter.Rate:0.####} a unit";
        return new { meter.Id };
    }

    // ---- Readings ----

    public sealed record Checked(int MeterId, string Meter, DateOnly FromOn, DateOnly ReadOn, decimal Previous, decimal Current, decimal Units, decimal Rate, decimal FixedCharge, decimal Amount, string? Error, string? Warning);

    public async Task<List<Checked>> Check(ReadingsRequest input, CancellationToken cancellationToken)
    {
        if (input.Readings.Count is 0 or > 500) throw ApiException.Invalid("Enter 1 to 500 readings.");
        var ids = input.Readings.Select(r => r.MeterId).ToList();
        var meters = await db.Meters.AsNoTracking().Where(m => ids.Contains(m.Id) && !m.IsArchived).ToDictionaryAsync(m => m.Id, cancellationToken);
        var history = (await db.MeterReadings.AsNoTracking().Where(r => ids.Contains(r.MeterId) && r.Status != "Cancelled").ToListAsync(cancellationToken)).ToLookup(r => r.MeterId);
        var seen = new HashSet<int>();
        return input.Readings.Select(row =>
        {
            if (!meters.TryGetValue(row.MeterId, out var meter)) return new Checked(row.MeterId, "", default, row.ReadOn, 0, row.Current, 0, 0, 0, 0, "This meter was not found.", null);
            var last = history[meter.Id].OrderByDescending(r => r.ReadOn).FirstOrDefault();
            var (previous, from) = last == null ? (meter.StartReading, meter.StartOn) : (last.Current, last.ReadOn.AddDays(1));
            var units = row.Current - previous;
            var amount = decimal.Round(units * meter.Rate + meter.FixedCharge, 2, MidpointRounding.AwayFromZero);
            var usual = history[meter.Id].Where(r => r.Current > r.Previous).Select(r => (r.Current - r.Previous) / (r.ReadOn.DayNumber - r.FromOn.DayNumber + 1)).DefaultIfEmpty(0).Average();
            var error = !seen.Add(meter.Id) ? "This meter is listed twice." : !Money.Valid(row.Current) ? "Enter the reading with up to two decimal places." : row.ReadOn == default || row.ReadOn > Clock.Today ? "The reading date cannot be in the future."
                : row.ReadOn < from ? $"A reading up to {from.AddDays(-1):dd MMM yyyy} is already recorded." : units < 0 ? $"The reading is lower than the last one, {previous:0.##}. Check it, or add a new meter if this one was replaced." : amount > 10_000_000 ? "This reading is far too high. Check it." : null;
            var days = Math.Max(1, row.ReadOn.DayNumber - from.DayNumber + 1);
            var warning = error != null ? null : units == 0 ? "No units were used." : usual > 0 && units / days > usual * 3 ? $"This is more than three times the usual use of {usual * days:0.#} units." : null;
            return new Checked(meter.Id, meter.Name, from, row.ReadOn, previous, row.Current, units, meter.Rate, meter.FixedCharge, amount, error, warning);
        }).ToList();
    }

    public async Task<object> Record(ReadingsRequest input, CancellationToken cancellationToken)
    {
        var rows = await Check(input, cancellationToken);
        if (rows.FirstOrDefault(r => r.Error != null) is { } bad) throw ApiException.Invalid($"{(bad.Meter == "" ? "A meter" : bad.Meter)}: {bad.Error}");
        if (!input.AcceptWarnings && rows.FirstOrDefault(r => r.Warning != null) is { } odd) throw ApiException.Conflict($"{odd.Meter}: {odd.Warning} Confirm the readings if they are right.");
        var saved = rows.Zip(input.Readings).Select(x => new MeterReading { MeterId = x.First.MeterId, FromOn = x.First.FromOn, ReadOn = x.First.ReadOn, Previous = x.First.Previous, Current = x.First.Current, Rate = x.First.Rate, FixedCharge = x.First.FixedCharge, Amount = x.First.Amount, Note = x.Second.Note?.Trim() ?? "", UserId = User }).ToList();
        db.MeterReadings.AddRange(saved);
        await db.SaveChangesAsync(cancellationToken);
        audit.Details = $"{saved.Count} reading(s), INR {saved.Sum(r => r.Amount):0.00}";
        return saved.Select(r => new { r.Id, r.MeterId, r.Amount });
    }

    public IQueryable<ReadingRow> Readings(ListQuery query, int? meterId)
    {
        var source = from r in db.MeterReadings.AsNoTracking() join m in db.Meters on r.MeterId equals m.Id select new { r, m };
        if (query.PropertyId is { } property) source = source.Where(x => x.m.PropertyId == property);
        if (meterId is { } meter) source = source.Where(x => x.m.Id == meter);
        if (query.Status is { Length: > 0 } status) source = source.Where(x => x.r.Status == status);
        if (query.From is { } from) source = source.Where(x => x.r.ReadOn >= from);
        if (query.To is { } to) source = source.Where(x => x.r.ReadOn <= to);
        if (query.Term is { } term) source = source.Where(x => x.m.Name.ToLower().Contains(term));
        source = query.Sort switch { "amount" => source.By(x => x.r.Amount, query.Descending).ThenByDescending(x => x.r.Id), "meter" => source.By(x => x.m.Name, query.Descending).ThenByDescending(x => x.r.Id), _ => source.OrderByDescending(x => x.r.ReadOn).ThenByDescending(x => x.r.Id) };
        return source.Select(x => new ReadingRow
        {
            Id = x.r.Id, MeterId = x.m.Id, Meter = x.m.Name, Scope = x.m.Scope, Property = db.Properties.Where(p => p.Id == x.m.PropertyId).Select(p => p.Name).FirstOrDefault() ?? "", FromOn = x.r.FromOn, ReadOn = x.r.ReadOn, Previous = x.r.Previous, Current = x.r.Current,
            Units = x.r.Current - x.r.Previous, Rate = x.r.Rate, Amount = x.r.Amount, Status = x.r.Status, Note = x.r.Note, Photos = db.Attachments.Count(a => a.OwnerType == "meter" && a.OwnerId == x.r.Id), Billed = db.ElectricityShares.Where(s => s.ReadingId == x.r.Id && s.InvoiceId != null).Sum(s => (decimal?)s.Amount) ?? 0m
        });
    }

    // Only the latest reading can be taken back, because the one after it starts where it ended. Residents already billed
    // for it get a credit note.
    public async Task Cancel(int id, string reason)
    {
        var reading = await db.MeterReadings.SingleOrDefaultAsync(r => r.Id == id) ?? throw ApiException.NotFound("Reading not found.");
        if (reading.Status == "Cancelled") throw ApiException.Conflict("This reading was already cancelled.");
        if (await db.MeterReadings.AnyAsync(r => r.MeterId == reading.MeterId && r.Status != "Cancelled" && r.ReadOn > reading.ReadOn)) throw ApiException.Conflict("Cancel the later reading of this meter first.");
        var shares = await db.ElectricityShares.Where(s => s.ReadingId == id && s.InvoiceId != null).ToListAsync();
        if (shares.Count > 0 && !StaffPermissions.IsOwner(tenant.Role)) throw ApiException.Forbidden("Only the owner can cancel a reading that has been billed.");
        foreach (var share in shares)
        {
            var invoice = await db.Invoices.SingleAsync(i => i.Id == share.InvoiceId);
            // A credit note may already have reduced this invoice.
            await invoices.AddLine(invoice, "Credit note", $"Electricity reading cancelled: {reason.Trim()}", -Math.Min(share.Amount, invoice.Amount), Clock.Today, $"elec-off:{id}:{share.ResidentId}");
        }
        (reading.Status, reading.Note) = ("Cancelled", RentRun.Short(reason.Trim(), 300));
        await db.SaveChangesAsync();
        audit.Details = RentRun.Short(reason.Trim(), 300);
    }

    // ---- Sharing ----

    public sealed record Share(int ReadingId, int ResidentId, string Resident, bool Present, string Meter, DateOnly FromOn, DateOnly ReadOn, int Days, decimal Units, decimal Rate, decimal Amount);

    // Who lived behind each meter and was not billed yet, and what each of them owes. Together with what was billed already, the
    // shares add up to the reading exactly. Someone who is checking out pays up to their last day.
    public async Task<List<Share>> Shares(IReadOnlyCollection<int> readingIds, CancellationToken cancellationToken, int? leaving = null, DateOnly? lastDay = null)
    {
        var billed = (await db.ElectricityShares.AsNoTracking().Where(s => readingIds.Contains(s.ReadingId)).Select(s => new { s.ReadingId, s.ResidentId, s.Amount, s.Units }).ToListAsync(cancellationToken)).ToLookup(s => s.ReadingId);
        var rows = await (from r in db.MeterReadings.AsNoTracking() join m in db.Meters on r.MeterId equals m.Id where readingIds.Contains(r.Id) && r.Status != "Cancelled" && m.Scope != "Common" orderby r.Id select new { Reading = r, Meter = m }).ToListAsync(cancellationToken);
        if (rows.Count == 0) return [];
        var (start, end) = (rows.Min(x => x.Reading.FromOn), rows.Max(x => x.Reading.ReadOn));
        var properties = rows.Select(x => x.Meter.PropertyId).Distinct().ToList();
        var stays = await (from o in db.Occupancies.AsNoTracking() join room in db.Rooms on o.RoomId equals room.Id join p in db.Residents on o.ResidentId equals p.Id
                           where properties.Contains(room.PropertyId) && o.FromDate <= end && (o.ToDate == null || o.ToDate >= start) select new { o.Id, o.ResidentId, p.Name, Present = p.Status == "Active", o.RoomId, o.Bed, room.PropertyId, o.FromDate, o.ToDate }).ToListAsync(cancellationToken);
        var shares = new List<Share>();
        foreach (var x in rows)
        {
            var (reading, meter) = (x.Reading, x.Meter);
            var people = stays.Where(s => s.PropertyId == meter.PropertyId && (meter.Scope == "Property" || s.RoomId == meter.RoomId && (meter.Scope == "Room" || s.Bed == meter.Bed))).Select(s =>
            {
                // The day of a room change belongs to the new room.
                var last = s.ToDate is { } left && stays.Any(n => n.ResidentId == s.ResidentId && n.Id > s.Id && n.FromDate == left) ? left.AddDays(-1) : s.ToDate ?? reading.ReadOn;
                if (s.ResidentId == leaving && lastDay < last) last = lastDay.Value;
                var (from, to) = (s.FromDate > reading.FromOn ? s.FromDate : reading.FromOn, last < reading.ReadOn ? last : reading.ReadOn);
                return new { s.ResidentId, s.Name, s.Present, Days = to.DayNumber - from.DayNumber + 1 };
            }).Where(s => s.Days > 0 && billed[reading.Id].All(b => b.ResidentId != s.ResidentId)).GroupBy(s => new { s.ResidentId, s.Name, s.Present }).Select(g => new { g.Key.ResidentId, g.Key.Name, g.Key.Present, Days = g.Sum(s => s.Days) }).OrderBy(s => s.ResidentId).ToList();
            if (people.Count == 0) continue;
            var weights = people.Select(p => meter.Sharing == "Equal" ? 1 : p.Days).ToList();
            var (amounts, units) = (Split(Math.Max(0, reading.Amount - billed[reading.Id].Sum(b => b.Amount)), weights), Split(Math.Max(0, reading.Current - reading.Previous - billed[reading.Id].Sum(b => b.Units)), weights));
            shares.AddRange(people.Select((p, i) => new Share(reading.Id, p.ResidentId, p.Name, p.Present, meter.Name, reading.FromOn, reading.ReadOn, p.Days, units[i], reading.Rate, amounts[i])));
        }
        return shares;
    }

    // Splits to the paisa. What rounding leaves over goes to those who lost the most by it.
    public static decimal[] Split(decimal total, IReadOnlyList<int> weights)
    {
        var sum = weights.Sum(w => (decimal)w);
        var exact = weights.Select(w => total * w / sum).ToArray();
        var parts = exact.Select(e => decimal.Floor(e * 100) / 100).ToArray();
        var left = (int)((total - parts.Sum()) * 100);
        foreach (var i in Enumerable.Range(0, parts.Length).OrderByDescending(i => exact[i] - parts[i]).ThenBy(i => i).Take(left)) parts[i] += 0.01m;
        return parts;
    }

    public static string Describe(Share s) => $"Electricity, {s.Meter}: {s.Units:0.##} units at INR {s.Rate:0.####}, {s.FromOn:d MMM} to {s.ReadOn:d MMM yyyy} ({s.Days} days)";
    public static DraftLine Line(Share s) => new("Electricity", Describe(s), s.Amount, Key: $"elec:{s.ReadingId}:{s.ResidentId}");

    // Everything recorded and not billed yet, for one resident or for all.
    public async Task<List<Share>> Unbilled(int? propertyId, int? residentId, CancellationToken cancellationToken, DateOnly? lastDay = null)
    {
        var ids = await (from r in db.MeterReadings join m in db.Meters on r.MeterId equals m.Id where r.Status == "Recorded" && m.Scope != "Common" && (propertyId == null || m.PropertyId == propertyId) select r.Id).ToListAsync(cancellationToken);
        return (await Shares(ids, cancellationToken, residentId, lastDay)).Where(s => residentId == null || s.ResidentId == residentId).ToList();
    }

    public async Task<object> Preview(int? propertyId, CancellationToken cancellationToken)
    {
        var shares = await Unbilled(propertyId, null, cancellationToken);
        var waiting = await (from r in db.MeterReadings.AsNoTracking() join m in db.Meters on r.MeterId equals m.Id where r.Status == "Recorded" && (propertyId == null || m.PropertyId == propertyId) select new { r.Id, r.Amount, m.Scope, m.Name }).ToListAsync(cancellationToken);
        var charged = shares.Where(s => s.Present && s.Amount > 0).ToList();
        return new
        {
            count = charged.Select(s => s.ResidentId).Distinct().Count(), total = charged.Sum(s => s.Amount),
            residents = charged.GroupBy(s => new { s.ResidentId, s.Resident }).Select(g => new { g.Key.ResidentId, g.Key.Resident, total = g.Sum(s => s.Amount), lines = g.Select(s => new { s.Meter, s.FromOn, s.ReadOn, s.Days, s.Units, s.Amount }) }).OrderBy(g => g.Resident),
            // Someone who left without this on their settlement. Their part is not passed on to the others.
            departed = shares.Where(s => !s.Present).Select(s => new { s.Resident, s.Meter, s.Days, s.Amount }),
            vacant = waiting.Where(r => r.Scope != "Common" && shares.All(s => s.ReadingId != r.Id) && !db.ElectricityShares.Any(s => s.ReadingId == r.Id)).Select(r => new { r.Name, r.Amount }), common = waiting.Where(r => r.Scope == "Common").Select(r => new { r.Name, r.Amount })
        };
    }

    public async Task<object> Bill(ElectricityRun input, CancellationToken cancellationToken)
    {
        if (input.DueDate < Clock.Today || input.DueDate > Clock.Today.AddDays(90)) throw ApiException.Invalid("Choose a due date within the next 90 days.");
        var shares = await Unbilled(input.PropertyId, null, cancellationToken);
        var charged = shares.Where(s => s.Present && s.Amount > 0).ToList();
        var groups = charged.GroupBy(s => s.ResidentId).ToList();
        if (groups.Count != input.ExpectedCount || charged.Sum(s => s.Amount) != input.ExpectedTotal) throw ApiException.Conflict("The figures changed since the preview. Preview the bills again.");
        foreach (var group in groups)
        {
            var own = group.OrderBy(s => s.ReadingId).ToList();
            var invoice = await invoices.Issue(group.Key, "Electricity", $"elec:{own[0].ReadingId}", input.DueDate, own.Select(Line).ToList(), own.Max(s => s.ReadOn), own.Min(s => s.FromOn), own.Max(s => s.ReadOn));
            foreach (var share in own) Add(share, invoice.Id);
        }
        foreach (var share in shares.Where(s => !s.Present || s.Amount == 0)) Add(share, null);
        // A reading is finished when nobody is left to bill for it, including one from an empty room and a common-area one.
        var done = await (from r in db.MeterReadings join m in db.Meters on r.MeterId equals m.Id where r.Status == "Recorded" && (input.PropertyId == null || m.PropertyId == input.PropertyId) select r).ToListAsync(cancellationToken);
        if (done.Count == 0) throw ApiException.Conflict("There are no readings waiting to be billed.");
        foreach (var reading in done) (reading.Status, reading.BilledAt) = ("Billed", DateTimeOffset.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
        audit.Details = $"{groups.Count} invoice(s), INR {charged.Sum(s => s.Amount):0.00}";
        return new { added = groups.Count, total = charged.Sum(s => s.Amount), readings = done.Count };
    }

    public void Add(Share share, int? invoiceId) => db.ElectricityShares.Add(new ElectricityShare { ReadingId = share.ReadingId, ResidentId = share.ResidentId, Days = share.Days, Units = share.Units, Amount = share.Amount, InvoiceId = invoiceId });

    public async Task<object> History(int residentId) => await (from s in db.ElectricityShares.AsNoTracking() join r in db.MeterReadings on s.ReadingId equals r.Id join m in db.Meters on r.MeterId equals m.Id
        where s.ResidentId == residentId && r.Status != "Cancelled" && s.InvoiceId != null orderby r.ReadOn descending, s.Id descending
        select new { s.Id, meter = m.Name, m.Sharing, r.FromOn, r.ReadOn, r.Previous, r.Current, total = r.Current - r.Previous, r.Rate, s.Days, s.Units, s.Amount, s.InvoiceId }).Take(60).ToListAsync();
}

public sealed class ReadingRow
{
    public int Id { get; init; }
    public int MeterId { get; init; }
    public string Meter { get; init; } = "";
    public string Scope { get; init; } = "";
    public string Property { get; init; } = "";
    public DateOnly FromOn { get; init; }
    public DateOnly ReadOn { get; init; }
    public decimal Previous { get; init; }
    public decimal Current { get; init; }
    public decimal Units { get; init; }
    public decimal Rate { get; init; }
    public decimal Amount { get; init; }
    public decimal Billed { get; init; }
    public string Status { get; init; } = "";
    public string Note { get; init; } = "";
    public int Photos { get; init; }
}
public sealed record MeterRequest(int PropertyId, [Required, MaxLength(12)] string Scope, int? RoomId, int? Bed, [Required, MaxLength(80)] string Name, [MaxLength(60)] string? Serial, decimal Rate, decimal FixedCharge, decimal StartReading, DateOnly StartOn, [Required, MaxLength(8)] string Sharing = "Days", bool IsArchived = false);
public sealed record ReadingInput(int MeterId, DateOnly ReadOn, decimal Current, [MaxLength(300)] string? Note = null);
public sealed record ReadingsRequest([Required] List<ReadingInput> Readings, bool AcceptWarnings = false);
public sealed record ElectricityRun(int? PropertyId, DateOnly DueDate, int ExpectedCount, decimal ExpectedTotal);
