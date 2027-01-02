using System.Diagnostics;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using NestStay.Api.Common;
using NestStay.Api.Files;
using NestStay.Api.Modules.Admin;
using NestStay.Api.Modules.Agreements;
using NestStay.Api.Modules.Push;
using NestStay.Api.Modules.Automation;
using NestStay.Api.Modules.Billing;
using NestStay.Api.Modules.Bookings;
using NestStay.Api.Modules.Identity;
using NestStay.Api.Modules.Imports;
using NestStay.Api.Modules.Insights;
using NestStay.Api.Modules.Onboarding;
using NestStay.Api.Modules.Operations;
using NestStay.Api.Modules.Payments;
using NestStay.Api.Modules.Properties;
using NestStay.Api.Modules.PublicSite;
using NestStay.Api.Modules.Residents;
using NestStay.Api.Modules.Saas;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;
var services = builder.Services;
var development = builder.Environment.IsDevelopment();
if (Environment.GetEnvironmentVariable("PORT") is { Length: > 0 } port) builder.WebHost.UseUrls($"http://0.0.0.0:{port}");

builder.Logging.ClearProviders();
if (development) builder.Logging.AddConsole();
// Scopes stay off: they hold the raw path, which can contain a private link. The request line carries the correlation id.
else builder.Logging.AddJsonConsole();
// Provider URLs can carry webhook identifiers or verification parameters. Database
// exceptions can contain endpoints and connection details. Use application events instead.
foreach (var category in new[] { "System.Net.Http.HttpClient", "Microsoft.EntityFrameworkCore.Database", "Microsoft.EntityFrameworkCore.Update", "Microsoft.EntityFrameworkCore.Query", "Microsoft.AspNetCore.Diagnostics", "Microsoft.AspNetCore.Hosting.Diagnostics", "Npgsql" })
    builder.Logging.AddFilter(category, LogLevel.None);

// ---- Database ----
var connectionString = config.GetConnectionString("Default");
if (string.IsNullOrWhiteSpace(connectionString)) throw new InvalidOperationException("Set ConnectionStrings__Default to a database connection string.");
var databaseProvider = config["Database:Provider"] ?? "SqlServer";
if (databaseProvider is not ("SqlServer" or "PostgreSQL")) throw new InvalidOperationException("Database__Provider must be SqlServer or PostgreSQL.");
// Developers can point a local API at a hosted database. Conveniences that are only safe with local data check for that.
var localDatabase = Platform.IsLocalDatabase(databaseProvider, connectionString);
// "dotnet ef database update" starts here too, and would otherwise migrate whatever database the environment names.
DatabaseStartup.GuardTools(EF.IsDesignTime, config.GetValue<bool?>("Database:AutoMigrate"), localDatabase);
if (development && !localDatabase && !EF.IsDesignTime) Console.WriteLine("WARNING: this development API is connected to a hosted database. Every change you make is real. Unset ConnectionStrings__Default to use the local one.");
services.AddDbContext<NestStayDbContext>(o =>
{
    if (databaseProvider == "PostgreSQL") o.UseNpgsql(connectionString, n => n.MigrationsAssembly("NestStay.PostgresMigrations"));
    else o.UseSqlServer(connectionString);
});
services.AddHttpContextAccessor();
services.AddScoped<TenantContext>();
services.AddScoped<ITenantContext>(s => s.GetRequiredService<TenantContext>());

