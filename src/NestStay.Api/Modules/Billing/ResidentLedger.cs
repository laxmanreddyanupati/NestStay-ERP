using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Files;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Billing;

public sealed record LedgerEntry(DateOnly Date, string Kind, string Details, decimal Charge, decimal Credit, decimal Balance);

// A resident's account, put together from the entries themselves each time it is read. There is no stored balance that
// could drift away from them. The deposit is the resident's own money, so it is kept on a page of its own.
public sealed class ResidentLedger(NestStayDbContext db, ReceiptService receipts)
{
    sealed record Raw(DateOnly Date, int Order, int Id, string Kind, string Details, decimal Amount);

    static DateOnly Day(DateTimeOffset at) => DateOnly.FromDateTime(at.ToOffset(TimeSpan.FromMinutes(330)).DateTime);

    async Task<List<Raw>> Rent(int id, CancellationToken cancellationToken)
    {
        var rows = (await db.InvoiceLines.AsNoTracking().Where(l => l.Invoice!.ResidentId == id).Select(l => new { l.Id, l.InvoiceId, l.Kind, l.Description, l.Amount, l.OccurredOn }).ToListAsync(cancellationToken))
            .Select(l => new Raw(l.OccurredOn, l.Amount >= 0 ? 0 : 2, l.Id, l.Kind, $"{l.Description} (invoice #{l.InvoiceId})", l.Amount)).ToList();
        rows.AddRange((await db.Receipts.AsNoTracking().Where(r => r.ResidentId == id).ToListAsync(cancellationToken)).Select(r => new Raw(r.ReceivedOn, r.Amount >= 0 ? 3 : 1, r.Id, r.Amount >= 0 ? "Payment" : "Payment reversed",
            $"{r.Method}{(r.Reference == "" || r.Reference.StartsWith(ReceiptService.LegacyKeyPrefix) ? "" : " " + r.Reference)} (receipt #{r.ReversesId ?? r.Id}){(r.Amount < 0 ? ": " + r.Note : "")}", -r.Amount)));
        rows.AddRange((await db.Payments.AsNoTracking().Where(p => p.ReceiptId == null && p.Invoice!.ResidentId == id).ToListAsync(cancellationToken)).Select(p => new Raw(p.PaidOn, 4, p.Id, "Deposit used", $"Paid from the security deposit (invoice #{p.InvoiceId})", -p.Amount)));
        rows.AddRange((await db.Refunds.AsNoTracking().Where(r => r.ResidentId == id && r.Source == "Advance" && r.Status == "Paid").ToListAsync(cancellationToken)).Select(r => new Raw(r.PaidOn!.Value, 5, r.Id, "Refund", $"Advance returned by {r.Method} (refund #{r.Id})", r.Amount)));
        return rows;
    }

    async Task<List<Raw>> Deposit(int id, CancellationToken cancellationToken) => (await db.Ledger.AsNoTracking().Where(e => e.ResidentId == id).ToListAsync(cancellationToken)).Select(e => new Raw(e.OccurredOn ?? Day(e.CreatedAt), e.Kind == "Collection" ? 0 : 1, e.Id, e.Kind switch { "Collection" => "Deposit received", "Rent" => "Used for dues", "Damage" => "Damage", _ => "Deposit returned" },
        string.Join(" ", new[] { e.Method, e.Reference, e.Note }.Where(t => t != "")), e.Kind == "Collection" ? e.Amount : -e.Amount)).ToList();

    static (decimal Opening, List<LedgerEntry> Entries, decimal Closing) Run(List<Raw> rows, DateOnly? from, DateOnly? to, int sign)
    {
        var ordered = rows.Where(r => to == null || r.Date <= to).OrderBy(r => r.Date).ThenBy(r => r.Order).ThenBy(r => r.Id).ToList();
        var opening = ordered.Where(r => r.Date < from).Sum(r => r.Amount);
        var balance = opening;
        var entries = new List<LedgerEntry>();
        foreach (var row in ordered.Where(r => from == null || r.Date >= from))
        {
            balance += row.Amount;
            var added = row.Amount * sign;
            entries.Add(new(row.Date, row.Kind, row.Details, added > 0 ? added : 0, added < 0 ? -added : 0, balance));
        }
        return (opening, entries, balance);
    }

    public async Task<ResidentAccount> Account(int id, DateOnly? from, DateOnly? to, CancellationToken cancellationToken)
    {
        if (from > to) throw ApiException.Invalid("The first day must be before the last.");
        var person = await db.Residents.AsNoTracking().Where(r => r.Id == id).Select(r => new { r.Id, r.Name, r.Phone, r.Status, r.JoinedOn, r.CheckoutDate, r.Rent, r.RentPlan, Room = r.Room!.Number, r.Bed, Property = r.Room.Property!.Name, r.DepositAgreed }).SingleOrDefaultAsync(cancellationToken) ?? throw ApiException.NotFound("Resident not found.");
        var rent = Run(await Rent(id, cancellationToken), from, to, 1);
        var deposit = Run(await Deposit(id, cancellationToken), from, to, -1);
        var (due, advance) = (await receipts.Balances([id], cancellationToken)).GetValueOrDefault(id);
        var unpaid = await receipts.Dues(id);
        return new(person.Id, person.Name, person.Phone, person.Status, person.Property, person.Room, person.Bed, person.Rent, person.RentPlan, person.JoinedOn, person.CheckoutDate, person.DepositAgreed, due, advance, unpaid.Where(d => d.DueDate < Clock.Today).Sum(d => d.Balance),
            unpaid, rent.Opening, rent.Entries, rent.Closing, deposit.Opening, deposit.Entries, deposit.Closing);
    }

