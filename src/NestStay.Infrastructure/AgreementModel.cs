using Microsoft.EntityFrameworkCore;
using NestStay.Domain;

namespace NestStay.Infrastructure;

public sealed partial class NestStayDbContext
{
    private void ConfigureAgreements(ModelBuilder b)
    {
        // New workflows are private to owners and the particular resident, including after a move.
        var templates = b.Entity<AgreementTemplate>();
        templates.HasQueryFilter(x => x.TenantId == tenant.TenantId && !RestrictProperties && tenant.Role != "Resident");
        templates.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        templates.HasIndex(x => new { x.TenantId, x.PropertyId }).IsUnique();
        templates.Property(x => x.Terms).HasMaxLength(6000);
        templates.Property(x => x.Rules).HasMaxLength(3000);

        var agreements = b.Entity<RentalAgreement>();
        agreements.HasQueryFilter(x => x.TenantId == tenant.TenantId && !RestrictProperties && (tenant.Role != "Resident" ||
            Users.Any(u => u.TenantId == tenant.TenantId && u.Id == tenant.UserId && !u.MustChangePassword && u.ResidentId == x.ResidentId)));
        agreements.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        agreements.HasOne<Resident>().WithMany().HasForeignKey(x => x.ResidentId).OnDelete(DeleteBehavior.Restrict);
        agreements.HasOne<ResidentDocument>().WithMany().HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Restrict);
        agreements.HasIndex(x => new { x.TenantId, x.ResidentId, x.Version }).IsUnique();
        agreements.HasIndex(x => new { x.TenantId, x.DocumentId }).IsUnique();
        agreements.HasIndex(x => new { x.TenantId, x.PropertyId, x.Status, x.EndsOn });
        agreements.Property(x => x.Status).HasMaxLength(32);

        var checks = b.Entity<IdentityReview>();
        checks.HasQueryFilter(x => x.TenantId == tenant.TenantId && !RestrictProperties && (tenant.Role != "Resident" ||
            Users.Any(u => u.TenantId == tenant.TenantId && u.Id == tenant.UserId && !u.MustChangePassword && u.ResidentId == x.ResidentId)));
        checks.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        checks.HasOne<Resident>().WithMany().HasForeignKey(x => x.ResidentId).OnDelete(DeleteBehavior.Restrict);
        checks.HasOne<ResidentDocument>().WithMany().HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Restrict);
        checks.HasIndex(x => new { x.TenantId, x.ResidentId, x.Id });
        checks.HasIndex(x => x.Reference).IsUnique();
        checks.Property(x => x.Status).HasMaxLength(32);
        checks.Property(x => x.Consent).HasMaxLength(500);
        checks.Property(x => x.Method).HasMaxLength(80);
    }
}
