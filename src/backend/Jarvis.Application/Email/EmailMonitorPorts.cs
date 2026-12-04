using Jarvis.Contracts;

namespace Jarvis.Application.Email;

public enum EmailImportanceLevel
{
    Low,
    Normal,
    High,
    Urgent
}

public sealed record EmailImportanceCandidate(
    EmailProviderKind Provider,
    string MessageId,
    string Subject,
    string From,
    string? ReceivedAtUtc,
    string Snippet,
    IReadOnlyList<string> Labels);

public sealed record EmailImportanceDecision(
    EmailProviderKind Provider,
    string MessageId,
    EmailImportanceLevel Level,
    string Reason);

public sealed record EmailMonitorConfig(
    Guid UserId,
    bool Enabled,
    int IntervalMinutes,
    int MaxEmailsPerCheck,
    bool UseAiClassification,
    IReadOnlyList<string> VipSenders,
    IReadOnlyList<string> ImportantKeywords,
    long? LastCheckedAtMs,
    string? LastSummary,
    string? LastError,
    bool AutoMarkReadOnList = true);

public sealed record EmailMonitorAlertRecord(
    EmailProviderKind Provider,
    string MessageId,
    string Subject,
    string From,
    string? ReceivedAtUtc,
    EmailImportanceLevel Level,
    string Reason,
    string Title,
    string Body,
    string DedupKey);

public sealed record EmailMonitorSeenRecord(
    EmailProviderKind Provider,
    string MessageId,
    EmailImportanceLevel Level,
    bool Notified,
    string? Reason);

public sealed record EmailMonitorRuntimeOptions(
    int DefaultIntervalMinutes = 10,
    int LookbackHours = 24,
    int MaxNotificationsPerCycle = 5);

public interface IEmailImportanceClassifier
{
    Task<IReadOnlyList<EmailImportanceDecision>> ClassifyAsync(
        IReadOnlyList<EmailImportanceCandidate> candidates,
        IReadOnlyList<string> vipSenders,
        IReadOnlyList<string> importantKeywords,
        CancellationToken cancellationToken);
}

public interface IEmailMonitorStore
{
    Task<EmailMonitorConfig> GetOrCreateAsync(
        Guid userId,
        int defaultIntervalMinutes,
        CancellationToken cancellationToken);

    Task<EmailMonitorConfig> UpdateAsync(
        Guid userId,
        UpdateEmailMonitorRequest request,
        int defaultIntervalMinutes,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<Guid>> ListDueUserIdsAsync(
        long nowMs,
        int defaultIntervalMinutes,
        CancellationToken cancellationToken);

    Task<HashSet<string>> GetSeenMessageKeysAsync(
        Guid userId,
        EmailProviderKind provider,
        IReadOnlyList<string> externalMessageIds,
        CancellationToken cancellationToken);

    Task<IReadOnlyDictionary<string, Guid>> PersistScanOutcomeAsync(
        Guid userId,
        long checkedAtMs,
        string summary,
        string? errorMessage,
        IReadOnlyList<EmailMonitorSeenRecord> seenRecords,
        IReadOnlyList<EmailMonitorAlertRecord> alerts,
        CancellationToken cancellationToken);
}
