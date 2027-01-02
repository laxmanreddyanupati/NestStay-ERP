using Microsoft.EntityFrameworkCore;
using NestStay.Domain;

namespace NestStay.Infrastructure;

public static class PushModel
{
    public static void ConfigurePush(this ModelBuilder model)
    {
        var device = model.Entity<PushDevice>();
        device.HasIndex(d => new { d.TenantId, d.UserId, d.SessionId }).IsUnique();
        device.Property(d => d.EndpointHash).HasMaxLength(64);
        device.HasIndex(d => d.EndpointHash).IsUnique();
        device.HasOne<AppUser>().WithMany().HasForeignKey(d => d.UserId).OnDelete(DeleteBehavior.Restrict);
    }

    public static Task<int> RevokePush(this IQueryable<PushDevice> devices, CancellationToken ct = default) =>
        devices.Where(d => d.ProtectedEndpoint != null).ExecuteUpdateAsync(set => set
            .SetProperty(d => d.ProtectedEndpoint, (string?)null)
            .SetProperty(d => d.EndpointHash, (string?)null), ct);
}
