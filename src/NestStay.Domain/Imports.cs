namespace NestStay.Domain;

public sealed class ImportBatch : TenantEntity
{
    public string Kind { get; set; } = "";
    public string FileName { get; set; } = "";
    public string FileHash { get; set; } = "";
    // Uploaded, Completed or Discarded.
    public string Status { get; set; } = "Uploaded";
    public string HeadersJson { get; set; } = "[]";
    public string RowsJson { get; set; } = "[]";
    public string MappingJson { get; set; } = "{}";
    public string ErrorsJson { get; set; } = "[]";
    public int RowCount { get; set; }
    public int Imported { get; set; }
    public int Skipped { get; set; }
    public int Failed { get; set; }
    public int? UserId { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
}
