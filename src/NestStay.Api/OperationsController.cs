using System.Net.Http.Json; using System.Security.Cryptography; using System.Text.Json; using Microsoft.AspNetCore.Authorization; using Microsoft.AspNetCore.Mvc; using Microsoft.EntityFrameworkCore; using NestStay.Domain; using NestStay.Infrastructure;
namespace NestStay.Api;
[ApiController,Route("api"),Authorize(Roles=StaffPermissions.ManagementRoles)]
public sealed class OperationsController(NestStayDbContext db,Microsoft.AspNetCore.Identity.UserManager<AppUser> users,IHttpClientFactory clients,IConfiguration config,ILogger<OperationsController> logger):ControllerBase
{
 [HttpGet("properties")]
 public async Task<IActionResult> Properties()
 {
     var role=User.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value??User.FindFirst("role")?.Value??"";
     var uid=int.TryParse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value,out var id)?id:0;
     var tenantId=int.TryParse(User.FindFirst("tenant_id")?.Value,out var tenant)?tenant:0;
     var query=db.Properties.IgnoreQueryFilters().Where(p=>p.TenantId==tenantId);
     if(StaffPermissions.IsStaff(role))
         query=query.Where(p=>db.PropertyMemberships.IgnoreQueryFilters().Any(m=>m.TenantId==tenantId&&m.UserId==uid&&m.PropertyId==p.Id));
     var properties=await query.Where(p=>!p.IsArchived).Include(p=>p.Rooms.Where(r=>!r.IsArchived))
         .OrderBy(p=>p.Name).ToListAsync();
     return Ok(properties);
 }
 [HttpPost("properties")] public async Task<IActionResult> AddProperty(PropertyRequest r){if(r.Gender is not ("Men" or "Women" or "Co-living")||r.Name.Length>120||r.Location.Length>300||string.IsNullOrWhiteSpace(r.Name)||string.IsNullOrWhiteSpace(r.Location))return BadRequest("Name and location are required");var p=new Property{Name=r.Name.Trim(),Location=r.Location.Trim(),Gender=r.Gender};db.Properties.Add(p);await db.SaveChangesAsync();return Created($"/api/properties/{p.Id}",p);}
 [HttpGet("rooms")] public async Task<IActionResult> Rooms()=>Ok(await db.Rooms.Include(x=>x.Property).Include(x=>x.Residents).OrderBy(x=>x.Property!.Name).ThenBy(x=>x.Number).Select(x=>new{ x.Id,x.IsArchived,x.PropertyId,property=x.Property!.Name,x.Number,x.Floor,x.Capacity,x.Rent,x.IsAc,occupied=x.Residents.Count(r=>r.Status=="Active"),available=x.Capacity-x.Residents.Count(r=>r.Status=="Active")-db.BedHolds.Count(h=>h.RoomId==x.Id)}).ToListAsync());
 [Authorize(Roles="Owner,SuperAdmin"), HttpPost("rooms")]
 public async Task<IActionResult> AddRoom(RoomRequest r)
 {
     if (!r.IsValid) return BadRequest("Check the room number, floor, layout, capacity, photos and rent.");
     if (!await db.Properties.AnyAsync(x => !x.IsArchived && x.Id == r.PropertyId)) return NotFound("Property not found");
     if (await db.Rooms.AnyAsync(x => x.PropertyId == r.PropertyId && x.Number == r.Number.Trim()))
         return Conflict("Room already exists");
     var room = new Room { PropertyId = r.PropertyId };
     r.Apply(room);
     db.Rooms.Add(room);
     await db.SaveChangesAsync();
     return Created($"/api/rooms/{room.Id}", room);
 }
 [HttpGet("residents")] public async Task<IActionResult> Residents()=>Ok(await db.Residents.Include(x=>x.Room).ThenInclude(x=>x!.Property).Include(x=>x.User).OrderBy(x=>x.Name).Select(x=>new{x.Id,x.Name,x.Phone,x.Email,x.Organization,x.EmergencyContact,x.ApplyRent,x.Damage,x.Refund,x.CheckoutDate,x.JoinedOn,x.Rent,x.Deposit,x.Status,x.RoomId,x.Bed,room=x.Room!.Number,property=x.Room.Property!.Name,portalEnabled=x.User!=null&&(x.User.LockoutEnd==null||x.User.LockoutEnd<DateTimeOffset.UtcNow)}).ToListAsync());
 [Authorize(Roles="Owner,SuperAdmin"),HttpPost("residents/{id:int}/portal")]
 public async Task<IActionResult> SetPortal(int id,PortalAccess r,CancellationToken cancellationToken)
 {
     var resident=await db.Residents.Include(x=>x.User).SingleOrDefaultAsync(x=>x.Id==id,cancellationToken);
     if(resident is null||resident.Status!="Active")return NotFound();
     if(resident.User is not null&&!r.Enabled)
     {
         var session=await users.SetAuthenticationTokenAsync(resident.User,"NestStay","SessionVersion",Guid.NewGuid().ToString("N"));
         if(!session.Succeeded)return Conflict("Could not revoke resident access.");
         resident.User.LockoutEnabled=true;
         resident.User.LockoutEnd=DateTimeOffset.MaxValue;
         await db.RefreshTokens.Where(t=>t.UserId==resident.User.Id&&t.RevokedAt==null)
             .ExecuteUpdateAsync(set=>set.SetProperty(t=>t.RevokedAt,DateTimeOffset.UtcNow),cancellationToken);
         await db.SaveChangesAsync(cancellationToken);
         return NoContent();
     }
     if(!r.Enabled)return NoContent();
     if(string.IsNullOrWhiteSpace(resident.Email))return BadRequest("Add an email address to the resident before sending login details.");
     if(!MailIsConfigured())return StatusCode(503,"Resident login email is not configured. Contact your NestStay administrator.");

     var temporaryPassword=GenerateTemporaryPassword();
     if(resident.User is not null)
     {
         var session=await users.SetAuthenticationTokenAsync(resident.User,"NestStay","SessionVersion",Guid.NewGuid().ToString("N"));
         if(!session.Succeeded)return Conflict("Could not refresh resident access.");
         var token=await users.GeneratePasswordResetTokenAsync(resident.User);
         var reset=await users.ResetPasswordAsync(resident.User,token,temporaryPassword);
         if(!reset.Succeeded)return BadRequest(string.Join("; ",reset.Errors.Select(e=>e.Description)));
         resident.User.Email=resident.Email;
         resident.User.UserName=resident.Email;
         resident.User.LockoutEnd=null;
         resident.User.LockoutEnabled=false;
         resident.User.MustChangePassword=true;
         var updated=await users.UpdateAsync(resident.User);
         if(!updated.Succeeded)return Conflict("Could not update resident access.");
         await db.RefreshTokens.Where(t=>t.UserId==resident.User.Id&&t.RevokedAt==null)
             .ExecuteUpdateAsync(set=>set.SetProperty(t=>t.RevokedAt,DateTimeOffset.UtcNow),cancellationToken);
     }
     else
     {
         var account=new AppUser
         {
             UserName=resident.Email,Email=resident.Email,Name=resident.Name,PhoneNumber=resident.Phone,
             Role="Resident",TenantId=resident.TenantId,ResidentId=resident.Id,
             EmailConfirmed=true,MustChangePassword=true
         };
         var created=await users.CreateAsync(account,temporaryPassword);
         if(!created.Succeeded)return Conflict(string.Join("; ",created.Errors.Select(e=>e.Description)));
     }

     if(!await SendResidentLoginEmail(resident,temporaryPassword,cancellationToken))
         return StatusCode(503,"Could not deliver resident login email. No login changes were saved; retry after checking mail settings.");
     return Ok(new{enabled=true,emailSent=true});
 }
 [HttpPost("residents")]
 public async Task<IActionResult> Admit(AdmissionRequest r,CancellationToken cancellationToken)
 {
     if(r.PortalEnabled&&!User.IsInRole("Owner")&&!User.IsInRole("SuperAdmin"))return Forbid();
     if(r.PortalEnabled&&string.IsNullOrWhiteSpace(r.Email))
         return BadRequest("Add a resident email address before enabling login.");
     if(r.PortalEnabled&&!MailIsConfigured())
         return StatusCode(503,"Resident login email is not configured. Contact your NestStay administrator.");
     var room = await db.Rooms.SingleOrDefaultAsync(x => !x.IsArchived && x.Id == r.RoomId);
     if (room == null || r.Bed < 1 || r.Bed > room.Capacity) return BadRequest("Invalid room or bed");
     if (await db.Unavailable(r.RoomId, r.Bed)) return Conflict("Bed is occupied or unavailable.");
     if (r.JoinedOn == default || r.JoinedOn > Today || r.ExpectedVacating < Today)
         return BadRequest("Check joining and departure dates.");
     if (!Money(r.Deposit) || !Money(r.Rent ?? 0) || string.IsNullOrWhiteSpace(r.Name) ||
         string.IsNullOrWhiteSpace(r.Phone) || r.PhotoUrl != null && !BedInventory.ValidPhoto(r.PhotoUrl))
         return BadRequest("Check resident details, photo URL and amounts.");
     var temporaryPassword=r.PortalEnabled?GenerateTemporaryPassword():null;
     var resident = new Resident
     {
         Name = r.Name.Trim(), Phone = r.Phone.Trim(), Email = r.Email, RoomId = r.RoomId, Bed = r.Bed,
         JoinedOn = r.JoinedOn, Rent = r.Rent ?? room.Rent, Deposit = r.Deposit, Status = "Active",
         Organization = r.Organization ?? "", EmergencyContact = r.EmergencyContact ?? "",
         PhotoUrl = r.PhotoUrl, ExpectedVacating = r.ExpectedVacating
     };
     db.Residents.Add(resident);
     await db.SaveChangesAsync(cancellationToken);
     if (r.PortalEnabled)
     {
         var account = new AppUser
         {
             UserName = r.Email, Email = r.Email, Name = resident.Name, PhoneNumber = resident.Phone,
             Role = "Resident", TenantId = resident.TenantId, ResidentId = resident.Id,
             EmailConfirmed = true, MustChangePassword = true
         };
         var created = await users.CreateAsync(account, temporaryPassword!);
         if (!created.Succeeded) return Conflict(string.Join("; ", created.Errors.Select(x => x.Description)));
     }
     db.RecordBed(resident, "Admitted");
     db.Invoices.Add(new Invoice
     {
         ResidentId = resident.Id, Month = r.JoinedOn.ToString("yyyy-MM"), DueDate = r.JoinedOn, Amount = resident.Rent
     });
     Entry(resident.Id, "Collection", resident.Deposit);
     await db.SaveChangesAsync(cancellationToken);
     if(r.PortalEnabled&&!await SendResidentLoginEmail(resident,temporaryPassword!,cancellationToken))
         return StatusCode(503,"Could not deliver resident login email. The admission was not saved; retry after checking mail settings.");
     return Created($"/api/residents/{resident.Id}", new { id = resident.Id, portalEnabled = r.PortalEnabled, emailSent = r.PortalEnabled });
 }

 private bool MailIsConfigured() =>
     !string.IsNullOrWhiteSpace(config["Mail:ApiKey"]) &&
     !string.IsNullOrWhiteSpace(config["Mail:From"]) &&
     !string.IsNullOrWhiteSpace(config["Cors:AllowedOrigin"]);

 private async Task<bool> SendResidentLoginEmail(Resident resident,string temporaryPassword,CancellationToken cancellationToken)
 {
     var origin=config["Cors:AllowedOrigin"]!.Split(';',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)[0].TrimEnd('/');
     using var message=new HttpRequestMessage(HttpMethod.Post,"https://api.resend.com/emails");
     message.Headers.Authorization=new("Bearer",config["Mail:ApiKey"]);
     message.Content=JsonContent.Create(new
     {
         from=config["Mail:From"],
         to=new[]{resident.Email},
         subject="Your NestStay resident login",
         text=$"Hello {resident.Name},\n\nYour resident portal login is ready.\n\nSign in: {origin}\nEmail: {resident.Email}\nTemporary password: {temporaryPassword}\n\nYou will be asked to choose a new password after your first sign-in. Do not share this email."
     });
     try
     {
         using var response=await clients.CreateClient("mail").SendAsync(message,cancellationToken);
         if(response.IsSuccessStatusCode)return true;
         logger.LogError("Resident login email delivery failed with status {Status}",response.StatusCode);
         return false;
     }
     catch(HttpRequestException ex)
     {
         logger.LogError(ex,"Resident login email service unavailable");
         return false;
     }
     catch(TaskCanceledException ex) when(!cancellationToken.IsCancellationRequested)
     {
         logger.LogError(ex,"Resident login email service timed out");
         return false;
     }
 }

 private static string GenerateTemporaryPassword()
 {
     const string upper="ABCDEFGHJKLMNPQRSTUVWXYZ";
     const string lower="abcdefghijkmnopqrstuvwxyz";
     const string digits="23456789";
     const string symbols="!@#$%*-_+";
     const string all=upper+lower+digits+symbols;
     var password=new char[20];
     password[0]=upper[RandomNumberGenerator.GetInt32(upper.Length)];
     password[1]=lower[RandomNumberGenerator.GetInt32(lower.Length)];
     password[2]=digits[RandomNumberGenerator.GetInt32(digits.Length)];
     password[3]=symbols[RandomNumberGenerator.GetInt32(symbols.Length)];
     for(var i=4;i<password.Length;i++)password[i]=all[RandomNumberGenerator.GetInt32(all.Length)];
     for(var i=password.Length-1;i>0;i--)
     {
         var j=RandomNumberGenerator.GetInt32(i+1);
         (password[i],password[j])=(password[j],password[i]);
     }
     return new string(password);
 }

 [HttpPost("residents/{id:int}/transfer")]
 public async Task<IActionResult> Transfer(int id, TransferRequest r)
 {
     var resident = await db.Residents.SingleOrDefaultAsync(x => x.Id == id && x.Status == "Active");
     if (resident == null) return NotFound();
     if (!Money(r.Rent) || !await db.Rooms.AnyAsync(x => !x.IsArchived && x.Id == r.RoomId && r.Bed >= 1 && r.Bed <= x.Capacity))
         return BadRequest("Invalid room, bed or rent");
     if (await db.Unavailable(r.RoomId, r.Bed)) return Conflict("Bed is occupied or unavailable.");
     db.Move(resident, r.RoomId, r.Bed, r.Rent);
     await db.SaveChangesAsync();
     return Ok(resident);
 }
 public static bool Money(decimal v)=>v>=0&&v<=10000000&&decimal.Round(v,2)==v;
 static DateOnly Today=>DateOnly.FromDateTime(DateTime.UtcNow.AddMinutes(330));
 void Entry(int id,string kind,decimal amount){if(amount>0)db.Ledger.Add(new DepositEntry{ResidentId=id,Kind=kind,Amount=amount});}
 [HttpGet("ledger")] public async Task<IActionResult> Ledger()=>Ok(await db.Ledger.OrderByDescending(x=>x.Id).ToListAsync());
 [HttpGet("payments")] public async Task<IActionResult> Payments()=>Ok(await db.Payments.Select(p=>new{p.Id,p.InvoiceId,p.Amount,p.Method,p.Reference,p.PaidOn,resident=p.Invoice!.Resident!.Name}).ToListAsync());
 [HttpPost("residents/{id:int}/deposit")]public async Task<IActionResult> Collect(int id,Collection r){
 var x=await db.Residents.SingleOrDefaultAsync(x=>x.Id==id&&x.Status=="Active");if(x==null)return NotFound();
 if(!Money(r.Amount)||r.Amount==0||!Money(x.Deposit+r.Amount))return BadRequest("Invalid collection");
 x.Deposit+=r.Amount;Entry(id,"Collection",r.Amount);await db.SaveChangesAsync();return Ok(x);}
 [HttpPost("residents/{id:int}/checkout")]public async Task<IActionResult> Checkout(int id,CheckoutRequest r){
 var x=await db.Residents.SingleOrDefaultAsync(x=>x.Id==id&&x.Status=="Active");if(x==null)return NotFound();
 var invoices=await db.Invoices.Include(i=>i.Payments).Where(i=>i.ResidentId==id).ToListAsync();
 decimal Due(Invoice i)=>i.Amount-i.Payments.Sum(p=>p.Amount);
 if(!Money(r.Damage)||!Money(r.Refund)||!Money(r.ApplyRent)||r.CheckoutDate<x.JoinedOn||r.CheckoutDate>Today||r.ApplyRent!=invoices.Sum(Due)||r.Damage+r.Refund+r.ApplyRent!=x.Deposit)return BadRequest("Pay excess dues first. Rent, damage and refund must reconcile to deposit.");
 foreach(var i in invoices.Where(i=>Due(i)>0))db.Payments.Add(new Payment{InvoiceId=i.Id,Amount=Due(i),Method="Deposit",PaidOn=r.CheckoutDate});
 var notices=await db.Records.Where(a=>a.ResidentId==id&&a.Module=="vacating"&&a.Status!="Archived"&&a.Status!="Rejected").ToListAsync();
 if(notices.Any(a=>a.Status!="Approved"))return Conflict("Approve pending notice first");
 foreach(var a in notices)a.Status="Completed";
 db.RecordBed(x, "Checked out");
 x.Status="Checked out";x.CheckoutDate=r.CheckoutDate;x.Damage=r.Damage;x.Refund=r.Refund;x.ApplyRent=r.ApplyRent;
 Entry(id,"Damage",r.Damage);Entry(id,"Rent",r.ApplyRent);Entry(id,"Refund",r.Refund);
 await db.SaveChangesAsync();return Ok(x);}
 [HttpPost("invoices/generate")] public async Task<IActionResult> Generate(InvoiceRequest r){if(!DateOnly.TryParseExact(r.Month+"-01","yyyy-MM-dd",out var month)||r.DueDate.ToString("yyyy-MM")!=r.Month||r.Month=="9999-12")return BadRequest("Month must be yyyy-MM");var residents=await db.Residents.Where(x=>x.Status=="Active"&&x.JoinedOn<=month.AddMonths(1).AddDays(-1)).ToListAsync();var existing=await db.Invoices.Where(x=>x.Month==r.Month).Select(x=>x.ResidentId).ToListAsync();var added=0;foreach(var res in residents.Where(x=>!existing.Contains(x.Id))){db.Invoices.Add(new Invoice{ResidentId=res.Id,Month=r.Month,DueDate=r.DueDate,Amount=res.Rent});added++;}await db.SaveChangesAsync();return Ok(new{added});}
 [HttpGet("invoices")] public async Task<IActionResult> Invoices()=>Ok(await db.Invoices.Include(x=>x.Resident).Include(x=>x.Payments).OrderByDescending(x=>x.Month).Select(x=>new{x.Id,x.ResidentId,x.Month,x.DueDate,x.Amount,resident=x.Resident!.Name,paid=x.Payments.Sum(p=>p.Amount),balance=x.Amount-x.Payments.Sum(p=>p.Amount)}).ToListAsync());
 [HttpPost("payments")] public async Task<IActionResult> Payment(PaymentRequest r){
     var idempotencyKey=Request.Headers["Idempotency-Key"].ToString().Trim();
     if(idempotencyKey.Length>128)return BadRequest("Idempotency-Key is too long.");
     var marker=string.IsNullOrWhiteSpace(idempotencyKey)?null:$"__neststay_idem:{idempotencyKey}";
     if(marker is not null){var prior=await db.Payments.AsNoTracking().SingleOrDefaultAsync(x=>x.Reference==marker&&x.InvoiceId==r.InvoiceId);if(prior is not null)return Ok(prior);}
     var invoice=await db.Invoices.SingleOrDefaultAsync(x=>x.Id==r.InvoiceId);if(invoice is null)return NotFound();
     var paid=await db.Payments.Where(x=>x.InvoiceId==r.InvoiceId).SumAsync(x=>(decimal?)x.Amount)??0m;
     var balance=invoice.Amount-paid;
     if(!Money(r.Amount)||r.Method is not ("UPI" or "Cash" or "Bank transfer" or "Card")||r.PaidOn==default||r.PaidOn>Today||r.Amount<=0||r.Amount>balance)return BadRequest("Payment exceeds outstanding balance");
     var p=new Payment{InvoiceId=r.InvoiceId,Amount=r.Amount,Method=r.Method,PaidOn=r.PaidOn,Reference=marker??r.Reference??""};db.Payments.Add(p);await db.SaveChangesAsync();return Created($"/api/payments/{p.Id}",p);}
 [HttpGet("records/{module}")] public async Task<IActionResult> Records(string module)=>Ok(await db.Records.Where(x=>x.Module==module&&(module!="notices"||x.Status=="Published"||User.IsInRole("Owner")||User.IsInRole("SuperAdmin")||User.IsInRole("Manager"))).OrderByDescending(x=>x.CreatedAt).ToListAsync());
