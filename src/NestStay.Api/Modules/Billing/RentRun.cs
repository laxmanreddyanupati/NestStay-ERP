using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Billing;

// The stretch of days one rent invoice is for. The key is unique for each resident, so a period is billed once.
public sealed record BillingPeriod(string Key, DateOnly Start, DateOnly End)
{
    public string Month => Start.ToString("yyyy-MM");
    public int Days => End.DayNumber - Start.DayNumber + 1;
}

// How one resident pays rent.
public sealed record RentTerms(string Plan, string Cycle, DateOnly JoinedOn, decimal Rent, bool ProrateFirst, int DueDays)
{
    public bool IsCalendar => Plan == "Monthly" && Cycle != "Joining";

    public BillingPeriod PeriodAt(DateOnly day)
    {
        if (IsCalendar)
        {
            var first = new DateOnly(day.Year, day.Month, 1);
            return new($"rent:{first:yyyy-MM}", first, first.AddMonths(1).AddDays(-1));
        }
        DateOnly start, end;
        if (Plan == "Monthly")
        {
            // Counted from the joining day each time, so someone who joined on the 31st returns to it after February.
            var n = Math.Max(0, (day.Year - JoinedOn.Year) * 12 + day.Month - JoinedOn.Month);
            if (n > 0 && JoinedOn.AddMonths(n) > day) n--;
            (start, end) = (JoinedOn.AddMonths(n), JoinedOn.AddMonths(n + 1).AddDays(-1));
        }
        else
        {
            start = JoinedOn.AddDays(Math.Max(0, day.DayNumber - JoinedOn.DayNumber) / 7 * 7);
            end = start.AddDays(6);
        }
        return new($"rent:{start:yyyy-MM-dd}", start, end);
    }

    // Rent for part of a period. stays lists the rent from each day on, when a room change should count by the day.
    public decimal Charge(BillingPeriod period, DateOnly from, DateOnly to, IReadOnlyList<(DateOnly From, decimal Rent)>? stays = null)
    {
        // Daily rent is already the price of a day.
        var total = Days(from, to, stays);
        return decimal.Round(Plan == "Daily" ? total : total / period.Days, 2, MidpointRounding.AwayFromZero);
    }

    // The rent of each day added up, before it is divided by the days of the period.
    public decimal Days(DateOnly from, DateOnly to, IReadOnlyList<(DateOnly From, decimal Rent)>? stays = null)
    {
        decimal total = 0;
        if (to < from) return total;
        var pieces = stays is { Count: > 1 } ? stays : [(from, Rent)];
        for (var i = 0; i < pieces.Count; i++)
        {
            var start = i == 0 || pieces[i].From < from ? from : pieces[i].From;
            var end = i + 1 < pieces.Count && pieces[i + 1].From.AddDays(-1) < to ? pieces[i + 1].From.AddDays(-1) : to;
            if (end >= start) total += pieces[i].Rent * (end.DayNumber - start.DayNumber + 1);
        }
        return total;
    }

    public string Describe(BillingPeriod period, DateOnly from, DateOnly to)
    {
        var days = to.DayNumber - from.DayNumber + 1;
        if (IsCalendar && days == period.Days) return $"Rent for {from:MMMM yyyy}";
        var range = $"Rent for {from:d MMM} to {to:d MMM yyyy}";
        return Plan == "Daily" ? $"{range}, {days} day{(days == 1 ? "" : "s")}" : days == period.Days ? range : $"{range}, {days} of {period.Days} days";
    }
}

// Key, when there is one, stops the same thing being billed twice.
public sealed record DraftLine(string Kind, string Description, decimal Amount, int? ItemId = null, string? Key = null);
public sealed class InvoiceDraft
{
    public int ResidentId { get; init; }
    public string Resident { get; init; } = "";
    public string Property { get; init; } = "";
    public string Room { get; init; } = "";
    public string Key { get; init; } = "";
    public string Month { get; init; } = "";
    public DateOnly PeriodStart { get; init; }
    public DateOnly PeriodEnd { get; init; }
    public DateOnly DueDate { get; init; }
    public List<DraftLine> Lines { get; init; } = [];
    public decimal Total => Lines.Sum(l => l.Amount);
    // What the resident already owes, and the advance that will be used against this invoice.
    public decimal Outstanding { get; set; }
    public decimal Advance { get; set; }
}