    public async Task<TableData> Statement(int id, DateOnly? from, DateOnly? to, CancellationToken cancellationToken)
    {
        var account = await Account(id, from, to, cancellationToken);
        static object?[] Row(LedgerEntry e) => [e.Date, e.Kind, e.Details, e.Charge == 0 ? null : e.Charge, e.Credit == 0 ? null : e.Credit, e.Balance];
        List<object?[]> rows = [[from ?? account.JoinedOn, "Opening balance", "", null, null, account.Opening], .. account.Entries.Select(Row)];
        rows.Add([null, "Balance due", "", account.Entries.Sum(e => e.Charge), account.Entries.Sum(e => e.Credit), account.Closing]);
        if (account.DepositEntries.Count > 0 || account.DepositOpening != 0)
        {
            rows.Add([null, "Security deposit", "Kept apart from rent", null, null, account.DepositOpening]);
            rows.AddRange(account.DepositEntries.Select(Row));
            rows.Add([null, "Deposit held", "", null, null, account.DepositClosing]);
        }
        var until = to ?? Clock.Today;
        return new($"Account statement", $"{account.Name}, {(from == null ? "up to" : $"{from:dd MMM yyyy} to")} {until:dd MMM yyyy}",
            [new("date", "Date", "date"), new("kind", "Entry"), new("details", "Details"), new("charge", "Charges", "money"), new("credit", "Payments and credits", "money"), new("balance", "Balance", "money")], rows,
            Facts: [("Resident", account.Name), ("Property", account.Property), ("Room", $"{account.Room}{(account.Bed == null ? "" : $", bed {account.Bed}")}"), ("Joined", account.JoinedOn.ToString("dd MMM yyyy"))]);
    }

    public async Task<object> List(ListQuery query, CancellationToken cancellationToken)
    {
        var source = db.Residents.AsNoTracking();
        if (query.PropertyId is { } property) source = source.Where(r => r.Room!.PropertyId == property);
        if (query.Term is { } term) source = source.Where(r => r.Name.ToLower().Contains(term) || r.Phone.Contains(term) || r.Room!.Number.ToLower().Contains(term));
        var rows = source.Select(r => new AccountRow
        {
            Id = r.Id, Name = r.Name, Property = r.Room!.Property!.Name, Room = r.Room.Number, Bed = r.Bed, Status = r.Status, Rent = r.Rent, RentPlan = r.RentPlan, Deposit = r.Status == "Active" ? r.Deposit : 0,
            Due = (db.Invoices.Where(i => i.ResidentId == r.Id).Sum(i => (decimal?)i.Amount) ?? 0m) - (db.Payments.Where(p => p.Invoice!.ResidentId == r.Id).Sum(p => (decimal?)p.Amount) ?? 0m),
            Advance = (db.Receipts.Where(x => x.ResidentId == r.Id).Sum(x => (decimal?)x.Amount) ?? 0m) - (db.Payments.Where(p => p.Invoice!.ResidentId == r.Id && p.ReceiptId != null).Sum(p => (decimal?)p.Amount) ?? 0m)
                - (db.Refunds.Where(x => x.ResidentId == r.Id && x.Source == "Advance" && !ReceiptService.DeadRefunds.Contains(x.Status)).Sum(x => (decimal?)x.Amount) ?? 0m)
        });
        rows = query.Status switch { "Due" => rows.Where(r => r.Due > 0), "Advance" => rows.Where(r => r.Advance > 0), "Checked out" => rows.Where(r => r.Status == "Checked out"), "Active" => rows.Where(r => r.Status == "Active"), _ => rows };
        rows = query.Sort switch
        {
            "due" => rows.By(r => r.Due, query.Descending).ThenBy(r => r.Id), "advance" => rows.By(r => r.Advance, query.Descending).ThenBy(r => r.Id), "deposit" => rows.By(r => r.Deposit, query.Descending).ThenBy(r => r.Id),
            "room" => rows.By(r => r.Room, query.Descending).ThenBy(r => r.Id), _ => rows.By(r => r.Name, query.Descending).ThenBy(r => r.Id)
        };
        return await rows.ToResult(query, "resident-accounts", cancellationToken);
    }
}

public sealed record ResidentAccount(int Id, string Name, string Phone, string Status, string Property, string Room, int? Bed, decimal Rent, string RentPlan, DateOnly JoinedOn, DateOnly? CheckoutDate, decimal? DepositAgreed, decimal Due, decimal Advance, decimal Overdue, List<DueInvoice> Unpaid,
    decimal Opening, List<LedgerEntry> Entries, decimal Closing, decimal DepositOpening, List<LedgerEntry> DepositEntries, decimal DepositClosing);
public sealed class AccountRow
{
    public int Id { get; init; }
    public string Name { get; init; } = "";
    public string Property { get; init; } = "";
    public string Room { get; init; } = "";
    public int? Bed { get; init; }
    public string Status { get; init; } = "";
    public string RentPlan { get; init; } = "";
    public decimal Rent { get; init; }
    public decimal Due { get; init; }
    public decimal Advance { get; init; }
    public decimal Deposit { get; init; }
}