public static readonly Dictionary<string,Spec> Specs=new(){
["complaints"]=new("subject priority details".Split(' '),"Open|Assigned|In progress|Resolved".Split('|')),
["menu"]=new("day breakfast lunch dinner".Split(' '),"Draft|Published".Split('|')),
["electricity"]=new("room previous current rate date".Split(' '),"Recorded|Billed|Paid".Split('|')),
["visitors"]=new("name resident phone date".Split(' '),"Requested|Approved|Checked in|Checked out|Rejected".Split('|')),
["housekeeping"]=new("room subject assignee date".Split(' '),"Scheduled|In progress|Completed".Split('|')),
["laundry"]=new("subject date details".Split(' '),"Requested|Collected|Delivered".Split('|')),
["staff"]=new("name role phone salary".Split(' '),"Active|Inactive".Split('|')),
["inventory"]=new("subject category quantity location".Split(' '),"Available|Allocated|Maintenance|Retired".Split('|')),
["expenses"]=new("category subject amount date".Split(' '),"Recorded|Cancelled".Split('|')),
["bookings"]=new("name phone property sharing date".Split(' '),"New|Contacted|Confirmed|Closed".Split('|')),
["vacating"]=new("date details".Split(' '),"Requested|Approved|Rejected".Split('|')),
["transfers"]=new("roomId bed reason".Split(' '),"Requested|Approved|Rejected|Completed".Split('|')),
["notices"]=new("subject details".Split(' '),"Draft|Published".Split('|')),
["parcels"]=new("courier resident room date receivedBy".Split(' '),"Received|Collected|Returned".Split('|')),
["incidents"]=new("category location severity details date".Split(' '),"Open|Investigating|Resolved".Split('|')),
["foodRatings"]=new("meal rating hygiene comments date".Split(' '),"Submitted|Reviewed".Split('|')),
["vendors"]=new("name category phone details".Split(' '),"Active|Inactive".Split('|')),
["amenities"]=new("name category location details".Split(' '),"Available|Maintenance|Inactive".Split('|')),
};
[HttpGet("catalog")]public IActionResult Catalog()=>Ok(Specs.Where(x=>StaffPermissions.CanReadModule(User.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value??"",x.Key)).ToDictionary(x=>x.Key,x=>x.Value));
[HttpPost("records/{module}"),HttpPut("records/{module}/{id:int}")]
public async Task<IActionResult> SaveRecord(string module,RecordRequest r,[FromRoute]int? id=null){
 var d=r.Data;
 int? propertyId=r.PropertyId;
 if(r.ResidentId.HasValue){
   var linked=await db.Residents.Where(x=>x.Id==r.ResidentId&&x.Status=="Active").Select(x=>new{x.Room!.PropertyId}).SingleOrDefaultAsync();
   if(linked==null||propertyId.HasValue&&propertyId!=linked.PropertyId)return BadRequest("Resident must belong to the selected property.");
   propertyId=linked.PropertyId;
 }
 if(propertyId.HasValue&&!await db.Properties.AnyAsync(p=>p.Id==propertyId&&!p.IsArchived))return BadRequest("Choose an assigned active property.");
 if(!propertyId.HasValue&&!User.IsInRole("Owner")&&!User.IsInRole("SuperAdmin"))return BadRequest("Choose a property.");
 if(!Specs.TryGetValue(module,out var spec)||spec.Fields.Any(k=>!d.ContainsKey(k))||d.Any(p=>string.IsNullOrWhiteSpace(p.Value)||p.Value.Length>500||(!spec.Fields.Contains(p.Key)&&!(module=="complaints"&&p.Key=="assignee")&&!(module=="menu"&&p.Key is "breakfastTime" or "lunchTime" or "dinnerTime" && TimeOnly.TryParseExact(p.Value,"HH:mm",out _))&&!(module=="notices"&&p.Key=="category"))))return BadRequest("Check required fields");
 if(r.ResidentId.HasValue&&!await db.Residents.AnyAsync(x=>x.Id==r.ResidentId&&x.Status=="Active")||module=="vacating"&&!r.ResidentId.HasValue)return BadRequest("Select active resident");
 var date=Today;
 if(d.ContainsKey("date")&&!DateOnly.TryParseExact(d["date"],"yyyy-MM-dd",out date))return BadRequest("Invalid date");
 foreach(var k in new[]{"previous","current","rate","quantity","amount","salary"})
 if(d.ContainsKey(k)&&(!decimal.TryParse(d[k],out var n)||!Money(n)||k=="quantity"&&(n<1||n%1!=0)||k=="amount"&&n==0))return BadRequest("Invalid "+k);
 if(module=="electricity"){
 var units=decimal.Parse(d["current"])-decimal.Parse(d["previous"]);
 if(units<0)return BadRequest("Meter reading decreased");
 d["units"]=units.ToString();d["amount"]=decimal.Round(units*decimal.Parse(d["rate"]),2).ToString();}
 OperationalRecord x;
 if(id.HasValue){
 var old=await db.Records.SingleOrDefaultAsync(a=>a.Module==module&&a.Id==id);if(old==null)return NotFound();
 if(module=="expenses"||old.Status!=spec.Statuses[0]&&!(module=="complaints"&&old.Status is "Assigned" or "In progress"))return Conflict("Historical record locked");
 x=old;
 }else{x=new(){Module=module,Status=module=="visitors"?"Checked in":spec.Statuses[0]};db.Records.Add(x);}
 x.PropertyId=propertyId;x.ResidentId=r.ResidentId;x.RecordDate=date;x.DataJson=JsonSerializer.Serialize(d);await db.SaveChangesAsync();return id.HasValue?Ok(x):Created($"/api/records/{module}/{x.Id}",x);}
 [HttpPatch("records/{module}/{id:int}"),HttpPatch("admin/records/{module}/{id:int}")]
