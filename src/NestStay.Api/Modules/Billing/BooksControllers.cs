using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NestStay.Api.Common;
using NestStay.Api.Files;

namespace NestStay.Api.Modules.Billing;

[ApiController, Route("api/cashbook"), Authorize(Roles = Access.Finance)]
public sealed class CashbookController(BookService books, FinanceFiles files) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get([FromQuery] ListQuery query, [FromQuery] string? method, CancellationToken cancellationToken)
    {
        var (from, to, opening, rows) = await books.Cashbook(query, method, cancellationToken);
        decimal received = rows.Where(r => r.Amount > 0).Sum(r => r.Amount), paid = -rows.Where(r => r.Amount < 0).Sum(r => r.Amount), balance = opening;
        var lines = rows.Select(r => (Row: r, Balance: balance += r.Amount)).ToList();
        if (query.Format is { Length: > 0 } format)
            return Tabular.File(Response, new("Cashbook", $"{from:dd MMM yyyy} to {to:dd MMM yyyy}{(string.IsNullOrEmpty(method) ? "" : ", " + method)}", [new("date", "Date", "date"), new("kind", "Entry"), new("details", "Details"), new("property", "Property"), new("method", "Method"), new("in", "Money in", "money"), new("out", "Money out", "money"), new("balance", "Balance", "money")],
                [[from, "Opening balance", "", "", "", null, null, opening], .. lines.Select(l => new object?[] { l.Row.Date, l.Row.Kind, l.Row.Details, l.Row.Property, l.Row.Method, l.Row.Amount > 0 ? l.Row.Amount : null, l.Row.Amount < 0 ? -l.Row.Amount : null, l.Balance })], ["Total", "", "", "", "", received, paid, balance]), format, $"NestStay-cashbook-{from:yyyy-MM-dd}");
        var (page, size) = (Math.Max(1, query.Page ?? 1), Math.Clamp(query.PageSize ?? 50, 1, 100));
        return Ok(new { from, to, opening, received, paid, closing = balance, page, pageSize = size, total = lines.Count, items = lines.Skip((page - 1) * size).Take(size).Select(l => new { l.Row.Id, l.Row.Date, l.Row.Kind, l.Row.Details, l.Row.Property, l.Row.Method, l.Row.Amount, l.Balance }) });
    }

    [HttpGet("recurring")] public async Task<IActionResult> Recurring([FromQuery] int? propertyId) => Ok(await books.Recurring(propertyId));
    [HttpPost("recurring"), Transactional("Create", "recurring expenses")] public async Task<IActionResult> AddRecurring(RecurringRequest input) => StatusCode(StatusCodes.Status201Created, await books.AddRecurring(input));
    [HttpPost("recurring/{id:int}/end"), Transactional("End", "recurring expenses")] public async Task<IActionResult> EndRecurring(int id) { await books.EndRecurring(id); return NoContent(); }

    [HttpPost("entries/{id:int}/files"), Transactional("Add file", "expenses"), RequestSizeLimit(FinanceFiles.MaxBytes + 1024 * 1024)]
    public async Task<IActionResult> AddFile(int id, IFormFile? file, CancellationToken cancellationToken) => StatusCode(StatusCodes.Status201Created, await files.Add(FinanceFiles.Expense, id, file, cancellationToken));
    [HttpGet("entries/{id:int}/files")] public async Task<IActionResult> Files(int id, CancellationToken cancellationToken) => Ok(await files.List(FinanceFiles.Expense, id, cancellationToken));
    [HttpGet("entries/{id:int}/files/{fileId:int}")]
    public async Task<IActionResult> File(int id, int fileId, CancellationToken cancellationToken)
    {
        var (content, type, name) = await files.Read(FinanceFiles.Expense, id, fileId, cancellationToken);
        return FileRules.Private(Response, content, type, name);
    }
}

[ApiController, Route("api/reconciliation"), Authorize(Roles = Access.Finance)]
public sealed class ReconciliationController(ReconciliationService reconciliation) : ControllerBase
{
    [HttpGet] public async Task<IActionResult> Overview([FromQuery] ListQuery query) => Ok(await reconciliation.Overview(query));
    [HttpGet("lines")] public Task<IActionResult> Lines([FromQuery] ListQuery query, CancellationToken cancellationToken) => reconciliation.Lines(query).ToResult(query, "statement-lines", cancellationToken);
    [HttpGet("lines/{id:int}/suggestions")] public async Task<IActionResult> Suggestions(int id) => Ok(await reconciliation.Suggestions(id));
    [HttpPost("lines/{id:int}/match"), Transactional("Match", "statement lines")] public async Task<IActionResult> Match(int id, StatementMatch input) { await reconciliation.Match(id, input.ReceiptId); return NoContent(); }
    [HttpPost("lines/{id:int}/record"), Transactional("Record payment", "statement lines")] public async Task<IActionResult> Record(int id, StatementReceipt input) => Ok(await reconciliation.Record(id, input));
    [HttpPost("lines/{id:int}/ignore"), Transactional("Ignore", "statement lines")] public async Task<IActionResult> Ignore(int id, ReasonInput input) { await reconciliation.Ignore(id, input.Reason); return NoContent(); }
    [Authorize(Roles = Access.Owners), HttpPost("lines/{id:int}/reopen"), Transactional("Reopen", "statement lines")] public async Task<IActionResult> Reopen(int id) { await reconciliation.Reopen(id); return NoContent(); }
    [HttpPost("auto-match"), Transactional("Match automatically", "statement lines")] public async Task<IActionResult> AutoMatch() => Ok(new { matched = await reconciliation.AutoMatch() });
    [HttpPost("receipts"), Transactional("Mark as checked", "receipts")] public async Task<IActionResult> Confirm(ReceiptList input) { await reconciliation.Confirm(input); return NoContent(); }
}

[ApiController, Route("api/finance"), Authorize(Roles = Access.Finance)]
public sealed class FinanceController(FinanceReports reports) : ControllerBase
{
    [HttpGet("overview")] public async Task<IActionResult> Overview([FromQuery] ListQuery query, CancellationToken cancellationToken) => Ok(await reports.Overview(query, cancellationToken));
    [HttpGet("reports")] public IActionResult Reports() => Ok(FinanceReports.Catalog);

    [HttpGet("reports/{key}")]
    public async Task<IActionResult> Report(string key, [FromQuery] ListQuery query, [FromQuery] string? group, CancellationToken cancellationToken)
    {
        var data = await reports.Build(key, query, group, cancellationToken);
        if (query.Format is { Length: > 0 } format) return Tabular.File(Response, data, format, $"NestStay-{key}-{Clock.Today:yyyy-MM-dd}");
        var (page, size) = (Math.Max(1, query.Page ?? 1), Math.Clamp(query.PageSize ?? 25, 1, 100));
        return Ok(new { data.Title, data.Subtitle, data.Columns, rows = data.Rows.Skip((page - 1) * size).Take(size), data.Totals, page, pageSize = size, total = data.Rows.Count });
    }
}