public sealed record RunOptions(DateOnly Month, DateOnly Until, DateOnly? DueDate, int DefaultDueDay = 5, int? PropertyId = null, IReadOnlyCollection<int>? ResidentIds = null, bool NeverLate = false, DateOnly? EndOn = null);

// Works out which rent invoices are missing, and adds them. Previewing and creating use the same calculation.
public sealed class RentRun(NestStayDbContext db, ReceiptService receipts, ITenantContext tenant)
{
    // Months missed longer ago than this are left for the owner to bill by hand.
    const int CatchUpDays = 92;

    public static IQueryable<Terms> Load(NestStayDbContext db, IQueryable<Resident> residents) => residents.Where(r => r.Room != null).Select(r => new Terms
    {
        Id = r.Id, Name = r.Name, PropertyId = r.Room!.PropertyId, Property = r.Room.Property!.Name, Room = r.Room.Number, Rent = r.Rent, Plan = r.RentPlan, Cycle = r.BillingCycle == "" ? r.Room.Property.BillingCycle : r.BillingCycle, JoinedOn = r.JoinedOn,
        DueDay = r.Room.Property.RentDueDay, DueDays = r.Room.Property.PaymentDueDays, ProrateFirst = r.Room.Property.ProrateFirstMonth, ProrateTransfers = r.Room.Property.ProrateTransfers
    });

    public sealed class Terms
    {
        public int Id { get; init; }
        public string Name { get; init; } = "";
        public int PropertyId { get; init; }
        public string Property { get; init; } = "";
        public string Room { get; init; } = "";
        public decimal Rent { get; init; }
        public string Plan { get; init; } = "";
        public string Cycle { get; init; } = "";
        public DateOnly JoinedOn { get; init; }
        public int? DueDay { get; init; }
        public int DueDays { get; init; }
        public bool ProrateFirst { get; init; }
        public bool ProrateTransfers { get; init; }
        public RentTerms Rules => new(Plan, Cycle, JoinedOn, Rent, ProrateFirst, DueDays);
    }

