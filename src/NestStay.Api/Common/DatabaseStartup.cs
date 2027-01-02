using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Modules.Properties;
using NestStay.Api.Modules.Saas;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Common;

public static class DatabaseStartup
{
    // A hosted database is migrated only when that is asked for. Otherwise a developer's machine pointed at
    // production would change its schema simply by starting.
    public static async Task Prepare(this WebApplication app, bool localDatabase)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<NestStayDbContext>();
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("NestStay.Api.Database");
        var pending = (await db.Database.GetPendingMigrationsAsync()).ToList();
        if (pending.Count > 0)
        {
            // In production the name of the server says nothing: a database in the next container is the real one.
            if (!MayMigrate(app.Configuration.GetValue<bool?>("Database:AutoMigrate"), localDatabase && app.Environment.IsDevelopment()))
                throw new InvalidOperationException($"The database has {pending.Count} pending migration(s): {string.Join(", ", pending)}. "
                    + "Starting the app does not migrate it, so nothing was changed. Back it up, then run the app once with --migrate and Database__AutoMigrate=true.");
            logger.LogInformation("Applying {Count} migration(s): {Migrations}", pending.Count, string.Join(", ", pending));
            await db.Database.MigrateAsync();
        }
        if (app.Environment.IsDevelopment() && localDatabase) await DemoData.Seed(services);
        else if (app.Configuration.GetValue<bool>("DemoProvisioning:Enabled")) await SeedConfiguredDemo(app.Configuration, services);
        await EnsurePlatformAdmin(app.Configuration, services, logger);
        await SaasSetup.Prepare(db);
    }

    public static void GuardTools(bool designTime, bool? configured, bool localDatabase)
    {
        if (designTime && !MayMigrate(configured, localDatabase))
            throw new InvalidOperationException("The database in your settings is not local, so nothing was changed. For development, point ConnectionStrings__Default at a local database. To migrate a hosted one, back it up and set Database__AutoMigrate=true. See DEPLOYMENT_GUIDE.md.");
    }

    public static bool MayMigrate(bool? configured, bool localDatabase) => configured ?? localDatabase;

    static async Task SeedConfiguredDemo(IConfiguration config, IServiceProvider services)
    {
        string Required(string name) => config[$"DemoProvisioning:{name}"] is { } value && !string.IsNullOrWhiteSpace(value)
            ? value : throw new InvalidOperationException("Demo provisioning is enabled, but one or more DemoProvisioning credentials are missing.");
        string owner = Required("OwnerEmail"), resident = Required("ResidentEmail");
        if (owner.EndsWith(".local", StringComparison.OrdinalIgnoreCase) || resident.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            || string.Equals(owner, resident, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Cloud demo accounts require distinct, non-local email addresses.");
        await DemoData.Seed(services, owner, Required("OwnerPassword"), resident, Required("ResidentPassword"));
    }

    // Creates the first platform administrator from configuration. An existing account is never changed or promoted.
    static async Task EnsurePlatformAdmin(IConfiguration config, IServiceProvider services, ILogger logger)
    {
        var email = config["PlatformAdmin:Email"];
        var password = config["PlatformAdmin:Password"];
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password)) return;
        var users = services.GetRequiredService<UserManager<AppUser>>();
        var existing = await users.FindByEmailAsync(email);
        if (existing != null)
        {
            if (existing.Role != "SuperAdmin") throw new InvalidOperationException("PlatformAdmin__Email belongs to an existing account that is not a platform administrator.");
            return;
        }
        var db = services.GetRequiredService<NestStayDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var tenant = await db.Tenants.SingleOrDefaultAsync(t => t.Slug == "platform");
        if (tenant == null) { db.Tenants.Add(tenant = new Tenant { Name = "NestStay platform", Slug = "platform" }); await db.SaveChangesAsync(); }
        var created = await users.CreateAsync(new AppUser { UserName = email, Email = email, Name = "Platform administrator", Role = "SuperAdmin", TenantId = tenant.Id, EmailConfirmed = true }, password);
        if (!created.Succeeded) throw new InvalidOperationException(string.Join("; ", created.Errors.Select(e => e.Description)));
        await transaction.CommitAsync();
        logger.LogInformation("Platform administrator created");
    }
}

