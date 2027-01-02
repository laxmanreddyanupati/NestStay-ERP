using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NestStay.Api.Common;
using NestStay.Api.Files;

namespace NestStay.Api.Modules.Properties;

[ApiController, Route("api")]
public sealed class PropertiesController(PropertyService properties, PropertySetupService setup, BulkService bulk) : ControllerBase
{
    [Authorize(Roles = Access.Staff), HttpGet("properties")]
    public Task<IActionResult> List([FromQuery] ListQuery query, CancellationToken cancellationToken) => properties.List(query).ToResult(query, "properties", cancellationToken);

    [Authorize(Roles = Access.Owners), HttpPost("properties"), Transactional("Create", "properties")]
    public async Task<IActionResult> Create(PropertyRequest input)
    {
        var property = await properties.Create(input);
        return Created($"/api/properties/{property.Id}", property);
    }

    [Authorize(Roles = Access.Management), HttpPatch("admin/properties/{id:int}"), Transactional("Edit", "properties")]
    public async Task<IActionResult> Update(int id, PropertyRequest input) => Ok(await properties.Update(id, input));

    [Authorize(Roles = Access.Management), HttpDelete("admin/properties/{id:int}"), Transactional("Archive", "properties")]
    public async Task<IActionResult> Archive(int id) { await properties.Archive(id); return NoContent(); }

    [Authorize(Roles = Access.Management), HttpGet("properties/{id:int}")]
    public async Task<IActionResult> Get(int id) => Ok(await setup.Get(id));

    [Authorize(Roles = Access.Management), HttpPut("properties/{id:int}/profile"), Transactional("Edit profile", "properties")]
    public async Task<IActionResult> SaveProfile(int id, PropertyProfile input) => Ok(await setup.Save(id, input));

    [Authorize(Roles = Access.Management), HttpGet("properties/{id:int}/summary")]
    public async Task<IActionResult> Summary(int id) => Ok(await setup.Summary(id));

    [Authorize(Roles = Access.Management), HttpGet("properties/{id:int}/floors")]
    public async Task<IActionResult> Floors(int id, bool archived = false) => Ok(await setup.Floors(id, archived));

    [Authorize(Roles = Access.Owners), HttpPut("properties/{id:int}/floors/{level:int}"), Transactional("Save floor", "properties")]
    public async Task<IActionResult> SaveFloor(int id, int level, FloorInput input) { await setup.SaveFloor(id, level, input); return NoContent(); }

    [Authorize(Roles = Access.Owners), HttpDelete("properties/{id:int}/floors/{level:int}"), Transactional("Archive floor", "properties")]
    public async Task<IActionResult> ArchiveFloor(int id, int level) { await setup.ArchiveFloor(id, level); return NoContent(); }

    [Authorize(Roles = Access.Owners), HttpPost("properties/{id:int}/bulk/preview")]
    public async Task<IActionResult> PreviewBulk(int id, BulkRequest input) => Ok(await bulk.Preview(id, input));

    [Authorize(Roles = Access.Owners), HttpPost("properties/{id:int}/bulk"), Transactional("Bulk change", "properties")]
    public async Task<IActionResult> Bulk(int id, BulkRequest input) => Ok(await bulk.Apply(id, input));
}

[ApiController, Route("api")]
public sealed class RoomsController(RoomService rooms, BedBoardService board) : ControllerBase
{
    [Authorize(Roles = Access.Management), HttpGet("beds/board")]
    public async Task<IActionResult> Board([FromQuery] BoardQuery query, CancellationToken cancellationToken) => Ok(await board.Get(query, cancellationToken));

    [Authorize(Roles = Access.Owners), HttpPut("rooms/{id:int}/beds/{bed:int}/profile"), Transactional("Bed profile", "rooms")]
    public async Task<IActionResult> SetProfile(int id, int bed, BedProfileInput input) { await rooms.SetProfile(id, bed, input); return NoContent(); }

    [Authorize(Roles = Access.Management), HttpGet("rooms")]
    public Task<IActionResult> List([FromQuery] RoomQuery query, CancellationToken cancellationToken) => rooms.List(query).ToResult(query, "rooms", cancellationToken);

    [Authorize(Roles = Access.Owners), HttpPost("rooms"), Transactional("Create", "rooms")]
    public async Task<IActionResult> Create(RoomRequest input)
    {
        var room = await rooms.Create(input);
        return Created($"/api/rooms/{room.Id}", room);
    }

    [Authorize(Roles = Access.Owners), HttpPatch("admin/rooms/{id:int}"), Transactional("Edit", "rooms")]
    public async Task<IActionResult> Update(int id, RoomRequest input) => Ok(await rooms.Update(id, input));

    [Authorize(Roles = Access.Owners), HttpDelete("admin/rooms/{id:int}"), Transactional("Archive", "rooms")]
    public async Task<IActionResult> Archive(int id) { await rooms.Archive(id); return NoContent(); }

    [Authorize(Roles = Access.Management), HttpGet("rooms/{id:int}/free-beds")]
    public async Task<IActionResult> FreeBeds(int id) => Ok(await rooms.FreeBeds(id));

    [Authorize(Roles = Access.Management), HttpPut("rooms/{id:int}/beds/{bed:int}"), Transactional("Bed status", "rooms")]
    public async Task<IActionResult> SetBed(int id, int bed, BedChange change) { await rooms.SetBed(id, bed, change); return NoContent(); }

    [Authorize(Roles = Access.Management), HttpGet("rooms/{id:int}/history")]
    public async Task<IActionResult> History(int id) => Ok(await rooms.History(id));
}

[ApiController, Route("api/property-photos")]
public sealed class PropertyPhotosController(PhotoService photos) : ControllerBase
{
    [Authorize(Roles = Access.OwnersAndResident), HttpGet]
    public Task<IActionResult> List([FromQuery] ListQuery query, CancellationToken cancellationToken) => photos.List(query).ToResult(query, "photos", cancellationToken);

    [Authorize(Roles = Access.OwnersAndResident), HttpGet("{id:int}")]
    public async Task<IActionResult> Read(int id, CancellationToken cancellationToken) => FileRules.Private(Response, await photos.Read(id, cancellationToken), "image/jpeg", null);

    [Authorize(Roles = Access.Owners), RetryOnConflict, HttpPost, RequestSizeLimit(PhotoService.MaxBytes + 32 * 1024)]
    public async Task<IActionResult> Upload([FromForm] int propertyId, [FromForm] string kind, [FromForm] int? targetId, [FromForm] string? caption, IFormFile file, CancellationToken cancellationToken)
    {
        var id = await photos.Add(propertyId, kind, targetId, caption, file, cancellationToken);
        return Created($"/api/property-photos/{id}", new { id });
    }

    [Authorize(Roles = Access.Owners), HttpPut("{id:int}/public"), Transactional("Publish photo", "photos")]
    public async Task<IActionResult> SetPublic(int id, PhotoVisibility input) { await photos.SetPublic(id, input.IsPublic); return NoContent(); }

    [Authorize(Roles = Access.Owners), HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id) { await photos.Remove(id); return NoContent(); }
}
