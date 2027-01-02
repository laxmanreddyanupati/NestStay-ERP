namespace NestStay.Domain;

// Per-workspace preference for a scheduled automation. No row means disabled.
public sealed class AutomationSetting : TenantEntity
{
    public string Key { get; set; } = "";
    public bool Enabled { get; set; }
    public int DueDay { get; set; } = 5;
    // Zero denotes a workspace configuration. A nonzero value is an authorized property.
    public int ScopeId { get; set; }
    public string TimeZone { get; set; } = "Asia/Kolkata";
    public int RunMinute { get; set; }
    public DateTimeOffset? EnabledAt { get; set; }
    public int RunHour { get; set; } = 6;
    public string OptionsJson { get; set; } = "{}";
}

// Execution history. (TenantId, ScopeId, Key, PeriodKey) is unique, which makes each period run at most once.
public sealed class AutomationRun : TenantEntity
{
    public string Key { get; set; } = "";
    public int ScopeId { get; set; }
    public bool Manual { get; set; }
    public string PeriodKey { get; set; } = "";
    public string Status { get; set; } = "Pending";
    public int Attempts { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public DateTimeOffset? NextAttemptAt { get; set; }
    public string Summary { get; set; } = "";
    // How many things this run dealt with. Zero for a run that looked and found nothing to do.
    public int Handled { get; set; }
}

public sealed class Notification : TenantEntity
{
    public string Category { get; set; } = "";
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public DateTimeOffset? ReadAt { get; set; }
    // Null is for the owners. Otherwise only this person sees it.
    public int? UserId { get; set; }
    // The screen it is about.
    public string Page { get; set; } = "";
}

public sealed class OtpChallenge
{
    public int Id { get; set; }
    public int UserId { get; set; }
    // "SignIn", or "Phone" for a code sent to a new number that the resident wants to use.
    public string Purpose { get; set; } = "SignIn";
    public string Target { get; set; } = "";
    public string CodeHash { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? ConsumedAt { get; set; }
    public int Attempts { get; set; }
}

// Immutable source references prevent a later scan or retried window from notifying twice.
public sealed class ProcessedEvent : TenantEntity
{
    public string Key { get; set; } = "";
    public int SourceId { get; set; }
}