// ---- Integrations ----
services.AddHttpClient("mail", client => client.Timeout = TimeSpan.FromSeconds(12));
services.AddHttpClient("sms", client => client.Timeout = TimeSpan.FromSeconds(12));
services.AddHttpClient("payments", client => client.Timeout = TimeSpan.FromSeconds(12));
services.AddSingleton<IPaymentGateway, RazorpayGateway>();
services.AddSingleton<IMailSender, ResendMailSender>();
switch (config["Otp:Provider"] ?? "")
{
    case "": break;
    case "Mock" when !development: throw new InvalidOperationException("Mock OTP is allowed only in Development.");
    case "Mock" when localDatabase: services.AddSingleton<ISmsSender, MockSmsSender>(); break;
    case "Mock": Console.WriteLine("Mock OTP is off: the database is not local."); break;
    case "Twilio": services.AddSingleton<ISmsSender, TwilioSmsSender>(); break;
    case var other: throw new InvalidOperationException($"No OTP provider named '{other}'. Use Twilio, or leave Otp__Provider empty.");
}
var storage = config["Storage:Provider"] ?? "Database";
if (storage == "Local" && development && !localDatabase)
{
    Console.WriteLine("Local file storage is off: the database is not local, so files stay in the database.");
    storage = "Database";
}
if (storage == "Local" && !development && (!config.GetValue<bool>("Storage:Persistent") || !Path.IsPathFullyQualified(config["Storage:LocalRoot"] ?? "")))
    throw new InvalidOperationException("Local storage requires an explicitly persistent, absolute storage root.");
switch (storage)
{
    case "Database": break;
    case "Local": services.AddSingleton<IFileStorage>(new LocalFileStorage(config["Storage:LocalRoot"] ?? Path.Combine(builder.Environment.ContentRootPath, "App_Data", "storage"))); break;
    case "S3": services.AddSingleton<IFileStorage>(new S3FileStorage(config)); break;
    default: throw new InvalidOperationException("Storage__Provider must be Database, Local or S3.");
}

// ---- Modules ----
services.AddMemoryCache();
services.AddSingleton<Throttle>();
services.AddSingleton<PerformanceMetrics>();
services.AddSingleton<RecentErrors>();
services.AddScoped<AuditScope>().AddScoped<FileStore>().AddScoped<FileLinks>().AddScoped<StorageReport>();
// Uploads are scanned when a scanner is set up. Storage:RequireScan refuses to start without one.
if (config["Scan:ClamAv:Host"] is { Length: > 0 } scanner) services.AddSingleton<IFileScanner>(new ClamAvScanner(scanner, config.GetValue("Scan:ClamAv:Port", 3310)));
else if (config.GetValue<bool>("Storage:RequireScan")) throw new InvalidOperationException("Storage__RequireScan needs Scan__ClamAv__Host.");
else services.AddSingleton<IFileScanner, NoScanner>();
services.AddScoped<AfterCommit>();
services.AddSingleton<WorkspaceScopes>();
services.AddScoped<SessionService>().AddScoped<AccountService>().AddScoped<MfaService>().AddScoped<OtpService>().AddScoped<MobileAccounts>();
services.AddScoped<PropertyService>().AddScoped<RoomService>().AddScoped<PhotoService>().AddScoped<PropertySetupService>().AddScoped<BulkService>().AddScoped<BedBoardService>();
services.AddScoped<ResidentService>().AddScoped<DocumentService>().AddScoped<PortalService>().AddScoped<MoveService>().AddScoped<ResidentAccessService>();
services.AddScoped<BookingService>().AddScoped<OnboardingService>().AddScoped<RegistrationService>().AddScoped<PublicSiteService>().AddScoped<ImportService>();
services.AddScoped<BillingService>().AddScoped<BillingDocumentService>().AddScoped<ReceiptService>().AddScoped<RentRun>().AddScoped<InvoiceService>().AddScoped<ResidentLedger>();
services.AddScoped<DepositService>().AddScoped<RefundService>().AddScoped<SettlementService>().AddScoped<MeterService>().AddScoped<FinanceFiles>().AddScoped<BookService>().AddScoped<ReconciliationService>().AddScoped<FinanceReports>().AddScoped<OnlinePayments>().AddScoped<ResidentMoney>().AddScoped<WebhookDoor>().AddSingleton<GatewaySync>().AddScoped<FinanceAutomations>();
services.AddScoped<RulesService>().AddScoped<Notifier>().AddScoped<MyNotices>().AddScoped<CostService>().AddScoped<Crew>().AddScoped<WorkService>().AddScoped<StockService>().AddScoped<VendorService>().AddScoped<AssetService>().AddScoped<FoodService>().AddScoped<LaundryService>().AddScoped<GateService>().AddScoped<TeamService>().AddScoped<OperationsReports>().AddScoped<OperationsAutomations>();
services.AddScoped<RecordService>().AddScoped<MaintenanceService>().AddScoped<PublicService>();
services.AddScoped<DashboardService>().AddScoped<ActionCenterService>().AddScoped<BusinessAnalytics>();
services.AddScoped<AutomationService>().AddScoped<AutomationSettingsService>().AddScoped<DeliveryService>();
services.AddCommunications().AddAgreements().AddPush();
services.AddScoped<CommunicationSettings>();
services.AddScoped<EventNotices>();
services.AddScoped<DeliveryWebhooks>().AddScoped<IntegrationService>();
services.AddScoped<StaffService>().AddScoped<AuditService>().AddScoped<PlatformService>();
services.AddSingleton<UsageCounter>().AddSingleton<PassLog>();
services.AddScoped<PlatformRulesService>().AddScoped<EntitlementService>().AddScoped<UsageService>().AddScoped<PlanService>().AddScoped<SubscriptionService>().AddScoped<SubscriptionBilling>().AddScoped<OwnerNotices>();
services.AddScoped<BrandingService>().AddScoped<BusinessAccount>().AddScoped<SetupGuide>().AddScoped<SupportService>().AddScoped<AnnouncementService>().AddScoped<PlatformPass>();
services.AddScoped<PlatformWork>().AddScoped<PlatformBusinesses>().AddScoped<PlatformMoney>().AddScoped<PlatformTickets>().AddScoped<PlatformTeam>().AddScoped<PlatformAnalytics>().AddScoped<PlatformHealth>().AddScoped<PlatformRetry>();
if (config.GetValue("Automation:Enabled", true)) services.AddHostedService<AutomationScheduler>().AddHostedService<MessageSender>();

