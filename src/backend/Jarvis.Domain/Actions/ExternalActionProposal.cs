namespace Jarvis.Domain.Actions;

public enum ExternalActionStatus
{
    Pending,
    Approved,
    Executing,
    Succeeded,
    Failed,
    Rejected
}

public sealed class ExternalActionProposal
{
    private ExternalActionProposal()
    {
    }

    private ExternalActionProposal(
        Guid id,
        Guid userId,
        Guid? conversationId,
        string actionKind,
        string provider,
        string summary,
        string payloadJson,
        string? createdByTurnKey,
        long createdAtMs)
    {
        Id = id;
        UserId = userId;
        ConversationId = conversationId;
        ActionKind = actionKind;
        Provider = provider;
        Summary = summary;
        PayloadJson = payloadJson;
        CreatedByTurnKey = createdByTurnKey;
        Status = ExternalActionStatus.Pending;
        CreatedAtMs = createdAtMs;
        UpdatedAtMs = createdAtMs;
    }

    public Guid Id { get; private set; }

    public Guid UserId { get; private set; }

    public Guid? ConversationId { get; private set; }

    public string ActionKind { get; private set; } = string.Empty;

    public string Provider { get; private set; } = string.Empty;

    public string Summary { get; private set; } = string.Empty;

    public string PayloadJson { get; private set; } = "{}";

    public string? CreatedByTurnKey { get; private set; }

    public ExternalActionStatus Status { get; private set; }

    public string? ResultSummary { get; private set; }

    public string? ErrorMessage { get; private set; }

    public long CreatedAtMs { get; private set; }

    public long UpdatedAtMs { get; private set; }

    public long? DecidedAtMs { get; private set; }

    public long? ExecutedAtMs { get; private set; }

    public long Version { get; private set; }

    public static ExternalActionProposal Create(
        Guid id,
        Guid userId,
        Guid? conversationId,
        string actionKind,
        string provider,
        string summary,
        string payloadJson,
        string? createdByTurnKey,
        long nowMs)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(id, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(userId, Guid.Empty);
        ArgumentException.ThrowIfNullOrWhiteSpace(actionKind);
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(summary);
        ArgumentException.ThrowIfNullOrWhiteSpace(payloadJson);
        ArgumentOutOfRangeException.ThrowIfNegative(nowMs);

        var trimmedKind = actionKind.Trim();
        var trimmedProvider = provider.Trim();
        var trimmedSummary = summary.Trim();
        var trimmedTurnKey = string.IsNullOrWhiteSpace(createdByTurnKey) ? null : createdByTurnKey.Trim();

        if (trimmedKind.Length > 64)
        {
            trimmedKind = trimmedKind[..64];
        }

        if (trimmedProvider.Length > 32)
        {
            trimmedProvider = trimmedProvider[..32];
        }

        if (trimmedSummary.Length > 500)
        {
            trimmedSummary = trimmedSummary[..500];
        }

        if (trimmedTurnKey is { Length: > 200 })
        {
            trimmedTurnKey = trimmedTurnKey[..200];
        }

        return new ExternalActionProposal(
            id,
            userId,
            conversationId is Guid cid && cid != Guid.Empty ? cid : null,
            trimmedKind,
            trimmedProvider,
            trimmedSummary,
            payloadJson,
            trimmedTurnKey,
            nowMs);
    }

    public bool MarkExecuting(long nowMs)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(nowMs);
        if (Status != ExternalActionStatus.Pending)
        {
            return false;
        }

        Status = ExternalActionStatus.Executing;
        DecidedAtMs = nowMs;
        UpdatedAtMs = nowMs;
        return true;
    }

    public bool MarkSucceeded(string? resultSummary, long nowMs)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(nowMs);
        if (Status != ExternalActionStatus.Executing)
        {
            return false;
        }

        Status = ExternalActionStatus.Succeeded;
        ResultSummary = Truncate(resultSummary, 2_000);
        ErrorMessage = null;
        ExecutedAtMs = nowMs;
        UpdatedAtMs = nowMs;
        return true;
    }

    public bool MarkFailed(string? errorMessage, long nowMs)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(nowMs);
        if (Status != ExternalActionStatus.Executing)
        {
            return false;
        }

        Status = ExternalActionStatus.Failed;
        ErrorMessage = Truncate(string.IsNullOrWhiteSpace(errorMessage) ? "External action execution failed." : errorMessage, 2_000);
        ExecutedAtMs = nowMs;
        UpdatedAtMs = nowMs;
        return true;
    }

    public bool MarkRejected(long nowMs)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(nowMs);
        if (Status != ExternalActionStatus.Pending)
        {
            return false;
        }

        Status = ExternalActionStatus.Rejected;
        DecidedAtMs = nowMs;
        UpdatedAtMs = nowMs;
        return true;
    }

    private static string? Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }
}
