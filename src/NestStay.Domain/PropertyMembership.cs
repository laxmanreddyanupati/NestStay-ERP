namespace NestStay.Domain;

public sealed class PropertyMembership : TenantEntity
{
    public int UserId { get; set; }
    public int PropertyId { get; set; }
    // Limits the modules this person may use at this property. Empty means everything their role allows.
    public string Modules { get; set; } = "";
}