// ---- Identity and access ----
services.AddIdentityCore<AppUser>(o => { o.Password.RequiredLength = 12; })
    .AddRoles<IdentityRole<int>>().AddEntityFrameworkStores<NestStayDbContext>().AddDefaultTokenProviders().AddUserValidator<EmailRule>();
services.Configure<DataProtectionTokenProviderOptions>(o => o.TokenLifespan = TimeSpan.FromMinutes(30));
var key = config["Jwt:Key"] ?? throw new InvalidOperationException("Configure Jwt:Key");
if (Encoding.UTF8.GetByteCount(key) < 32) throw new InvalidOperationException("Jwt:Key must contain at least 32 UTF-8 bytes.");
services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o =>
{
    o.TokenValidationParameters = new TokenValidationParameters
    {
        ValidIssuer = SessionService.Issuer, ValidAudience = SessionService.Audience, IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key)),
        ValidateIssuerSigningKey = true, ValidAlgorithms = [SecurityAlgorithms.HmacSha256], ClockSkew = TimeSpan.FromMinutes(1)
    };
    o.Events = new JwtBearerEvents { OnTokenValidated = Platform.ValidateSession };
});
// Anything without its own rule requires a signed-in user, so a forgotten attribute fails closed.
services.AddAuthorizationBuilder().SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    void PerAddress(string name, int permits) => o.AddPolicy(name, context => RateLimitPartition.GetFixedWindowLimiter(context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = permits, Window = TimeSpan.FromMinutes(1) }));
    PerAddress("accounts", config.GetValue("RateLimits:Accounts", 60));
    PerAddress("sign-in", config.GetValue("RateLimits:SignIn", 120));
    PerAddress("public", config.GetValue("RateLimits:Public", 30));
    // A provider sends its messages from a few addresses, often many at once.
    PerAddress("integrations", config.GetValue("RateLimits:Integrations", 120));
    PerAddress("gateway", config.GetValue("RateLimits:Gateway", 600));
    // One property page shows many photos, so they are counted apart from the forms.
    PerAddress("public-files", config.GetValue("RateLimits:PublicFiles", 300));
});
services.AddSingleton<IDataProtectionProvider>(new StableProtection(key));

