namespace NotificationService.Domain;

public enum NotificationStatus
{
    Pending = 0,
    Sent = 1,
    Failed = 2,
    PermanentFailure = 3
}

public sealed class NotificationTemplate
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string TemplateKey { get; set; } = string.Empty;
    public int Version { get; set; } = 1;
    public string Subject { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
}

public sealed class NotificationMessage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid EventId { get; set; }
    public string RecipientUserId { get; set; } = string.Empty;
    public string Channel { get; set; } = "Email";
    public NotificationStatus Status { get; set; } = NotificationStatus.Pending;
    public int Attempts { get; set; }
    public DateTimeOffset? NextAttemptAtUtc { get; set; }
    public DateTimeOffset? SentAtUtc { get; set; }
    public string? ProviderMessageId { get; set; }
    public string Subject { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public bool IsRead { get; set; }
}
