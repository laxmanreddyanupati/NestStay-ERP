namespace NestStay.Domain;

public sealed class PropertyMembership : TenantEntity
{
    public int UserId { get; set; }
    public int PropertyId { get; set; }
}
