using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NestStay.Infrastructure;
namespace NestStay.Api;
[ApiController,Route("api/admin"),Authorize(Roles="Owner,Manager,SuperAdmin")]
public sealed class CrudController(NestStayDbContext db):ControllerBase {
 [Authorize(Roles="Owner,SuperAdmin"),HttpGet("audit")]
 public async Task<IActionResult> Audit(string? search,string? module,string? action,int page=1,int pageSize=25){
 page=Math.Clamp(page,1,100000);pageSize=Math.Clamp(pageSize,1,100);
 var q=from a in db.AuditEntries
 join u in db.Users on new {a.TenantId,Id=a.UserId} equals new {u.TenantId,Id=(int?)u.Id} into users
 from u in users.DefaultIfEmpty()
 select new {a.Id,a.UserId,User=u.Name??"System",a.Action,a.Entity,a.EntityId,a.CreatedAt,a.Details};
 if(!string.IsNullOrWhiteSpace(search))q=q.Where(a=>a.User.Contains(search)||a.Entity.Contains(search)||a.Action.Contains(search)||a.EntityId.ToString()==search);
 if(!string.IsNullOrWhiteSpace(module))q=q.Where(a=>a.Entity==module);
 if(!string.IsNullOrWhiteSpace(action))q=q.Where(a=>a.Action==action);
 return Ok(new{page,pageSize,total=await q.CountAsync(),items=await q.OrderByDescending(a=>a.Id).Skip((page-1)*pageSize).Take(pageSize).ToListAsync()});
 }
 [HttpGet("records/{module}/{id:int}")] public async Task<IActionResult> Record(string module,int id)=>await db.Records.SingleOrDefaultAsync(x=>x.Module==module&&x.Id==id) is {} r?Ok(r):NotFound();
 [HttpDelete("records/{module}/{id:int}")] public async Task<IActionResult> Archive(string module,int id){
 var x=await db.Records.SingleOrDefaultAsync(x=>x.Module==module&&x.Id==id);
 if(x==null)return NotFound();
 if(module=="expenses"||module=="electricity"&&x.Status!="Recorded"||x.Status=="Completed")return Conflict("Historical transaction retained");
 x.Status="Archived";await db.SaveChangesAsync();return NoContent();}
 [HttpPatch("properties/{id:int}")] public async Task<IActionResult> Property(int id,PropertyRequest r){
 var x=await db.Properties.SingleOrDefaultAsync(x=>x.Id==id&&!x.IsArchived);if(x==null)return NotFound();
 if(r.Gender is not ("Men" or "Women" or "Co-living")||r.Name.Length>120||r.Location.Length>300)return BadRequest();
 x.Name=r.Name.Trim();x.Location=r.Location.Trim();x.Gender=r.Gender;await db.SaveChangesAsync();return Ok(x);}
 [HttpPatch("rooms/{id:int}")] public async Task<IActionResult> Room(int id,RoomRequest r){
 var x=await db.Rooms.SingleOrDefaultAsync(x=>x.Id==id&&!x.IsArchived);if(x==null)return NotFound();
 if(r.PropertyId!=x.PropertyId||r.Capacity is <1 or >10||r.Floor is <0 or >100||!OperationsController.Money(r.Rent)||r.Number.Length>40||await db.Residents.AnyAsync(a=>a.RoomId==id&&a.Status=="Active"&&a.Bed>r.Capacity))return BadRequest("Check branch, capacity, price and occupied beds");
 x.Number=r.Number.Trim();x.IsAc=r.IsAc;x.Capacity=r.Capacity;x.Rent=r.Rent;x.Floor=r.Floor;await db.SaveChangesAsync();return Ok(x);}
 [HttpPatch("residents/{id:int}")] public async Task<IActionResult> Profile(int id,ProfileInput r){
 var x=await db.Residents.SingleOrDefaultAsync(x=>x.Id==id&&x.Status=="Active");if(x==null)return NotFound();
 x.Name=r.Name.Trim();x.Phone=r.Phone.Trim();x.Email=r.Email;x.Organization=r.Organization??"";x.EmergencyContact=r.EmergencyContact??"";await db.SaveChangesAsync();return Ok(x);}
 [HttpDelete("properties/{id:int}")] public async Task<IActionResult> CloseBranch(int id){
 var x=await db.Properties.SingleOrDefaultAsync(x=>x.Id==id);if(x==null)return NotFound();
 if(await db.Rooms.AnyAsync(r=>r.PropertyId==id&&!r.IsArchived))return Conflict("Archive rooms first");
 x.IsArchived=true;await db.SaveChangesAsync();return NoContent();}
 [HttpDelete("rooms/{id:int}")] public async Task<IActionResult> CloseRoom(int id){
 var x=await db.Rooms.SingleOrDefaultAsync(x=>x.Id==id);if(x==null)return NotFound();
 if(await db.Residents.AnyAsync(r=>r.RoomId==id&&r.Status=="Active"))return Conflict("Room occupied");
 x.IsArchived=true;await db.SaveChangesAsync();return NoContent();}
}
public record ProfileInput(string Name,string Phone,string? Email,string? Organization,string? EmergencyContact);
