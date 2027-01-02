namespace NestStay.Domain;

// A stored file that belongs to another row, such as a complaint, an expense, an asset or a vendor's bill.
// Always authorize through the owner before returning one.
public sealed class Attachment : TenantEntity
{
    public string OwnerType { get; set; } = "";
    public int OwnerId { get; set; }
    public string FileName { get; set; } = "";
    public string ContentType { get; set; } = "";
    public long SizeBytes { get; set; }
    // Null means the bytes are in Content.
    public string? StorageKey { get; set; }
    public byte[] Content { get; set; } = [];
    public int? UploadedByUserId { get; set; }
    // Before or After, for photos of work.
    public string Stage { get; set; } = "";
}
