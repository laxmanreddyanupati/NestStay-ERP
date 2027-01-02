using System.Text.Json.Serialization;

namespace NestStay.Domain;

// A subscription belongs to one sign-in. Revocation erases the capability, preserving its audit trail.
public sealed class PushDevice : TenantEntity
{
    public int UserId { get; set; }
    public Guid SessionId { get; set; }
    [JsonIgnore] public string? EndpointHash { get; set; }
    [JsonIgnore] public string? ProtectedEndpoint { get; set; }
    public DateTimeOffset? LastAcceptedAt { get; set; }
}