// Demo workspace with published passwords. Only ever created in a local or explicitly configured demo database.
public static class DemoData
{
    public static async Task Seed(IServiceProvider services, string ownerEmail = "owner@neststay.local", string ownerPassword = "NestStay@123",
        string residentEmail = "resident@neststay.local", string residentPassword = "Resident@123")
    {
        var db = services.GetRequiredService<NestStayDbContext>();
        var users = services.GetRequiredService<UserManager<AppUser>>();
        async Task Create(AppUser user, string password)
        {
            var result = await users.CreateAsync(user, password);
            if (!result.Succeeded) throw new InvalidOperationException(string.Join(';', result.Errors.Select(x => x.Description)));
        }

        if (!await db.Tenants.AnyAsync(t => t.Slug != "platform"))
        {
            var tenant = new Tenant { Name = "NestStay Hyderabad Demo", Slug = "neststay-demo" };
            db.Tenants.Add(tenant);
            await db.SaveChangesAsync();
            await Create(new AppUser { UserName = ownerEmail, Email = ownerEmail, Name = "Ravi Kumar", Role = "Owner", TenantId = tenant.Id, EmailConfirmed = true }, ownerPassword);
            var property = new Property { TenantId = tenant.Id, Name = "NestStay Gachibowli", Location = "Gachibowli, Hyderabad", Gender = "Co-living" };
            db.Properties.Add(property);
            await db.SaveChangesAsync();
            db.Rooms.AddRange(
                new Room { TenantId = tenant.Id, PropertyId = property.Id, Number = "101", Floor = 1, Capacity = 3, Rent = 9500, IsAc = true },
                new Room { TenantId = tenant.Id, PropertyId = property.Id, Number = "102", Floor = 1, Capacity = 2, Rent = 8500, IsAc = false });
            await db.SaveChangesAsync();
        }
        var tenantId = await db.Tenants.Where(x => x.Slug == "neststay-demo").Select(x => x.Id).FirstOrDefaultAsync();
        if (tenantId == 0) return;

        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        var resident = await db.Residents.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Email == residentEmail);
        if (resident is null)
        {
            var rooms = await db.Rooms.IgnoreQueryFilters().Where(x => x.TenantId == tenantId && !x.IsArchived && !x.Property!.IsArchived).OrderBy(x => x.Id).ToListAsync();
            var taken = await db.Residents.IgnoreQueryFilters().Where(x => x.TenantId == tenantId && x.Status == "Active").Select(x => new { x.RoomId, x.Bed }).ToListAsync();
            var held = await db.BedHolds.IgnoreQueryFilters().Where(h => h.TenantId == tenantId).Select(h => new { h.RoomId, h.Bed }).ToListAsync();
            var (room, bed) = (from candidate in rooms
                               from number in Enumerable.Range(1, candidate.Capacity)
                               where !taken.Any(x => x.RoomId == candidate.Id && x.Bed == number) && !held.Any(h => h.RoomId == candidate.Id && h.Bed == number)
                               select (candidate, number)).FirstOrDefault();
            if (room == null)
            {
                var property = await db.Properties.IgnoreQueryFilters().FirstAsync(p => p.TenantId == tenantId && !p.IsArchived);
                db.Rooms.Add(room = new Room { PropertyId = property.Id, TenantId = tenantId, Number = "Demo-" + Guid.NewGuid().ToString("N")[..8], Capacity = 1, Rent = 8500 });
                await db.SaveChangesAsync();
            }
            resident = new Resident
            {
                TenantId = tenantId, Name = "Demo Resident", Email = residentEmail, Phone = "9000000001", RoomId = room.Id, Bed = Math.Max(1, bed),
                JoinedOn = DateOnly.FromDateTime(DateTime.UtcNow.AddMonths(-1)), Rent = room.Rent, Deposit = 15000, Status = "Active"
            };
            db.Residents.Add(resident);
            await db.SaveChangesAsync();
            db.StartStay(resident, resident.JoinedOn, "Admitted");
            db.Invoices.Add(new Invoice { TenantId = tenantId, ResidentId = resident.Id, Month = resident.JoinedOn.ToString("yyyy-MM"), DueDate = resident.JoinedOn, Amount = resident.Rent });
            await db.SaveChangesAsync();
        }
        var account = await users.Users.SingleOrDefaultAsync(x => x.Email == residentEmail);
        if (account is null)
            await Create(new AppUser { UserName = residentEmail, Email = residentEmail, Name = resident.Name, Role = "Resident", TenantId = tenantId, ResidentId = resident.Id, PhoneNumber = resident.Phone, EmailConfirmed = true, MustChangePassword = true }, residentPassword);
        else if (account.ResidentId != resident.Id || account.TenantId != tenantId || account.Role != "Resident")
            throw new InvalidOperationException("Demo identity conflict");
        await transaction.CommitAsync();
    }
}
