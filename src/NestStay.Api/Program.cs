using Microsoft.AspNetCore.DataProtection;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.AspNetCore.Identity;
using NestStay.Application;
using NestStay.Infrastructure;

var builder=WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders(); builder.Logging.AddConsole();
builder.Services.AddHttpContextAccessor(); builder.Services.AddScoped<ITenantContext,TenantContext>();
builder.Services.AddDbContext<NestStayDbContext>(o=>o.UseSqlServer(builder.Configuration.GetConnectionString("Default")??"Server=localhost,1433;Database=NestStay;User Id=sa;Password=Your_strong_password123;TrustServerCertificate=True"));
builder.Services.AddIdentityCore<NestStay.Domain.AppUser>(o=>{o.Password.RequiredLength=12;o.User.RequireUniqueEmail=true;}).AddRoles<IdentityRole<int>>().AddEntityFrameworkStores<NestStayDbContext>().AddDefaultTokenProviders();
var key=builder.Configuration["Jwt:Key"]??throw new InvalidOperationException("Configure Jwt:Key");
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o=>{o.RequireHttpsMetadata=false;o.SaveToken=true;o.TokenValidationParameters=new(){ValidateIssuer=false,ValidateAudience=false,ValidateLifetime=true,ValidateIssuerSigningKey=true,ClockSkew=TimeSpan.FromMinutes(1),IssuerSigningKey=new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key))};o.Events=new JwtBearerEvents{OnTokenValidated=async context=>{
 var principal=context.Principal;
 if(principal?.IsInRole("Resident")!=true)return;
 var services=context.HttpContext.RequestServices;
 var manager=services.GetRequiredService<UserManager<NestStay.Domain.AppUser>>();
 var user=await manager.GetUserAsync(principal);
 if(user==null||user.LockoutEnd>DateTimeOffset.UtcNow){context.Fail("Resident access inactive");return;}
 var version=await manager.GetAuthenticationTokenAsync(user,"NestStay","SessionVersion")??"initial";
 if((principal.FindFirst("resident_session")?.Value??"initial")!=version)context.Fail("Session revoked");
},OnAuthenticationFailed=c=>{Console.WriteLine($"JWT authentication failed: {c.Exception.Message}");return Task.CompletedTask;}};});
builder.Services.AddAuthorization(); builder.Services.AddControllers(o=>o.Filters.Add<NestStay.Api.Mutation>()); builder.Services.AddEndpointsApiExplorer(); builder.Services.AddSwaggerGen(); builder.Services.AddCors(o=>o.AddDefaultPolicy(p=>p.AllowAnyHeader().AllowAnyMethod().WithOrigins("http://127.0.0.1:5173","http://localhost:5173")));
if (builder.Environment.IsDevelopment())
{
    builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
    // The development provider never uses the persisted key ring.
    var warmup = builder.Services.FirstOrDefault(d => d.ServiceType == typeof(IHostedService)
        && d.ImplementationType?.FullName == "Microsoft.AspNetCore.DataProtection.Internal.DataProtectionHostedService");
    if (warmup != null) builder.Services.Remove(warmup);
}
var app=builder.Build();app.UseExceptionHandler(handler=>handler.Run(async ctx=>{ctx.Response.StatusCode=500;await ctx.Response.WriteAsync("Unable to process request");})); app.UseSwagger(); app.UseSwaggerUI(); app.UseCors(); app.UseAuthentication(); app.UseAuthorization(); app.MapControllers(); app.MapGet("/health",()=>Results.Ok(new{status="ok",service="NestStay.Api"}));
using(var scope=app.Services.CreateScope()){var db=scope.ServiceProvider.GetRequiredService<NestStayDbContext>();if(app.Environment.IsDevelopment()){await db.Database.MigrateAsync();await DevSeed.Seed(scope.ServiceProvider);}}
app.Run(); public partial class Program{}

