namespace NestStay.Domain;

public sealed class PropertyPhoto : TenantEntity
{
    public int PropertyId { get; set; }
    public string Kind { get; set; } = "";
    public int? TargetId { get; set; }
    // Shown on the property's public page. Off until the owner approves the photo for it.
    public bool IsPublic { get; set; }
    public string Caption { get; set; } = "";
    // Null means the bytes are in Jpeg.
    public string? StorageKey { get; set; }
    public byte[] Jpeg { get; set; } = [];
    public long SizeBytes { get; set; }
}
