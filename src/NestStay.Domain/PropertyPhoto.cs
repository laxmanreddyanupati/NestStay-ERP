namespace NestStay.Domain;

public sealed class PropertyPhoto : TenantEntity
{
    public int PropertyId { get; set; }
    public string Kind { get; set; } = "";
    public int? TargetId { get; set; }
    public string Caption { get; set; } = "";
    public byte[] Jpeg { get; set; } = [];
}