public async Task<IActionResult> UpdateRecord(string module,int id,RecordUpdate r){
 var x=await db.Records.SingleOrDefaultAsync(a=>a.Module==module&&a.Id==id);if(x==null)return NotFound();
 if(!Specs.TryGetValue(module,out var spec)||!spec.Statuses.Contains(r.Status)||x.Status is "Archived" or "Completed"||Array.IndexOf(spec.Statuses,r.Status)<=Array.IndexOf(spec.Statuses,x.Status)&&module!="staff"&&module!="inventory")return BadRequest("Invalid transition");
 if(module=="visitors" && (x.Status=="Rejected" || r.Status=="Rejected" && x.Status!="Requested"))return BadRequest("Invalid visitor decision.");
 if(r.Status=="Assigned"&&!JsonSerializer.Deserialize<Dictionary<string,string>>(x.DataJson)!.ContainsKey("assignee"))return BadRequest("Edit and assign staff first");
 if(module=="transfers"&&(x.Status!="Requested"||r.Status is not ("Approved" or "Rejected")))return Conflict("Transfer already reviewed or invalid decision");
 if (module == "transfers" && r.Status == "Approved")
 {
     var fields = JsonSerializer.Deserialize<Dictionary<string,string>>(x.DataJson)!;
     if (!int.TryParse(fields.GetValueOrDefault("roomId"), out var roomId) ||
         !int.TryParse(fields.GetValueOrDefault("bed"), out var bed) || bed < 1)
         return BadRequest("Invalid transfer destination.");
     var resident = await db.Residents.SingleOrDefaultAsync(a => a.Id == x.ResidentId && a.Status == "Active");
     if (resident == null) return Conflict("Resident is no longer active.");
     var room = await db.Rooms.SingleOrDefaultAsync(a => a.Id == roomId && !a.IsArchived && bed <= a.Capacity);
     if (room == null || await db.Unavailable(roomId, bed)) return Conflict("Requested bed is no longer available.");
     db.Move(resident, room.Id, bed, room.Rent);
 }
 x.Status = r.Status;
 await db.SaveChangesAsync();
 return Ok(x);
 }
 [HttpGet("reports/summary")] public async Task<IActionResult> Report(){var inv=await db.Invoices.Include(x=>x.Payments).ToListAsync();return Ok(new{income=inv.SelectMany(x=>x.Payments).Sum(x=>x.Amount),outstanding=inv.Sum(x=>x.Amount-x.Payments.Sum(p=>p.Amount)),invoices=inv.Count,activeResidents=await db.Residents.CountAsync(x=>x.Status=="Active"),properties=await db.Properties.CountAsync()});}
}
public sealed record PropertyRequest(string Name,string Location,string Gender="Co-living"); public sealed record AdmissionRequest(string Name,string Phone,string? Email,int RoomId,int Bed,DateOnly JoinedOn,decimal? Rent,decimal Deposit,string? Organization,string? EmergencyContact,bool PortalEnabled=false,string? PhotoUrl=null,DateOnly? ExpectedVacating=null); public sealed record TransferRequest(int RoomId,int Bed,decimal Rent); public sealed record CheckoutRequest(DateOnly CheckoutDate,decimal Refund,decimal Damage=0,decimal ApplyRent=0); public sealed record InvoiceRequest(string Month,DateOnly DueDate); public sealed record PaymentRequest(int InvoiceId,decimal Amount,string Method,DateOnly PaidOn,string? Reference); public sealed record RecordRequest(Dictionary<string,string> Data,int? ResidentId,string? Status,DateOnly? RecordDate,int? PropertyId=null); public sealed record RecordUpdate(string Status);
public record Collection(decimal Amount);
public record PortalAccess(bool Enabled);
public record Spec(string[] Fields,string[] Statuses);
