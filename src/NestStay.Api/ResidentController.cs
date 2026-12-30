using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api;

[ApiController,Route("api/resident"),Authorize(Roles="Resident")]
public sealed class ResidentController(NestStayDbContext db,UserManager<AppUser> users):ControllerBase
{
 async Task<(AppUser User,Resident Resident)?> Linked(){
  var user=await users.GetUserAsync(User);
  if(user is null||user.ResidentId is null||user.MustChangePassword||user.LockoutEnd>DateTimeOffset.UtcNow)return null;
  var resident=await db.Residents.Include(x=>x.Room).ThenInclude(x=>x!.Property)
   .SingleOrDefaultAsync(x=>x.Id==user.ResidentId&&x.TenantId==user.TenantId&&x.Status=="Active");
  return resident is null?null:(user,resident);
 }
 [HttpGet("dashboard")] public async Task<IActionResult> Dashboard(){
  var link=await Linked();if(link is null)return NotFound();
  var (user,r)=link.Value;
  var invoices=await db.Invoices.Include(x=>x.Payments).Where(x=>x.ResidentId==r.Id).OrderByDescending(x=>x.Month).Select(x=>new{ x.Id,x.Month,x.DueDate,x.Amount,paid=x.Payments.Sum(p=>p.Amount),balance=x.Amount-x.Payments.Sum(p=>p.Amount),payments=x.Payments.OrderByDescending(p=>p.PaidOn).Select(p=>new{p.Id,p.Amount,p.Method,p.PaidOn,p.Reference})}).ToListAsync();
  var records=await db.Records.Where(x=>x.ResidentId==r.Id&&x.Module!="expenses").OrderByDescending(x=>x.CreatedAt).Select(x=>new{x.Id,x.Module,x.Status,x.RecordDate,x.DataJson}).ToListAsync();
  return Ok(new{profile=new{id=r.Id,r.Name,r.Email,r.Phone,r.Organization,r.JoinedOn,r.Status},room=new{id=r.RoomId,number=r.Room!.Number,property=r.Room.Property!.Name,location=r.Room.Property.Location,bed=r.Bed,rent=r.Rent},invoices,deposit=new{collected=r.Deposit,deductions=r.Damage,rentApplied=r.ApplyRent,refund=r.Refund,ledger=await db.Ledger.Where(x=>x.ResidentId==r.Id).OrderBy(x=>x.Id).Select(x=>new{x.Kind,x.Amount,x.CreatedAt}).ToListAsync()},electricity=records.Where(x=>x.Module=="electricity"),complaints=records.Where(x=>x.Module=="complaints"),laundry=records.Where(x=>x.Module=="laundry"),vacating=records.Where(x=>x.Module=="vacating"),visitors=records.Where(x=>x.Module=="visitors"),transfers=records.Where(x=>x.Module=="transfers"),announcements=await db.Records.Where(x=>x.TenantId==user.TenantId&&x.Module=="notices"&&x.Status=="Published"&&(x.PropertyId==null||x.PropertyId==r.Room!.PropertyId)).OrderByDescending(x=>x.RecordDate).Select(x=>new{x.Id,x.RecordDate,x.DataJson}).ToListAsync(),menu=await db.Records.Where(x=>x.TenantId==user.TenantId&&x.Module=="menu"&&x.Status=="Published"&&(x.PropertyId==null||x.PropertyId==r.Room!.PropertyId)).OrderBy(x=>x.RecordDate).Select(x=>new{x.Id,x.RecordDate,x.DataJson}).ToListAsync()});
 }
 [HttpGet("receipts/{id:int}")] public async Task<IActionResult> Receipt(int id){
  var link=await Linked();if(link is null)return NotFound();
  var p=await db.Payments.Include(x=>x.Invoice).SingleOrDefaultAsync(x=>x.Id==id&&x.Invoice!.ResidentId==link.Value.Resident.Id);return p is null?NotFound():Ok(new{id=p.Id,p.Amount,p.Method,p.PaidOn,p.Reference,invoice=p.Invoice!.Month,resident=link.Value.Resident.Name});
 }
 [HttpGet("transfer-rooms")] public async Task<IActionResult> TransferRooms(){var link=await Linked();if(link is null)return NotFound();return Ok(await db.Rooms.Include(x=>x.Property).Include(x=>x.Residents).Where(x=>!x.IsArchived&&x.TenantId==link.Value.Resident.TenantId).OrderBy(x=>x.Property!.Name).ThenBy(x=>x.Number).Select(x=>new{id=x.Id,property=x.Property!.Name,number=x.Number,rent=x.Rent,capacity=x.Capacity,available=x.Capacity-x.Residents.Count(a=>a.Status=="Active")-db.BedHolds.Count(h=>h.RoomId==x.Id)} ).ToListAsync());}
 [HttpPost("transfer-requests")] public async Task<IActionResult> SubmitTransfer(ResidentTransferRequest r){var link=await Linked();if(link is null)return NotFound();var resident=link.Value.Resident;if(!await db.Rooms.AnyAsync(x=>x.Id==r.RoomId&&x.TenantId==resident.TenantId&&!x.IsArchived&&r.Bed>0&&r.Bed<=x.Capacity))return BadRequest("Choose a valid room and bed.");if(await db.Unavailable(r.RoomId,r.Bed))return Conflict("That bed is unavailable.");var data=new Dictionary<string,string>{{"roomId",r.RoomId.ToString()},{"bed",r.Bed.ToString()},{"reason",r.Reason.Trim()}};var request=new OperationalRecord{TenantId=resident.TenantId,PropertyId=resident.Room!.PropertyId,ResidentId=resident.Id,Module="transfers",DataJson=JsonSerializer.Serialize(data),Status="Requested",RecordDate=DateOnly.FromDateTime(DateTime.UtcNow.AddMinutes(330))};db.Records.Add(request);await db.SaveChangesAsync();return Created($"/api/resident/transfer-requests/{request.Id}",new{id=request.Id,status=request.Status});}
 [HttpPost("requests/{module}")] public async Task<IActionResult> CreateRequest(string module,SelfServiceRequest r){
  var link=await Linked();if(link is null)return NotFound();
  if(module is not ("complaints" or "laundry" or "vacating" or "visitors"))return NotFound();
  var fields=module switch{"complaints"=>new[]{"subject","priority","details"},"laundry"=>new[]{"subject","date","details"},"vacating"=>new[]{"date","details"},_=>new[]{"name","phone","date"}};
  if(r.Data is null||fields.Any(k=>!r.Data.TryGetValue(k,out var v)||string.IsNullOrWhiteSpace(v)||v.Length>500)||r.Data.Keys.Any(k=>!fields.Contains(k)))return BadRequest("Complete all required fields.");
  if(r.Data.TryGetValue("date",out var date)&&(!DateOnly.TryParse(date,out var d)||d<DateOnly.FromDateTime(DateTime.UtcNow.AddMinutes(330))))return BadRequest("Choose a current or future date.");
  var initial=module switch{"complaints"=>"Open","laundry"=>"Requested","vacating"=>"Requested",_=>"Requested"};
  var record=new OperationalRecord{TenantId=link.Value.Resident.TenantId,PropertyId=link.Value.Resident.Room!.PropertyId,ResidentId=link.Value.Resident.Id,Module=module,DataJson=JsonSerializer.Serialize(r.Data),Status=initial,RecordDate=DateOnly.FromDateTime(DateTime.UtcNow.AddMinutes(330))};
  if(module=="visitors"){r.Data["resident"]=link.Value.Resident.Name;record.DataJson=JsonSerializer.Serialize(r.Data);}
  db.Records.Add(record);await db.SaveChangesAsync();return Created($"/api/resident/requests/{module}/{record.Id}",new{id=record.Id,module,status=record.Status});


 }
}
public sealed record SelfServiceRequest(Dictionary<string,string> Data);
public sealed record ResidentTransferRequest(int RoomId,int Bed,string Reason);
