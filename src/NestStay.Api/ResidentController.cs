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
  return Ok(new{profile=new{id=r.Id,r.Name,r.Email,r.Phone,r.Organization,r.EmergencyContact,r.PhotoUrl,r.JoinedOn,r.Status},room=new{id=r.RoomId,number=r.Room!.Number,property=r.Room.Property!.Name,location=r.Room.Property.Location,r.Room.PropertyId,r.Room.Capacity,r.Room.IsAc,facilities=r.Room.Amenities.Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries),occupiedBeds=await db.Residents.Where(a=>a.RoomId==r.RoomId&&a.Status=="Active").Select(a=>a.Bed).ToListAsync(),bed=r.Bed,rent=r.Rent},invoices,deposit=new{collected=r.Deposit,deductions=r.Damage,rentApplied=r.ApplyRent,refund=r.Refund,ledger=await db.Ledger.Where(x=>x.ResidentId==r.Id).OrderBy(x=>x.Id).Select(x=>new{x.Kind,x.Amount,x.CreatedAt}).ToListAsync()},ratings=records.Where(x=>x.Module=="foodRatings"),amenities=await db.Records.Where(x=>x.TenantId==user.TenantId&&x.Module=="amenities"&&x.Status!="Inactive"&&(x.PropertyId==null||x.PropertyId==r.Room!.PropertyId)).Select(x=>new{x.Id,x.Status,x.DataJson}).ToListAsync(),housekeeping=records.Where(x=>x.Module=="housekeeping"),parcels=records.Where(x=>x.Module=="parcels"),electricity=records.Where(x=>x.Module=="electricity"),complaints=records.Where(x=>x.Module=="complaints"),laundry=records.Where(x=>x.Module=="laundry"),vacating=records.Where(x=>x.Module=="vacating"),visitors=records.Where(x=>x.Module=="visitors"),transfers=records.Where(x=>x.Module=="transfers"),announcements=await db.Records.Where(x=>x.TenantId==user.TenantId&&x.Module=="notices"&&x.Status=="Published"&&(x.PropertyId==null||x.PropertyId==r.Room!.PropertyId)).OrderByDescending(x=>x.RecordDate).Select(x=>new{x.Id,x.RecordDate,x.DataJson}).ToListAsync(),menu=await db.Records.Where(x=>x.TenantId==user.TenantId&&x.Module=="menu"&&x.Status=="Published"&&(x.PropertyId==null||x.PropertyId==r.Room!.PropertyId)).OrderBy(x=>x.RecordDate).Select(x=>new{x.Id,x.RecordDate,x.DataJson}).ToListAsync()});
 }
 [HttpPost("ratings")]
 public async Task<IActionResult> RateMeal(MealRating input){
  var link=await Linked();if(link is null)return NotFound();
  var r=link.Value.Resident;
  if(input.Stars is <1 or >5 || input.Meal is not ("breakfast" or "lunch" or "dinner"))return BadRequest("Choose a meal and 1 to 5 stars.");
  if(!await db.Records.AnyAsync(x=>x.Id==input.MenuId&&x.Module=="menu"&&x.Status=="Published"&&x.TenantId==r.TenantId&&(x.PropertyId==null||x.PropertyId==r.Room!.PropertyId)))return NotFound();
  var date=DateOnly.FromDateTime(DateTime.UtcNow.AddMinutes(330));
  var data=new Dictionary<string,string>{{"menuId",input.MenuId.ToString()},{"meal",input.Meal},{"rating",input.Stars.ToString()},{"date",date.ToString("yyyy-MM-dd")}};
  db.Records.Add(new OperationalRecord{TenantId=r.TenantId,ResidentId=r.Id,PropertyId=r.Room!.PropertyId,Module="foodRatings",Status="Submitted",RecordDate=date,DataJson=JsonSerializer.Serialize(data)});
  await db.SaveChangesAsync();return Ok(new{stars=input.Stars});
 }
 [HttpGet("receipts/{id:int}")] public async Task<IActionResult> Receipt(int id){
  var link=await Linked();if(link is null)return NotFound();
  var p=await db.Payments.Include(x=>x.Invoice).SingleOrDefaultAsync(x=>x.Id==id&&x.Invoice!.ResidentId==link.Value.Resident.Id);return p is null?NotFound():Ok(new{id=p.Id,p.Amount,p.Method,p.PaidOn,p.Reference,invoice=p.Invoice!.Month,resident=link.Value.Resident.Name});
 }
 [HttpGet("transfer-rooms")] public async Task<IActionResult> TransferRooms(){var link=await Linked();if(link is null)return NotFound();return Ok(await db.Rooms.Include(x=>x.Property).Include(x=>x.Residents).Where(x=>!x.IsArchived&&x.TenantId==link.Value.Resident.TenantId).OrderBy(x=>x.Property!.Name).ThenBy(x=>x.Number).Select(x=>new{id=x.Id,property=x.Property!.Name,number=x.Number,rent=x.Rent,capacity=x.Capacity,available=x.Capacity-x.Residents.Count(a=>a.Status=="Active")-db.BedHolds.Count(h=>h.RoomId==x.Id)} ).ToListAsync());}
 [HttpPost("transfer-requests")] public async Task<IActionResult> SubmitTransfer(ResidentTransferRequest r){var link=await Linked();if(link is null)return NotFound();var resident=link.Value.Resident;if(!await db.Rooms.AnyAsync(x=>x.Id==r.RoomId&&x.TenantId==resident.TenantId&&!x.IsArchived&&r.Bed>0&&r.Bed<=x.Capacity))return BadRequest("Choose a valid room and bed.");if(await db.Unavailable(r.RoomId,r.Bed))return Conflict("That bed is unavailable.");var data=new Dictionary<string,string>{{"roomId",r.RoomId.ToString()},{"bed",r.Bed.ToString()},{"reason",r.Reason.Trim()}};var request=new OperationalRecord{TenantId=resident.TenantId,PropertyId=resident.Room!.PropertyId,ResidentId=resident.Id,Module="transfers",DataJson=JsonSerializer.Serialize(data),Status="Requested",RecordDate=DateOnly.FromDateTime(DateTime.UtcNow.AddMinutes(330))};db.Records.Add(request);await db.SaveChangesAsync();return Created($"/api/resident/transfer-requests/{request.Id}",new{id=request.Id,status=request.Status});}
 [HttpPost("requests/{module}")] public async Task<IActionResult> CreateRequest(string module,SelfServiceRequest r){
  var link=await Linked();if(link is null)return NotFound();
  if(module is not ("complaints" or "laundry" or "housekeeping" or "vacating" or "visitors"))return NotFound();
  var fields=module switch{"complaints"=>new[]{"subject","priority","details"},"laundry" or "housekeeping"=>new[]{"subject","date","details"},"vacating"=>new[]{"date","details"},_=>new[]{"name","phone","date"}};
  if(r.Data is null||fields.Any(k=>!r.Data.TryGetValue(k,out var v)||string.IsNullOrWhiteSpace(v)||v.Length>500)||r.Data.Keys.Any(k=>!fields.Contains(k) && !(module=="complaints" && k is "category" or "attachment" or "attachmentType" or "attachmentName")))return BadRequest("Complete all required fields.");
  if(r.Data.TryGetValue("date",out var date)&&(!DateOnly.TryParse(date,out var d)||d<DateOnly.FromDateTime(DateTime.UtcNow.AddMinutes(330))))return BadRequest("Choose a current or future date.");
  if(module=="complaints"){
   if(r.Data.GetValueOrDefault("category")?.Length>100 || r.Data.GetValueOrDefault("attachmentName")?.Length>240)return BadRequest("Invalid complaint details.");
   if(r.Data.Keys.Any(k=>k.StartsWith("attachment"))){
    if(!r.Data.TryGetValue("attachment",out var encoded)||encoded.Length>1398104||!r.Data.TryGetValue("attachmentType",out var type)||string.IsNullOrWhiteSpace(r.Data.GetValueOrDefault("attachmentName")))return BadRequest("Choose a JPG, PNG or PDF up to 1 MB.");
    byte[] bytes;try{bytes=Convert.FromBase64String(encoded);}catch(FormatException){return BadRequest("Invalid attachment.");}
    if(bytes.Length>1048576||!ResidentDocumentsController.ValidSignature(type,bytes))return BadRequest("Invalid attachment format or size.");
   }
  }
  if(module=="housekeeping"){r.Data["room"]=link.Value.Resident.Room!.Number;r.Data["assignee"]="Unassigned";}
  var initial=module switch{"complaints"=>"Open","housekeeping"=>"Scheduled","laundry"=>"Requested","vacating"=>"Requested",_=>"Requested"};
  var record=new OperationalRecord{TenantId=link.Value.Resident.TenantId,PropertyId=link.Value.Resident.Room!.PropertyId,ResidentId=link.Value.Resident.Id,Module=module,DataJson=JsonSerializer.Serialize(r.Data),Status=initial,RecordDate=DateOnly.FromDateTime(DateTime.UtcNow.AddMinutes(330))};
  if(module=="visitors"){r.Data["resident"]=link.Value.Resident.Name;record.DataJson=JsonSerializer.Serialize(r.Data);}
  db.Records.Add(record);await db.SaveChangesAsync();return Created($"/api/resident/requests/{module}/{record.Id}",new{id=record.Id,module,status=record.Status});


 }
}
public sealed record SelfServiceRequest(Dictionary<string,string> Data);
public sealed record ResidentTransferRequest(int RoomId,int Bed,string Reason);

public sealed record MealRating(int MenuId,string Meal,int Stars);