    public async Task<List<InvoiceDraft>> Plan(RunOptions options, CancellationToken cancellationToken = default)
    {
        var today = Clock.Today;
        var monthEnd = options.Month.AddMonths(1).AddDays(-1);
        var chosen = db.Residents.AsNoTracking().Where(r => r.Status == "Active" && r.JoinedOn <= monthEnd);
        if (options.PropertyId is { } property) chosen = chosen.Where(r => r.Room!.PropertyId == property);
        if (options.ResidentIds is { } only) chosen = chosen.Where(r => only.Contains(r.Id));
        var people = await Load(db, chosen).OrderBy(r => r.Property).ThenBy(r => r.Name).ThenBy(r => r.Id).ToListAsync(cancellationToken);
        var invoices = (await db.Invoices.AsNoTracking().Where(i => i.PeriodKey!.StartsWith("rent:") && chosen.Any(r => r.Id == i.ResidentId)).Select(i => new { i.ResidentId, i.Month, i.PeriodStart, i.PeriodEnd, i.PeriodKey }).ToListAsync(cancellationToken)).ToLookup(i => i.ResidentId);
        // Cancelled so that a correct one is made. Its period may be older than the newest invoice.
        var reopened = (await db.Invoices.AsNoTracking().Where(i => i.Kind == "Rent" && i.PeriodStart != null && i.PeriodKey!.StartsWith("void:") && chosen.Any(r => r.Id == i.ResidentId)).Select(i => new { i.ResidentId, Start = i.PeriodStart!.Value }).ToListAsync(cancellationToken)).ToLookup(i => i.ResidentId, i => i.Start);
        var items = (await db.BillingItems.AsNoTracking().Where(i => i.CancelledAt == null && (i.Recurring || i.InvoiceId == null) && chosen.Any(r => r.Id == i.ResidentId)).OrderBy(i => i.Id).ToListAsync(cancellationToken)).ToLookup(i => i.ResidentId);
        var stays = people.Any(p => p.ProrateTransfers)
            ? (await db.Occupancies.AsNoTracking().Where(o => chosen.Any(r => r.Id == o.ResidentId)).OrderBy(o => o.FromDate).ThenBy(o => o.Id).Select(o => new { o.ResidentId, o.FromDate, o.Rent }).ToListAsync(cancellationToken)).ToLookup(o => o.ResidentId) : null;
        var drafts = new List<InvoiceDraft>();
        foreach (var person in people)
        {
            var rules = person.Rules;
            // An invoice without its own dates is for the whole of its month.
            var covered = invoices[person.Id].Select(i => { var first = DateOnly.TryParseExact(i.Month + "-01", "yyyy-MM-dd", out var m) ? m : options.Month; return (Start: i.PeriodStart ?? first, End: i.PeriodEnd ?? first.AddMonths(1).AddDays(-1)); }).ToList();
            var used = items[person.Id].ToList();
            foreach (var period in Candidates(rules, options, covered.Count == 0 ? null : covered.Max(c => c.End), reopened[person.Id]))
            {
                if (invoices[person.Id].Any(i => i.PeriodKey == period.Key)) continue;
                var from = (rules.ProrateFirst || !rules.IsCalendar) && person.JoinedOn > period.Start ? person.JoinedOn : period.Start;
                // Days an earlier invoice already charged, which happens when the billing cycle is changed.
                foreach (var (_, end) in covered.Where(c => c.Start <= period.End && c.End >= from).OrderBy(c => c.Start)) if (end >= from) from = end.AddDays(1);
                // A final settlement may charge only up to the last day of the stay.
                var to = options.EndOn is { } last && last < period.End ? last : period.End;
                if (from > to) continue;
                var rents = person.ProrateTransfers ? stays![person.Id].Select(s => (s.FromDate, s.Rent)).ToList() : null;
                if (rents is { Count: > 0 }) rents[^1] = (rents[^1].FromDate, person.Rent);
                var rent = rules.Charge(period, from, to, rents);
                var draft = new InvoiceDraft
                {
                    ResidentId = person.Id, Resident = person.Name, Property = person.Property, Room = person.Room, Key = period.Key, Month = period.Month, PeriodStart = from, PeriodEnd = to,
                    DueDate = Due(person, period, options, today), Lines = [new("Rent", rules.Describe(period, from, to), rent)]
                };
                AddItems(draft, used, rent);
                drafts.Add(draft);
                covered.Add((from, to));
            }
        }
        var owing = await receipts.Balances(drafts.Select(d => d.ResidentId).Distinct().ToList(), cancellationToken);
        foreach (var group in drafts.GroupBy(d => d.ResidentId))
        {
            var (due, advance) = owing.GetValueOrDefault(group.Key);
            advance = Math.Max(0, advance - due);
            foreach (var draft in group) { draft.Outstanding = due; draft.Advance = Math.Min(advance, draft.Total); advance -= draft.Advance; due += draft.Total - draft.Advance; }
        }
        return drafts;
    }

    static IEnumerable<BillingPeriod> Candidates(RentTerms rules, RunOptions options, DateOnly? billedThrough, IEnumerable<DateOnly> reopened)
    {
        // Calendar rent is billed for the chosen month and no other.
        if (rules.IsCalendar) { yield return rules.PeriodAt(options.Month); yield break; }
        if (options.Until < rules.JoinedOn) yield break;
        // Without any invoice there is nothing to continue from, so billing starts with the current period.
        var next = billedThrough is { } end ? rules.PeriodAt(end.AddDays(1)) : rules.PeriodAt(options.Until);
        var earliest = options.Until.AddDays(-CatchUpDays);
        foreach (var again in reopened.Select(rules.PeriodAt).Distinct().Where(p => p.Start < next.Start && p.Start >= earliest && p.Start <= options.Until).OrderBy(p => p.Start)) yield return again;
        while (next.Start <= options.Until)
        {
            if (next.Start >= earliest) yield return next;
            next = rules.PeriodAt(next.End.AddDays(1));
        }
    }

    static DateOnly Due(Terms person, BillingPeriod period, RunOptions options, DateOnly today)
    {
        var due = !person.Rules.IsCalendar ? period.Start.AddDays(person.DueDays) : options.DueDate ?? new DateOnly(period.Start.Year, period.Start.Month, Math.Clamp(person.DueDay ?? options.DefaultDueDay, 1, 28));
        // The scheduled run never raises an invoice that is overdue on the day it is created.
        return options.NeverLate && due < today ? today : due;
    }

