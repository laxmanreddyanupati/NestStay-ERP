using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.RateLimiting;
using System.Text;
using System.Diagnostics;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.IdentityModel.Tokens;
using Microsoft.AspNetCore.Identity;
using NestStay.Application;
using NestStay.Api;
using NestStay.Infrastructure;

var builder=WebApplication.CreateBuilder(args);
builder.Services.AddHttpClient("mail", client => client.Timeout = TimeSpan.FromSeconds(12));
builder.Services.Configure<DataProtectionTokenProviderOptions>(options => options.TokenLifespan = TimeSpan.FromMinutes(30));
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = 429;
    options.AddFixedWindowLimiter("accounts", limit =>
    {
        limit.PermitLimit = 60;
        limit.Window = TimeSpan.FromMinutes(1);
    });
});
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<PerformanceMetrics>();
builder.Logging.ClearProviders(); builder.Logging.AddConsole();
var port=Environment.GetEnvironmentVariable("PORT");
if(!string.IsNullOrWhiteSpace(port))builder.WebHost.UseUrls($"http://0.0.0.0:{port}");
builder.Services.AddHttpContextAccessor(); builder.Services.AddScoped<ITenantContext,TenantContext>();
var connectionString=builder.Configuration.GetConnectionString("Default");
if(string.IsNullOrWhiteSpace(connectionString))throw new InvalidOperationException("Set ConnectionStrings__Default to a database connection string.");
var databaseProvider=builder.Configuration["Database:Provider"]??"SqlServer";
if(databaseProvider is not ("SqlServer" or "PostgreSQL"))throw new InvalidOperationException("Database__Provider must be SqlServer or PostgreSQL.");
builder.Services.AddDbContext<NestStayDbContext>(o=>
{
    if(databaseProvider=="PostgreSQL")o.UseNpgsql(connectionString,n=>n.MigrationsAssembly("NestStay.PostgresMigrations"));
    else o.UseSqlServer(connectionString);
});
builder.Services.AddIdentityCore<NestStay.Domain.AppUser>(o=>{o.Password.RequiredLength=12;o.User.RequireUniqueEmail=true;}).AddRoles<IdentityRole<int>>().AddEntityFrameworkStores<NestStayDbContext>().AddDefaultTokenProviders();
var key=builder.Configuration["Jwt:Key"]??throw new InvalidOperationException("Configure Jwt:Key");
if(Encoding.UTF8.GetByteCount(key)<32)throw new InvalidOperationException("Jwt:Key must contain at least 32 UTF-8 bytes.");
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o=>{o.RequireHttpsMetadata=false;o.SaveToken=true;o.TokenValidationParameters=new(){ValidateIssuer=false,ValidateAudience=false,ValidateLifetime=true,ValidateIssuerSigningKey=true,ClockSkew=TimeSpan.FromMinutes(1),IssuerSigningKey=new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key))};o.Events=new JwtBearerEvents{OnTokenValidated=async context=>{
 var principal=context.Principal;
 if(principal is null){context.Fail("Missing identity");return;}
 var services=context.HttpContext.RequestServices;
 var cache=services.GetRequiredService<Microsoft.Extensions.Caching.Memory.IMemoryCache>();
 var cacheKey=$"session-valid:{principal.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value}:{principal.FindFirst("resident_session")?.Value ?? "initial"}";
 if (cache.TryGetValue(cacheKey, out object? cached) && cached is true) return;
 var manager=services.GetRequiredService<UserManager<NestStay.Domain.AppUser>>();
 var user=await manager.GetUserAsync(principal);
 if(user==null||user.LockoutEnd>DateTimeOffset.UtcNow){context.Fail("Resident access inactive");return;}
 var version=await manager.GetAuthenticationTokenAsync(user,"NestStay","SessionVersion")??"initial";
 var issuedVersion = principal.FindFirst("resident_session")?.Value;
 if((string.IsNullOrEmpty(issuedVersion) ? "initial" : issuedVersion)!=version){context.Fail("Session revoked");return;}
 cache.Set(cacheKey, true, TimeSpan.FromSeconds(10));
},OnAuthenticationFailed=c=>{Console.WriteLine($"JWT authentication failed: {c.Exception.Message}");return Task.CompletedTask;}};});
builder.Services.AddAuthorization(); builder.Services.AddControllers(o=>o.Filters.Add<NestStay.Api.Mutation>()); builder.Services.AddEndpointsApiExplorer(); builder.Services.AddSwaggerGen();
var allowedOrigins=(builder.Configuration["Cors:AllowedOrigin"]??"").Split(';',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
if(builder.Environment.IsDevelopment()&&allowedOrigins.Length==0)allowedOrigins=["http://127.0.0.1:5173","http://localhost:5173"];
if(!builder.Environment.IsDevelopment()&&allowedOrigins.Length!=1)throw new InvalidOperationException("Set Cors__AllowedOrigin to the exact HTTPS frontend origin.");
builder.Services.AddCors(o=>o.AddDefaultPolicy(p=>p.AllowAnyHeader().AllowAnyMethod().WithOrigins(allowedOrigins)));
// Render free services have ephemeral filesystems. The app uses bearer tokens, not
// Data Protection cookies, so keys may be process-local and are not stored on disk.
builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
if (builder.Environment.IsDevelopment())
{
    var warmup = builder.Services.FirstOrDefault(d => d.ServiceType == typeof(IHostedService)
        && d.ImplementationType?.FullName == "Microsoft.AspNetCore.DataProtection.Internal.DataProtectionHostedService");
    if (warmup != null) builder.Services.Remove(warmup);
}
var app=builder.Build();
app.Use(async (context, next) => { var started = Stopwatch.GetTimestamp(); try { await next(); } finally { var elapsed = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds; context.RequestServices.GetRequiredService<PerformanceMetrics>().Observe(context.Request.Path, context.Response.StatusCode, elapsed); } });
app.UseExceptionHandler(handler=>handler.Run(async ctx=>{
    var exception=ctx.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerFeature>()?.Error;
    var logger=ctx.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("NestStay.Api.Request");
    logger.LogError(exception,"Unhandled request failure: {Method} {Path}",ctx.Request.Method,ctx.Request.Path);
    ctx.Response.StatusCode=500;
    await ctx.Response.WriteAsync("Unable to process request");
}));
app.UseSwagger(); app.UseSwaggerUI(); app.UseCors(); app.UseAuthentication(); app.UseAuthorization(); app.MapControllers(); app.MapGet("/health",()=>Results.Ok(new{status="ok",service="NestStay.Api"})); app.MapGet("/metrics", (PerformanceMetrics metrics) => Results.Ok(new { process = new { cpuMs = Process.GetCurrentProcess().TotalProcessorTime.TotalMilliseconds, workingSetBytes = Process.GetCurrentProcess().WorkingSet64, threadCount = Process.GetCurrentProcess().Threads.Count }, endpoints = metrics.Snapshot().Select(x => new { path = x.Path, count = x.Count, errors = x.Errors, averageMs = Math.Round(x.AverageMs, 2), maxMs = x.MaxMs }) }));
app.UseRateLimiter();
app.MapGet("/ready", async (NestStayDbContext db, CancellationToken cancellationToken) =>
    await db.Database.CanConnectAsync(cancellationToken)
        ? Results.Ok(new { status = "ready" })
        : Results.StatusCode(StatusCodes.Status503ServiceUnavailable));
if(app.Environment.IsDevelopment()){using var scope=app.Services.CreateScope();var db=scope.ServiceProvider.GetRequiredService<NestStayDbContext>();await db.Database.MigrateAsync();await DevSeed.Seed(scope.ServiceProvider);}
else
{
    using var scope=app.Services.CreateScope();
    var db=scope.ServiceProvider.GetRequiredService<NestStayDbContext>();
    await db.Database.MigrateAsync();
    if(app.Configuration.GetValue<bool>("DemoProvisioning:Enabled"))
    {
    var ownerEmail=app.Configuration["DemoProvisioning:OwnerEmail"];
    var ownerPassword=app.Configuration["DemoProvisioning:OwnerPassword"];
    var residentEmail=app.Configuration["DemoProvisioning:ResidentEmail"];
    var residentPassword=app.Configuration["DemoProvisioning:ResidentPassword"];
    if(new[]{ownerEmail,ownerPassword,residentEmail,residentPassword}.Any(string.IsNullOrWhiteSpace))throw new InvalidOperationException("Demo provisioning is enabled, but one or more DemoProvisioning credentials are missing.");
    if(ownerEmail!.EndsWith(".local",StringComparison.OrdinalIgnoreCase)||residentEmail!.EndsWith(".local",StringComparison.OrdinalIgnoreCase)||string.Equals(ownerEmail,residentEmail,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Cloud demo accounts require distinct, non-local email addresses.");
    await DevSeed.Seed(scope.ServiceProvider,ownerEmail!,ownerPassword!,residentEmail!,residentPassword!);
    }
}
app.Run(); public partial class Program{}

static class DevSeed
{
 public static async Task Seed(IServiceProvider services,string ownerEmail="owner@neststay.local",string ownerPassword="NestStay@123",string residentEmail="resident@neststay.local",string residentPassword="Resident@123"){var db=services.GetRequiredService<NestStayDbContext>();if(!await db.Tenants.AnyAsync()){var tenant=new NestStay.Domain.Tenant{Name="NestStay Hyderabad Demo",Slug="neststay-demo"};db.Tenants.Add(tenant);await db.SaveChangesAsync();var manager=services.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<NestStay.Domain.AppUser>>();var user=new NestStay.Domain.AppUser{UserName=ownerEmail,Email=ownerEmail,Name="Ravi Kumar",Role="Owner",TenantId=tenant.Id,EmailConfirmed=true};var result=await manager.CreateAsync(user,ownerPassword);if(!result.Succeeded)throw new InvalidOperationException(string.Join(';',result.Errors.Select(x=>x.Description)));var property=new NestStay.Domain.Property{TenantId=tenant.Id,Name="NestStay Gachibowli",Location="Gachibowli, Hyderabad",Gender="Co-living"};db.Properties.Add(property);await db.SaveChangesAsync();db.Rooms.AddRange(new NestStay.Domain.Room{TenantId=tenant.Id,PropertyId=property.Id,Number="101",Floor=1,Capacity=3,Rent=9500,IsAc=true},new NestStay.Domain.Room{TenantId=tenant.Id,PropertyId=property.Id,Number="102",Floor=1,Capacity=2,Rent=8500,IsAc=false});await db.SaveChangesAsync();}var tenantId=await db.Tenants.Where(x=>x.Slug=="neststay-demo").Select(x=>x.Id).FirstOrDefaultAsync();if(tenantId==0)return;await using var tx=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
if(tenantId==0)throw new InvalidOperationException("Demo provisioning could not find the demo tenant. Use a dedicated, empty database.");var resident=await db.Residents.IgnoreQueryFilters().FirstOrDefaultAsync(x=>x.TenantId==tenantId&&x.Email==residentEmail);if(resident is null){var room=await db.Rooms.IgnoreQueryFilters().FirstOrDefaultAsync(x=>x.TenantId==tenantId&&x.Number=="101");var rooms=await db.Rooms.IgnoreQueryFilters().Where(x=>x.TenantId==tenantId&&!x.IsArchived&&!x.Property!.IsArchived).OrderBy(x=>x.Id).ToListAsync();
var taken=await db.Residents.IgnoreQueryFilters().Where(x=>x.TenantId==tenantId&&x.Status=="Active").Select(x=>new{x.RoomId,x.Bed}).ToListAsync();
var held = await db.BedHolds.IgnoreQueryFilters().Where(h => h.TenantId == tenantId)
    .Select(h => new { h.RoomId, h.Bed }).ToListAsync();
var slot = (from candidate in rooms
            from bed in Enumerable.Range(1, candidate.Capacity)
            where !taken.Any(x => x.RoomId == candidate.Id && x.Bed == bed)
               && !held.Any(h => h.RoomId == candidate.Id && h.Bed == bed)
            select (candidate, bed)).FirstOrDefault();
room=slot.candidate;
if(room==null){var property=await db.Properties.IgnoreQueryFilters().FirstAsync(p=>p.TenantId==tenantId&&!p.IsArchived);room=new(){PropertyId=property.Id,TenantId=tenantId,Number="Demo-"+Guid.NewGuid().ToString("N")[..8],Capacity=1,Rent=8500};db.Rooms.Add(room);await db.SaveChangesAsync();}
resident=new NestStay.Domain.Resident{TenantId=tenantId,Name="Demo Resident",Email=residentEmail,Phone="9000000001",RoomId=room.Id,Bed=Math.Max(1,slot.bed),JoinedOn=DateOnly.FromDateTime(DateTime.UtcNow.AddMonths(-1)),Rent=room.Rent,Deposit=15000,Status="Active"};db.Residents.Add(resident);await db.SaveChangesAsync();
db.RecordBed(resident, "Admitted");
db.Invoices.Add(new NestStay.Domain.Invoice{TenantId=tenantId,ResidentId=resident.Id,Month=resident.JoinedOn.ToString("yyyy-MM"),DueDate=resident.JoinedOn,Amount=resident.Rent});await db.SaveChangesAsync();}var users=services.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<NestStay.Domain.AppUser>>();var account=await users.Users.IgnoreQueryFilters().SingleOrDefaultAsync(x=>x.Email==residentEmail);if(account is null){account=new NestStay.Domain.AppUser{UserName=residentEmail,Email=residentEmail,Name=resident.Name,Role="Resident",TenantId=tenantId,ResidentId=resident.Id,PhoneNumber=resident.Phone,EmailConfirmed=true,MustChangePassword=true};var created=await users.CreateAsync(account,residentPassword);if(!created.Succeeded)throw new InvalidOperationException(string.Join(';',created.Errors.Select(x=>x.Description)));}else if(account.ResidentId!=resident.Id||account.TenantId!=tenantId||account.Role!="Resident")throw new InvalidOperationException("Demo identity conflict");await tx.CommitAsync();}
}
