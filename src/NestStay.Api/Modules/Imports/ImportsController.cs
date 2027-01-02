using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NestStay.Api.Common;

namespace NestStay.Api.Modules.Imports;

[ApiController, Route("api/imports"), Authorize(Roles = Access.Owners)]
public sealed class ImportsController(ImportService imports) : ControllerBase
{
    [HttpGet] public async Task<IActionResult> History([FromQuery] ListQuery query, CancellationToken cancellationToken) { query.Page ??= 1; return await imports.History(query).ToResult(query, "imports", cancellationToken); }
    [HttpGet("kinds")] public IActionResult Kinds() => Ok(ImportService.Kinds.Select(k => new { k.Key, k.Title, k.Help, fields = k.Fields.Select(f => new { f.Key, f.Label, f.Required, f.Sample }) }));
    [HttpGet("{id:int}")] public async Task<IActionResult> Get(int id) => Ok(await imports.Preview(id));
    [HttpGet("{id:int}/errors")] public async Task<IActionResult> Errors(int id) => await imports.Errors(id);

    [HttpGet("templates/{kind}")]
    public IActionResult Template(string kind, string? format)
    {
        var spec = ImportService.Kind(kind);
        return format == "csv" ? Csv.File($"neststay-{kind}", spec.Fields.Select(f => f.Label), [spec.Fields.Select(f => (object?)f.Sample)])
            : File(SheetReader.Template(spec.Title, spec.Fields), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"neststay-{kind}.xlsx");
    }

    [HttpPost, RequestSizeLimit(ImportService.MaxBytes + 64 * 1024), Transactional("Upload", "imports")]
    public async Task<IActionResult> Upload([FromForm] string? kind, IFormFile? file, CancellationToken cancellationToken) => StatusCode(StatusCodes.Status201Created, await imports.Upload(kind ?? "", file, cancellationToken));

    [HttpPut("{id:int}/mapping"), Transactional("Match columns", "imports")] public async Task<IActionResult> Map(int id, Dictionary<string, string> mapping) => Ok(await imports.Map(id, mapping));
    [HttpPost("{id:int}/confirm"), Transactional("Import", "imports")] public async Task<IActionResult> Confirm(int id, ImportConfirmation input) => Ok(await imports.Confirm(id, input));
    [HttpPost("{id:int}/discard"), Transactional("Discard", "imports")] public async Task<IActionResult> Discard(int id) { await imports.Discard(id); return NoContent(); }
}
