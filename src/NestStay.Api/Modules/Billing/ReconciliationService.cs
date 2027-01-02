using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Billing;

// Compares what the bank says arrived with what was recorded. A match only links the two: it never changes an amount.
public sealed class ReconciliationService(NestStayDbContext db, ReceiptService receipts, ITenantContext tenant, AuditScope audit)
{
    const int DaysApart = 5;
    static string Plain(string text) => new(text.Where(char.IsAsciiLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

    async Task<StatementLine> Line(int id) => await db.StatementLines.SingleOrDefaultAsync(l => l.Id == id) ?? throw ApiException.NotFound("Statement line not found.");

    void Link(StatementLine line, Receipt receipt)
    {
        (line.Status, line.ReceiptId, line.UserId) = ("Matched", receipt.Id, tenant.UserId == 0 ? null : tenant.UserId);
        (receipt.ReconciledAt, receipt.ReconciledByUserId) = (DateTimeOffset.UtcNow, line.UserId);
    }

    // Links lines only when the reference, the amount and the time all agree and there is one candidate.
    public async Task<int> AutoMatch()
    {
        var lines = await db.StatementLines.Where(l => l.Status == "Unmatched").OrderBy(l => l.Id).Take(5000).ToListAsync();
        if (lines.Count == 0) return 0;
        var (from, to) = (lines.Min(l => l.PostedOn).AddDays(-DaysApart), lines.Max(l => l.PostedOn).AddDays(DaysApart));
        var open = (await db.Receipts.Where(r => r.Status == "Completed" && r.ReconciledAt == null && r.Method != "Cash" && r.Reference != "" && r.ReceivedOn >= from && r.ReceivedOn <= to && !db.StatementLines.Any(l => l.ReceiptId == r.Id)).ToListAsync()).Select(r => (Receipt: r, Key: Plain(r.Reference))).Where(r => r.Key.Length >= 6).ToLookup(r => r.Receipt.Amount);
        var (used, matched) = (new HashSet<int>(), 0);
        foreach (var line in lines)
        {
            var text = Plain(line.Reference + line.Description);
            var found = open[line.Amount].Where(r => !used.Contains(r.Receipt.Id) && Math.Abs(r.Receipt.ReceivedOn.DayNumber - line.PostedOn.DayNumber) <= DaysApart && text.Contains(r.Key)).ToList();
            if (found.Count != 1) continue;
            Link(line, found[0].Receipt);
            used.Add(found[0].Receipt.Id);
            matched++;
        }
        await db.SaveChangesAsync();
        audit.Details = $"{matched} matched";
        return matched;
    }

    public IQueryable<StatementRow> Lines(ListQuery query)
    {
        var source = db.StatementLines.AsNoTracking();
        if (query.Status is { Length: > 0 } status) source = source.Where(l => l.Status == status);
        if (query.From is { } from) source = source.Where(l => l.PostedOn >= from);
        if (query.To is { } to) source = source.Where(l => l.PostedOn <= to);
        if (query.Term is { } term) source = source.Where(l => l.Reference.ToLower().Contains(term) || l.Description.ToLower().Contains(term));
        // Someone limited to some properties does not see lines that belong to residents of the others.
        if (!StaffPermissions.IsOwner(tenant.Role)) source = source.Where(l => l.ReceiptId == null || db.Receipts.Any(r => r.Id == l.ReceiptId));
        return source.OrderByDescending(l => l.PostedOn).ThenByDescending(l => l.Id).Select(l => new StatementRow { Id = l.Id, PostedOn = l.PostedOn, Amount = l.Amount, Reference = l.Reference, Description = l.Description, Status = l.Status, ReceiptId = l.ReceiptId, Resident = db.Receipts.Where(r => r.Id == l.ReceiptId).Select(r => r.Resident!.Name).FirstOrDefault(), Note = l.Note });
    }

    // Recorded payments that could be this line, closest first.
    public async Task<object> Suggestions(int id)
    {
        var line = await Line(id);
        var (from, to) = (line.PostedOn.AddDays(-10), line.PostedOn.AddDays(10));
        var rows = await db.Receipts.AsNoTracking().Where(r => r.Status == "Completed" && r.Amount == line.Amount && r.ReceivedOn >= from && r.ReceivedOn <= to && r.ReconciledAt == null && !db.StatementLines.Any(l => l.ReceiptId == r.Id)).Select(r => new { r.Id, Resident = r.Resident!.Name, r.Amount, r.Method, r.ReceivedOn, r.Reference }).Take(50).ToListAsync();
        var text = Plain(line.Reference + line.Description);
        return rows.Select(r => new { r.Id, r.Resident, r.Amount, r.Method, r.ReceivedOn, Reference = r.Reference.StartsWith(ReceiptService.LegacyKeyPrefix) ? "" : r.Reference, sameReference = Plain(r.Reference) is { Length: >= 6 } key && text.Contains(key) }).OrderByDescending(r => r.sameReference).ThenBy(r => Math.Abs(r.ReceivedOn.DayNumber - line.PostedOn.DayNumber)).Take(10);
    }

    public async Task Match(int id, int receiptId)
    {
        var line = await Line(id);
        if (line.Status != "Unmatched") throw ApiException.Conflict($"This line is already {line.Status.ToLowerInvariant()}.");
        var receipt = await db.Receipts.SingleOrDefaultAsync(r => r.Id == receiptId && r.Status == "Completed") ?? throw ApiException.NotFound("Receipt not found.");
        if (receipt.Amount != line.Amount) throw ApiException.Invalid("The amounts are different. Correct the payment first.");
        if (await db.StatementLines.AnyAsync(l => l.ReceiptId == receiptId)) throw ApiException.Conflict("This receipt is already matched to another line.");
        Link(line, receipt);
        await db.SaveChangesAsync();
        audit.Details = $"Receipt {receiptId}, INR {line.Amount:0.00}";
    }

    // Money that reached the bank and was never recorded.
    public async Task<object> Record(int id, StatementReceipt input)
    {
        var line = await Line(id);
        if (line.Status != "Unmatched") throw ApiException.Conflict($"This line is already {line.Status.ToLowerInvariant()}.");
        var (receipt, _) = await receipts.Record(new ReceiptRequest(input.ResidentId, line.Amount, input.Method, line.PostedOn, line.Reference, "From the bank statement", AllowDuplicate: input.AllowDuplicate), $"statement:{id}");
        Link(line, await db.Receipts.SingleAsync(r => r.Id == receipt.Id));
        await db.SaveChangesAsync();
        return new { receipt.Id };
    }

    public async Task Ignore(int id, string reason)
    {
        var line = await Line(id);
        if (line.Status != "Unmatched") throw ApiException.Conflict($"This line is already {line.Status.ToLowerInvariant()}.");
        (line.Status, line.Note) = ("Ignored", reason.Trim());
        await db.SaveChangesAsync();
        audit.Details = RentRun.Short(reason.Trim(), 300);
    }

    // Undoes a wrong match or an ignored line. The receipt itself stays.
    public async Task Reopen(int id)
    {
        var line = await Line(id);
        if (line.Status == "Unmatched") throw ApiException.Conflict("This line is already open.");
        if (line.ReceiptId is { } receiptId && await db.Receipts.SingleOrDefaultAsync(r => r.Id == receiptId) is { } receipt) (receipt.ReconciledAt, receipt.ReconciledByUserId) = (null, null);
        audit.Details = $"{line.Status}{(line.ReceiptId == null ? "" : $", receipt {line.ReceiptId}")}";
        (line.Status, line.ReceiptId, line.Note) = ("Unmatched", null, "");
        await db.SaveChangesAsync();
    }

    // Cash that was counted, or a bank entry checked by eye.
    public async Task Confirm(ReceiptList input)
    {
        var ids = input.ReceiptIds.Distinct().ToList();
        if (ids.Count is 0 or > 500) throw ApiException.Invalid("Choose 1 to 500 receipts.");
        var rows = await db.Receipts.Where(r => ids.Contains(r.Id) && r.Status == "Completed" && r.ReconciledAt == null).ToListAsync();
        if (rows.Count != ids.Count) throw ApiException.Conflict("Some of these receipts were already checked or reversed. Refresh the list.");
        foreach (var row in rows) (row.ReconciledAt, row.ReconciledByUserId) = (DateTimeOffset.UtcNow, tenant.UserId);
        await db.SaveChangesAsync();
        audit.Details = $"{rows.Count} receipt(s), INR {rows.Sum(r => r.Amount):0.00}";
    }

    public async Task<object> Overview(ListQuery query)
    {
        var (from, to) = (query.From ?? Clock.Today.AddDays(-30), query.To ?? Clock.Today);
        if (from > to || to.DayNumber - from.DayNumber > 366) throw ApiException.Invalid("Choose a date range of up to one year.");
        var rows = await db.Receipts.AsNoTracking().Where(r => r.Status == "Completed" && r.ReceivedOn >= from && r.ReceivedOn <= to && (query.PropertyId == null || r.Resident!.Room!.PropertyId == query.PropertyId)).OrderByDescending(r => r.Id).Take(20000)
            .Select(r => new { r.Id, r.ResidentId, Resident = r.Resident!.Name, r.Amount, r.Method, r.ReceivedOn, r.Reference, Checked = r.ReconciledAt != null }).ToListAsync();
        // Likely the same payment entered twice: one reference used again, or the same person, amount, method and day.
        var byReference = rows.Where(r => r.Method != "Cash" && !r.Reference.StartsWith(ReceiptService.LegacyKeyPrefix) && Plain(r.Reference).Length >= 6).GroupBy(r => Plain(r.Reference)).Where(g => g.Count() > 1).Select(g => (Reason: "Same reference", Rows: g.ToList()));
        var byDay = rows.GroupBy(r => (r.ResidentId, r.Amount, r.ReceivedOn, r.Method)).Where(g => g.Count() > 1).Select(g => (Reason: "Same resident, amount and day", Rows: g.ToList()));
        var lines = await db.StatementLines.Where(l => l.PostedOn >= from && l.PostedOn <= to).GroupBy(l => l.Status).Select(g => new { g.Key, Count = g.Count(), Amount = g.Sum(l => l.Amount) }).ToListAsync();
        var (start, end) = (Clock.StartOf(from), Clock.StartOf(to.AddDays(1)));
        var problems = db.PaymentOrders.Where(o => (o.Status == "Failed" || o.Status == "Review") && o.CreatedAt >= start && o.CreatedAt < end && (query.PropertyId == null || o.Resident!.Room!.PropertyId == query.PropertyId));
        return new
        {
            from, to, received = rows.Sum(r => r.Amount), reconciled = rows.Where(r => r.Checked).Sum(r => r.Amount), waiting = new { count = rows.Count(r => !r.Checked), amount = rows.Where(r => !r.Checked).Sum(r => r.Amount) },
            byMethod = rows.GroupBy(r => r.Method).Select(g => new { method = g.Key, count = g.Count(), amount = g.Sum(r => r.Amount), reconciled = g.Where(r => r.Checked).Sum(r => r.Amount) }).OrderByDescending(g => g.amount),
            statement = lines.ToDictionary(l => l.Key.ToLowerInvariant(), l => new { l.Count, l.Amount }),
            duplicates = byReference.Concat(byDay).DistinctBy(g => string.Join(",", g.Rows.Select(r => r.Id).Order())).Take(50).Select(g => new { reason = g.Reason, receipts = g.Rows.Select(r => new { r.Id, r.Resident, r.Amount, r.Method, r.ReceivedOn, r.Reference }) }),
            failed = new { count = await problems.CountAsync(), amount = await problems.SumAsync(o => (decimal?)o.Amount) ?? 0m, review = await problems.CountAsync(o => o.Status == "Review") }
        };
    }
}

public sealed class StatementRow
{
    public int Id { get; init; }
    public DateOnly PostedOn { get; init; }
    public decimal Amount { get; init; }
    public string Reference { get; init; } = "";
    public string Description { get; init; } = "";
    public string Status { get; init; } = "";
    public int? ReceiptId { get; init; }
    public string? Resident { get; init; }
    public string Note { get; init; } = "";
}
public sealed record StatementReceipt(int ResidentId, [Required, MaxLength(20)] string Method, bool AllowDuplicate = false);
public sealed record StatementMatch(int ReceiptId);
public sealed record ReceiptList([Required] List<int> ReceiptIds);
