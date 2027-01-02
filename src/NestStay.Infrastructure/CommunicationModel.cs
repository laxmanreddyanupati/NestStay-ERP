using Microsoft.EntityFrameworkCore;
using NestStay.Domain;

namespace NestStay.Infrastructure;

public sealed partial class NestStayDbContext
{
    private void ConfigureCommunications(ModelBuilder b)
    {
        var templates = b.Entity<CommunicationTemplate>();
        templates.HasQueryFilter(x => x.TenantId == tenant.TenantId);
        templates.Property(x => x.Key).HasMaxLength(40);
        templates.Property(x => x.Subject).HasMaxLength(120);
        templates.Property(x => x.Body).HasMaxLength(800);
        templates.Property(x => x.Channels).HasMaxLength(48);
        templates.Property(x => x.Fallback).HasMaxLength(16);
        templates.HasIndex(x => new { x.TenantId, x.ScopeProperty, x.Key }).IsUnique();

        var prefs = b.Entity<CommunicationPreference>();
        prefs.HasQueryFilter(x => x.TenantId == tenant.TenantId);
        prefs.HasIndex(x => new { x.TenantId, x.UserId }).IsUnique();
        prefs.Property(x => x.TimeZone).HasMaxLength(80);
        prefs.Property(x => x.ConsentedPhone).HasMaxLength(16);

        var delivery = b.Entity<NotificationDelivery>();
        delivery.Property(x => x.Template).HasMaxLength(40);
        delivery.Property(x => x.Page).HasMaxLength(40);
        delivery.Property(x => x.ProviderId).HasMaxLength(256);
        delivery.Property(x => x.Fallback).HasMaxLength(16);
        delivery.Property(x => x.GroupKey).HasMaxLength(64);
        delivery.HasIndex(x => new { x.Channel, x.ProviderId });
        delivery.HasIndex(x => new { x.TenantId, x.GroupKey });
    }
}