// ---- HTTP ----
services.AddProblemDetails(o => o.CustomizeProblemDetails = ErrorHandler.Customize);
services.AddExceptionHandler<ErrorHandler>();
services.AddControllers(o => { o.Filters.Add<TemporaryPasswordFilter>(); o.Filters.Add<WorkspaceGate>(); });
services.AddEndpointsApiExplorer();
services.AddSwaggerGen();
var origins = (config["Cors:AllowedOrigin"] ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
if (development && origins.Length == 0) origins = ["http://127.0.0.1:5173", "http://localhost:5173"];
if (!development && origins.Length != 1) throw new InvalidOperationException("Set Cors__AllowedOrigin to the exact HTTPS frontend origin.");
services.AddCors(o => o.AddDefaultPolicy(p => p.AllowAnyHeader().AllowAnyMethod().WithOrigins(origins).WithExposedHeaders(Platform.CorrelationHeader, "Content-Disposition")));

var app = builder.Build();
// Behind a proxy every request appears to come from the proxy. Only the entry it appended itself is trusted.
if (config.GetValue<bool>("ForwardedHeaders:Enabled"))
{
    var forwarded = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto, ForwardLimit = 1 };
    forwarded.KnownIPNetworks.Clear();
    forwarded.KnownProxies.Clear();
    app.UseForwardedHeaders(forwarded);
}
app.UseCorrelationId();
app.UseCors();
app.UseExceptionHandler();
app.UseStatusCodePages();
if (!development) app.UseHsts();
if (development) { app.UseSwagger(); app.UseSwaggerUI(); }
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.UseConflictRetry();
app.MapControllers();
app.MapGet("/health", () => Results.Ok(new { status = "ok", service = "NestStay.Api" })).AllowAnonymous();
app.MapGet("/ready", async (NestStayDbContext db, CancellationToken cancellationToken) => await db.Database.CanConnectAsync(cancellationToken)
    ? Results.Ok(new { status = "ready" }) : Results.StatusCode(StatusCodes.Status503ServiceUnavailable)).AllowAnonymous();
var metrics = app.MapGet("/metrics", async (PerformanceMetrics recorded, NestStayDbContext db, ITenantContext caller, CancellationToken cancellationToken) =>
{
    // This is not a controller action, so the filters that ask for two-step verification do not run here.
    if (!development && !await db.Users.AnyAsync(u => u.Id == caller.UserId && u.TwoFactorEnabled && !u.MustChangePassword, cancellationToken)) return Results.StatusCode(StatusCodes.Status403Forbidden);
    using var process = Process.GetCurrentProcess();
    return Results.Ok(new
    {
        process = new { cpuMs = process.TotalProcessorTime.TotalMilliseconds, workingSetBytes = process.WorkingSet64, threadCount = process.Threads.Count },
        endpoints = recorded.Snapshot().Select(x => new { path = x.Path, count = x.Count, errors = x.Errors, averageMs = Math.Round(x.AverageMs, 2), maxMs = x.MaxMs })
    });
});
if (development) metrics.AllowAnonymous();
else metrics.RequireAuthorization(policy => policy.RequireRole("SuperAdmin"));

if (args.Contains("--migrate"))
{
    DatabaseStartup.GuardTools(true, config.GetValue<bool?>("Database:AutoMigrate"), localDatabase);
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<NestStayDbContext>().Database.MigrateAsync();
    return;
}
await app.Prepare(localDatabase);
app.Run();

public partial class Program;