    // Services and one-off charges first, then discounts, which never take the invoice below zero.
    static void AddItems(InvoiceDraft draft, List<BillingItem> items, decimal rent)
    {
        foreach (var item in items.Where(i => i.StartsOn <= draft.PeriodEnd && (i.EndsOn == null || i.EndsOn >= draft.PeriodStart)).OrderBy(i => i.Kind == "Discount").ThenBy(i => i.Id).ToList())
        {
            var amount = item.Mode == "Percent" ? decimal.Round(rent * item.Amount / 100, 2, MidpointRounding.AwayFromZero) : item.Amount;
            if (item.Kind == "Discount") amount = -Math.Min(amount, draft.Total);
            if (amount == 0) continue;
            draft.Lines.Add(new(item.Kind, item.Mode == "Percent" ? $"{item.Description} ({item.Amount:0.##}%)" : item.Description, amount, item.Id));
            if (!item.Recurring) items.Remove(item);
        }
    }

    // The unique period key is the final guard: if another run got there first, this one is rolled back and retried.
    public async Task<List<Invoice>> Create(List<InvoiceDraft> drafts, CancellationToken cancellationToken = default)
    {
        var oneOff = drafts.SelectMany(d => d.Lines).Where(l => l.ItemId != null).Select(l => l.ItemId!.Value).ToList();
        var items = await db.BillingItems.Where(i => oneOff.Contains(i.Id) && !i.Recurring).ToListAsync(cancellationToken);
        var created = new List<Invoice>();
        foreach (var draft in drafts)
        {
            var invoice = new Invoice { ResidentId = draft.ResidentId, Month = draft.Month, DueDate = draft.DueDate, PeriodStart = draft.PeriodStart, PeriodEnd = draft.PeriodEnd, PeriodKey = draft.Key, Amount = draft.Total };
            foreach (var line in draft.Lines) invoice.Lines.Add(new InvoiceLine { Kind = line.Kind, Description = Short(line.Description), Amount = line.Amount, OccurredOn = draft.PeriodStart, UserId = tenant.UserId == 0 ? null : tenant.UserId });
            db.Invoices.Add(invoice);
            created.Add(invoice);
        }
        await db.SaveChangesAsync(cancellationToken);
        foreach (var (draft, invoice) in drafts.Zip(created))
            foreach (var line in draft.Lines) if (items.FirstOrDefault(i => i.Id == line.ItemId) is { } item) item.InvoiceId = invoice.Id;
        await db.SaveChangesAsync(cancellationToken);
        foreach (var resident in drafts.Where(d => d.Advance > 0).Select(d => d.ResidentId).Distinct()) await receipts.ApplyAdvance(resident);
        return created;
    }

    // The invoice raised on admission. The resident and their stay are already saved.
    public async Task<Invoice> First(Resident resident, CancellationToken cancellationToken)
    {
        var terms = await Load(db, db.Residents.Where(r => r.Id == resident.Id)).SingleAsync(cancellationToken);
        var period = terms.Rules.PeriodAt(resident.JoinedOn);
        var from = terms.ProrateFirst ? resident.JoinedOn : period.Start;
        var amount = terms.Rules.Charge(period, from, period.End);
        // A full month is charged from the joining day, whatever the calendar says.
        var start = from < resident.JoinedOn ? resident.JoinedOn : from;
        var invoice = new Invoice { ResidentId = resident.Id, Month = resident.JoinedOn.ToString("yyyy-MM"), DueDate = resident.JoinedOn, PeriodStart = start, PeriodEnd = period.End, PeriodKey = period.Key, Amount = amount };
        invoice.Lines.Add(new InvoiceLine { Kind = "Rent", Description = terms.Rules.Describe(period, from, period.End), Amount = amount, OccurredOn = start, UserId = tenant.UserId == 0 ? null : tenant.UserId });
        db.Invoices.Add(invoice);
        await db.SaveChangesAsync(cancellationToken);
        return invoice;
    }

    public static string Short(string text, int length = 200) => text.Length <= length ? text : text[..(length - 3)] + "...";
}

public sealed record BillingRunRequest([Required, MaxLength(7)] string Month, DateOnly? DueDate, int? PropertyId, List<int>? ResidentIds = null, int? ExpectedCount = null, decimal? ExpectedTotal = null);
