using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using NestStay.Api.Common;
using NestStay.Api.Files;

namespace NestStay.Api.Modules.Operations;

// Any staff role may call these. The service then checks the module against that role's permissions.
[ApiController, Route("api"), Authorize(Roles = Access.Staff)]
public sealed class RecordsController(RecordService records) : ControllerBase
{
    [HttpGet("catalog")] public IActionResult Catalog() => Ok(records.Catalog());

    [HttpGet("records/{module}")]
    public Task<IActionResult> List(string module, [FromQuery] ListQuery query, CancellationToken cancellationToken) => records.List(module, query, cancellationToken);

    [HttpPost("records/{module}"), Transactional("Create")]
    public async Task<IActionResult> Create(string module, RecordRequest input) => StatusCode(StatusCodes.Status201Created, await records.Save(module, input, null));

    [HttpPut("records/{module}/{id:int}"), Transactional("Edit")]
    public async Task<IActionResult> Update(string module, int id, RecordRequest input) => Ok(await records.Save(module, input, id));

    [HttpPatch("records/{module}/{id:int}"), HttpPatch("admin/records/{module}/{id:int}"), Transactional("Status")]
    public async Task<IActionResult> SetStatus(string module, int id, RecordUpdate input) => Ok(await records.SetStatus(module, id, input));

    [Authorize(Roles = Access.Management), HttpGet("admin/records/{module}/{id:int}")]
    public async Task<IActionResult> Get(string module, int id) => Ok(await records.Get(module, id));

    [Authorize(Roles = Access.Management), HttpDelete("admin/records/{module}/{id:int}"), Transactional("Archive")]
    public async Task<IActionResult> Archive(string module, int id) { await records.Archive(module, id); return NoContent(); }
}

[ApiController, Route("api/maintenance/{id:int}"), Authorize(Roles = Access.Staff)]
public sealed class MaintenanceController(MaintenanceService maintenance) : ControllerBase
{
    [HttpGet] public async Task<IActionResult> Detail(int id) => Ok(await maintenance.Detail(id));
    [HttpGet("assignees")] public async Task<IActionResult> Assignees(int id) => Ok(await maintenance.Assignees(id));

    [HttpPost("assign"), Transactional("Assign", "complaints")]
    public async Task<IActionResult> Assign(int id, AssignRequest input) => Ok(await maintenance.Assign(id, input.UserId));

    [HttpPost("notes"), Transactional("Add note", "complaints")]
    public async Task<IActionResult> Note(int id, MaintenanceNote input) => Ok(await maintenance.Note(id, input));

    [HttpGet("photos")] public async Task<IActionResult> Photos(int id) => Ok(await maintenance.ListPhotos(id, null));

    [HttpPost("photos"), RequestSizeLimit(MaintenanceService.MaxPhotoBytes + 64 * 1024)]
    public async Task<IActionResult> AddPhoto(int id, IFormFile? file, [FromQuery] string? stage, CancellationToken cancellationToken) => StatusCode(StatusCodes.Status201Created, await maintenance.AddPhoto(id, null, file, cancellationToken, stage));

    [HttpGet("photos/{photoId:int}")]
    public async Task<IActionResult> Photo(int id, int photoId, CancellationToken cancellationToken)
    {
        var (content, type, name) = await maintenance.ReadPhoto(id, photoId, null, cancellationToken);
        return FileRules.Private(Response, content, type, name);
    }

    [HttpGet("attachment")]
    public async Task<IActionResult> Embedded(int id)
    {
        var (content, type, name) = await maintenance.ReadEmbedded(id, null);
        return FileRules.Private(Response, content, type, name);
    }
}
public sealed record AssignRequest(int UserId);

[ApiController, Route("api/public"), AllowAnonymous, EnableRateLimiting("public")]
public sealed class PublicController(PublicService site) : ControllerBase
{
    [HttpGet("properties/{slug}")] public async Task<IActionResult> Property(string slug) => Ok(await site.Listing(slug));
    [HttpPost("properties/{slug}/enquiries")] public async Task<IActionResult> Enquiry(string slug, PublicEnquiry input) => Accepted(await site.Enquire(slug, input, HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown"));
}
public sealed record PublicEnquiry([Required, MaxLength(100)] string Name, [Required, MaxLength(30)] string Phone, [EmailAddress, MaxLength(256)] string? Email, int PropertyId,
    [MaxLength(40)] string? Sharing, DateOnly? ExpectedJoiningDate, [MaxLength(200)] string? Website = null, int Seconds = 0);
