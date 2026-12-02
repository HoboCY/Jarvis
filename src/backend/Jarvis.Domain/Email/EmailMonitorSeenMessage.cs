namespace Jarvis.Domain.Email;

public sealed class EmailMonitorSeenMessage
{
    private EmailMonitorSeenMessage()
    {
    }

    private EmailMonitorSeenMessage(
        Guid id,
        Guid userId,
        EmailProvider provider,
        string externalMessageId,
        string importanceLevel,
        bool notified,
        string? reason,
        long firstSeenAtMs)
    {
        Id = id;
        UserId = userId;
        Provider = provider;
        ExternalMessageId = externalMessageId;
        ImportanceLevel = importanceLevel;
        Notified = notified;
        Reason = reason;
        FirstSeenAtMs = firstSeenAtMs;
    }

    public Guid Id { get; private set; }

    public Guid UserId { get; private set; }

    public EmailProvider Provider { get; private set; }

    public string ExternalMessageId { get; private set; } = string.Empty;

    public string ImportanceLevel { get; private set; } = "normal";

    public bool Notified { get; private set; }

    public string? Reason { get; private set; }

    public long FirstSeenAtMs { get; private set; }

    public static EmailMonitorSeenMessage Create(
        Guid id,
        Guid userId,
        EmailProvider provider,
        string externalMessageId,
        string importanceLevel,
        bool notified,
        string? reason,
        long nowMs)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(id, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(userId, Guid.Empty);
        ArgumentException.ThrowIfNullOrWhiteSpace(externalMessageId);
        ArgumentException.ThrowIfNullOrWhiteSpace(importanceLevel);

        var trimmedId = externalMessageId.Trim();
        var trimmedLevel = importanceLevel.Trim().ToLowerInvariant();
        var trimmedReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        if (trimmedReason is { Length: > 500 })
        {
            trimmedReason = trimmedReason[..500];
        }

        return new EmailMonitorSeenMessage(
            id,
            userId,
            provider,
            trimmedId.Length > 256 ? trimmedId[..256] : trimmedId,
            trimmedLevel.Length > 32 ? trimmedLevel[..32] : trimmedLevel,
            notified,
            trimmedReason,
            nowMs);
    }
}
