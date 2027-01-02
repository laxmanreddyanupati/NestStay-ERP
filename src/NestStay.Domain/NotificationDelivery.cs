namespace NestStay.Domain;

// Outbound message queue. DedupeKey is unique per workspace, so a message is queued at most once.
public sealed class NotificationDelivery : TenantEntity
{
    public string Channel { get; set; } = "";
    public string Recipient { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Body { get; set; } = "";
    // Sent means accepted by the provider. Only a verified provider callback marks Delivered or Read.
    public string Status { get; set; } = "Queued";
    public int Attempts { get; set; }
    public DateTimeOffset NextAttemptAt { get; set; }
    public DateTimeOffset? SentAt { get; set; }
    public string Error { get; set; } = "";
    public string DedupeKey { get; set; } = "";
    public int? PropertyId { get; set; }
    public int? UserId { get; set; }
    public string? Template { get; set; }
    public string? Page { get; set; }
    public string? ProviderId { get; set; }
    public string? ParametersJson { get; set; }
    public string? Fallback { get; set; }
    public string? GroupKey { get; set; }
    public DateTimeOffset? LastEventAt { get; set; }
}

public sealed class CommunicationTemplate : TenantEntity
{
    // Zero is the workspace default. A property's own row takes precedence.
    public int ScopeProperty { get; set; }
    public string Key { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Body { get; set; } = "";
    public string Channels { get; set; } = "InApp,Email,WhatsApp,SMS,Push";
    public string Fallback { get; set; } = "";
}

public sealed class CommunicationPreference : TenantEntity
{
    public int UserId { get; set; }
    public bool Email { get; set; } = true;
    public bool Push { get; set; } = true;
    public bool WhatsApp { get; set; }
    public bool Sms { get; set; }
    public string? ConsentedPhone { get; set; }
    public int? QuietStart { get; set; }
    public int? QuietEnd { get; set; }
    public string TimeZone { get; set; } = "Asia/Kolkata";
}
