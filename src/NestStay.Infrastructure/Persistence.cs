using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using NestStay.Application;
using NestStay.Domain;

namespace NestStay.Infrastructure;
public sealed class NestStayDbContext(DbContextOptions<NestStayDbContext> options, ITenantContext tenant) : IdentityDbContext<AppUser,IdentityRole<int>,int,IdentityUserClaim<int>,IdentityUserRole<int>,IdentityUserLogin<int>,IdentityRoleClaim<int>,IdentityUserToken<int>>(options)
{
    public DbSet<Tenant> Tenants => Set<Tenant>(); public DbSet<DepositEntry> Ledger => Set<DepositEntry>(); public DbSet<Property> Properties => Set<Property>(); public DbSet<Room> Rooms => Set<Room>(); public DbSet<Resident> Residents => Set<Resident>(); public DbSet<Invoice> Invoices => Set<Invoice>(); public DbSet<Payment> Payments => Set<Payment>(); public DbSet<OperationalRecord> Records => Set<OperationalRecord>(); public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>(); public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();
    public DbSet<BedHold> BedHolds => Set<BedHold>(); public DbSet<ResidentDocument> ResidentDocuments => Set<ResidentDocument>();
    public DbSet<BedEvent> BedEvents => Set<BedEvent>();
    public DbSet<PropertyMembership> PropertyMemberships => Set<PropertyMembership>();
    public DbSet<PropertyPhoto> PropertyPhotos => Set<PropertyPhoto>();
    private bool RestrictProperties => tenant.Role is not ("Owner" or "SuperAdmin" or "Resident" or "");
    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);
        b.Entity<PropertyPhoto>().HasQueryFilter(x => x.TenantId == tenant.TenantId && Properties.Any(p => p.Id == x.PropertyId));
        b.Entity<PropertyPhoto>().HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<PropertyPhoto>().Property(x => x.Kind).HasMaxLength(16);
        b.Entity<PropertyPhoto>().Property(x => x.Caption).HasMaxLength(120);
        b.Entity<PropertyPhoto>().HasIndex(x => new { x.TenantId, x.PropertyId, x.Kind, x.TargetId });
        b.Entity<OperationalRecord>().HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<OperationalRecord>().HasIndex(x => new { x.TenantId, x.PropertyId });
        b.Entity<OperationalRecord>().HasIndex(x => new { x.TenantId, x.Module, x.Status, x.RecordDate });
        b.Entity<OperationalRecord>().HasIndex(x => new { x.TenantId, x.ResidentId, x.Module, x.Status });
        b.Entity<Payment>().HasIndex(x => new { x.TenantId, x.InvoiceId });
        b.Entity<Payment>().HasIndex(x => new { x.TenantId, x.PaidOn });
        b.Entity<Resident>().HasIndex(x => new { x.TenantId, x.Status, x.JoinedOn });
        b.Entity<RefreshToken>().HasIndex(x => x.TokenHash).IsUnique();
        b.Entity<RefreshToken>().HasIndex(x => new { x.UserId, x.RevokedAt });
        b.Entity<PropertyMembership>().HasQueryFilter(x => x.TenantId == tenant.TenantId);
        b.Entity<PropertyMembership>().HasIndex(x => new { x.TenantId, x.UserId, x.PropertyId }).IsUnique();
        b.Entity<PropertyMembership>().HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<PropertyMembership>().HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<Room>().Property(x => x.Side).HasDefaultValue("Auto");
        b.Entity<Room>().Property(x => x.Layout).HasDefaultValue("Auto");
        b.Entity<Room>().Property(x => x.PhotosJson).HasDefaultValue("[]");
        b.Entity<BedHold>().HasQueryFilter(x => x.TenantId == tenant.TenantId);
        b.Entity<BedHold>().HasIndex(x => new { x.TenantId, x.RoomId, x.Bed }).IsUnique();
        b.Entity<BedHold>().HasOne<Room>().WithMany().HasForeignKey(x => x.RoomId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<BedEvent>().HasQueryFilter(x => x.TenantId == tenant.TenantId);
        b.Entity<BedEvent>().HasIndex(x => new { x.TenantId, x.RoomId, x.Id });
        b.Entity<BedEvent>().HasOne<Room>().WithMany().HasForeignKey(x => x.RoomId).OnDelete(DeleteBehavior.Restrict);
 b.Entity<DepositEntry>().HasQueryFilter(x=>x.TenantId==tenant.TenantId);
 b.Entity<DepositEntry>().HasOne<Resident>().WithMany().HasForeignKey(x=>x.ResidentId).OnDelete(DeleteBehavior.Restrict);
 b.Entity<DepositEntry>().Property(x=>x.Amount).HasPrecision(18,2);
 b.Entity<Resident>().Property(x=>x.ApplyRent).HasPrecision(18,2);
 b.Entity<Resident>().Property(x=>x.Damage).HasPrecision(18,2);
 b.Entity<RefreshToken>().Property(x=>x.RevokedAt).IsConcurrencyToken();
  b.Ignore<IdentityPasskeyData>();
        b.Entity<Room>().Property(x=>x.Rent).HasPrecision(18,2); b.Entity<Resident>().Property(x=>x.Rent).HasPrecision(18,2); b.Entity<Resident>().Property(x=>x.Deposit).HasPrecision(18,2); b.Entity<Resident>().Property(x=>x.Refund).HasPrecision(18,2); b.Entity<Invoice>().Property(x=>x.Amount).HasPrecision(18,2); b.Entity<Payment>().Property(x=>x.Amount).HasPrecision(18,2);
        b.Entity<Tenant>().HasIndex(x=>x.Slug).IsUnique(); b.Entity<AppUser>().HasIndex(x=>new{x.TenantId,x.Email}).IsUnique(); b.Entity<Property>().HasIndex(x=>new{x.TenantId,x.Name}).IsUnique(); b.Entity<Room>().HasIndex(x=>new{x.TenantId,x.PropertyId,x.Number}).IsUnique(); b.Entity<Invoice>().HasIndex(x=>new{x.TenantId,x.ResidentId,x.Month}).IsUnique(); b.Entity<Resident>().HasIndex(x=>new{x.TenantId,x.RoomId,x.Bed}).IsUnique().HasFilter(Database.IsNpgsql()?"\"Status\" = 'Active' AND \"RoomId\" IS NOT NULL AND \"Bed\" IS NOT NULL":"[Status] = 'Active' AND [RoomId] IS NOT NULL AND [Bed] IS NOT NULL");
        b.Entity<AppUser>().HasOne(x=>x.Resident).WithOne(x=>x.User).HasForeignKey<AppUser>(x=>x.ResidentId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<ResidentDocument>().HasOne(x=>x.Resident).WithMany().HasForeignKey(x=>x.ResidentId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<ResidentDocument>().HasIndex(x=>new{x.TenantId,x.ResidentId,x.DocumentType,x.IsCurrent});
        b.Entity<ResidentDocument>().Property(x=>x.Content).HasColumnType(Database.IsNpgsql()?"bytea":"varbinary(max)");
        b.Entity<Property>().HasQueryFilter(x=>x.TenantId==tenant.TenantId); b.Entity<Room>().HasQueryFilter(x=>x.TenantId==tenant.TenantId); b.Entity<Resident>().HasQueryFilter(x=>x.TenantId==tenant.TenantId); b.Entity<Invoice>().HasQueryFilter(x=>x.TenantId==tenant.TenantId); b.Entity<Payment>().HasQueryFilter(x=>x.TenantId==tenant.TenantId); b.Entity<OperationalRecord>().HasQueryFilter(x=>x.TenantId==tenant.TenantId); b.Entity<AuditEntry>().HasQueryFilter(x=>x.TenantId==tenant.TenantId);
        b.Entity<Property>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || PropertyMemberships.Any(m => m.UserId == tenant.UserId && m.PropertyId == x.Id)));
        b.Entity<Room>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Properties.Any(p => p.Id == x.PropertyId)));
        b.Entity<Resident>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Rooms.Any(r => r.Id == x.RoomId)));
        b.Entity<Invoice>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Residents.Any(r => r.Id == x.ResidentId)));
        b.Entity<Payment>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Invoices.Any(i => i.Id == x.InvoiceId)));
        b.Entity<DepositEntry>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Residents.Any(r => r.Id == x.ResidentId)));
        b.Entity<OperationalRecord>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || x.PropertyId != null && Properties.Any(p => p.Id == x.PropertyId) || x.PropertyId == null && Residents.Any(r => r.Id == x.ResidentId)));
        b.Entity<ResidentDocument>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Residents.Any(r => r.Id == x.ResidentId)));
        b.Entity<BedHold>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Rooms.Any(r => r.Id == x.RoomId)));
        b.Entity<BedEvent>().HasQueryFilter(x => x.TenantId == tenant.TenantId && (!RestrictProperties || Rooms.Any(r => r.Id == x.RoomId)));
        foreach(var entity in b.Model.GetEntityTypes().Where(x=>typeof(TenantEntity).IsAssignableFrom(x.ClrType))) entity.FindProperty(nameof(TenantEntity.CreatedAt))!.SetDefaultValueSql(Database.IsNpgsql()?"CURRENT_TIMESTAMP":"SYSUTCDATETIME()");
    }
    public override int SaveChanges(){ApplyTenant();return base.SaveChanges();} public override Task<int> SaveChangesAsync(CancellationToken ct=default){ApplyTenant();return base.SaveChangesAsync(ct);} void ApplyTenant(){foreach(var e in ChangeTracker.Entries<TenantEntity>().Where(x=>x.State==EntityState.Added)){if(tenant.TenantId>0)e.Entity.TenantId=tenant.TenantId;if(e.Entity.TenantId==0)throw new InvalidOperationException("Tenant context is required.");}}
}
public sealed class TenantContext(IHttpContextAccessor accessor) : ITenantContext { public int TenantId=>int.TryParse(accessor.HttpContext?.User.FindFirst("tenant_id")?.Value,out var id)?id:0; public int UserId=>int.TryParse(accessor.HttpContext?.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value,out var id)?id:0; public string Role=>accessor.HttpContext?.User.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value??accessor.HttpContext?.User.FindFirst("role")?.Value??""; }