static class DevSeed
{
 public static async Task Seed(IServiceProvider services){var db=services.GetRequiredService<NestStayDbContext>();if(!await db.Tenants.AnyAsync()){var tenant=new NestStay.Domain.Tenant{Name="NestStay Hyderabad Demo",Slug="neststay-demo"};db.Tenants.Add(tenant);await db.SaveChangesAsync();var manager=services.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<NestStay.Domain.AppUser>>();var user=new NestStay.Domain.AppUser{UserName="owner@neststay.local",Email="owner@neststay.local",Name="Ravi Kumar",Role="Owner",TenantId=tenant.Id,EmailConfirmed=true};var result=await manager.CreateAsync(user,"NestStay@123");if(!result.Succeeded)throw new InvalidOperationException(string.Join(';',result.Errors.Select(x=>x.Description)));var property=new NestStay.Domain.Property{TenantId=tenant.Id,Name="NestStay Gachibowli",Location="Gachibowli, Hyderabad",Gender="Co-living"};db.Properties.Add(property);await db.SaveChangesAsync();db.Rooms.AddRange(new NestStay.Domain.Room{TenantId=tenant.Id,PropertyId=property.Id,Number="101",Floor=1,Capacity=3,Rent=9500,IsAc=true},new NestStay.Domain.Room{TenantId=tenant.Id,PropertyId=property.Id,Number="102",Floor=1,Capacity=2,Rent=8500,IsAc=false});await db.SaveChangesAsync();}var tenantId=await db.Tenants.Where(x=>x.Slug=="neststay-demo").Select(x=>x.Id).FirstOrDefaultAsync();if(tenantId==0)return;await using var tx=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
var resident=await db.Residents.IgnoreQueryFilters().FirstOrDefaultAsync(x=>x.TenantId==tenantId&&x.Email=="resident@neststay.local");if(resident is null){var room=await db.Rooms.IgnoreQueryFilters().FirstOrDefaultAsync(x=>x.TenantId==tenantId&&x.Number=="101");var rooms=await db.Rooms.IgnoreQueryFilters().Where(x=>x.TenantId==tenantId&&!x.IsArchived&&!x.Property!.IsArchived).OrderBy(x=>x.Id).ToListAsync();
var taken=await db.Residents.IgnoreQueryFilters().Where(x=>x.TenantId==tenantId&&x.Status=="Active").Select(x=>new{x.RoomId,x.Bed}).ToListAsync();
var slot=(from candidate in rooms from bed in Enumerable.Range(1,candidate.Capacity) where !taken.Any(x=>x.RoomId==candidate.Id&&x.Bed==bed) select (candidate,bed)).FirstOrDefault();
room=slot.candidate;
if(room==null){var property=await db.Properties.IgnoreQueryFilters().FirstAsync(p=>p.TenantId==tenantId&&!p.IsArchived);room=new(){PropertyId=property.Id,TenantId=tenantId,Number="Demo-"+Guid.NewGuid().ToString("N")[..8],Capacity=1,Rent=8500};db.Rooms.Add(room);await db.SaveChangesAsync();}
resident=new NestStay.Domain.Resident{TenantId=tenantId,Name="Demo Resident",Email="resident@neststay.local",Phone="9000000001",RoomId=room.Id,Bed=Math.Max(1,slot.bed),JoinedOn=DateOnly.FromDateTime(DateTime.UtcNow.AddMonths(-1)),Rent=room.Rent,Deposit=15000,Status="Active"};db.Residents.Add(resident);await db.SaveChangesAsync();db.Invoices.Add(new NestStay.Domain.Invoice{TenantId=tenantId,ResidentId=resident.Id,Month=resident.JoinedOn.ToString("yyyy-MM"),DueDate=resident.JoinedOn,Amount=resident.Rent});await db.SaveChangesAsync();}var users=services.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<NestStay.Domain.AppUser>>();var account=await users.Users.IgnoreQueryFilters().SingleOrDefaultAsync(x=>x.Email=="resident@neststay.local");if(account is null){account=new NestStay.Domain.AppUser{UserName="resident@neststay.local",Email="resident@neststay.local",Name=resident.Name,Role="Resident",TenantId=tenantId,ResidentId=resident.Id,PhoneNumber=resident.Phone,EmailConfirmed=true,MustChangePassword=true};var created=await users.CreateAsync(account,"Resident@123");if(!created.Succeeded)throw new InvalidOperationException(string.Join(';',created.Errors.Select(x=>x.Description)));}else if(account.ResidentId!=resident.Id||account.TenantId!=tenantId||account.Role!="Resident")throw new InvalidOperationException("Demo identity conflict");await tx.CommitAsync();}
}
