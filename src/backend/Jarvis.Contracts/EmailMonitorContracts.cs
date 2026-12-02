namespace Jarvis.Contracts;

public sealed record EmailMonitorSettingsResponse(
    bool Enabled,
    int IntervalMinutes,
    int MaxEmailsPerCheck,
    bool UseAiClassification,
    IReadOnlyList<string> VipSenders,
    IReadOnlyList<string> ImportantKeywords,
    long? LastCheckedAtMs,
    string? LastSummary,
    string? LastError,
    int ConnectedAccountCount);

public sealed record UpdateEmailMonitorRequest(
    bool Enabled,
    int IntervalMinutes,
    int MaxEmailsPerCheck,
    bool UseAiClassification,
    IReadOnlyList<string>? VipSenders = null,
    IReadOnlyList<string>? ImportantKeywords = null);

public sealed record ImportantEmailAlertItem(
    EmailProviderValue Provider,
    string MessageId,
    string Subject,
    string From,
    string? ReceivedAtUtc,
    string ImportanceLevel,
    string Reason,
    Guid? NotificationId);

public sealed record RunEmailMonitorResponse(
    int CheckedAccounts,
    int ScannedCount,
    int UnseenCount,
    int ImportantCount,
    int NotificationsCreated,
    long CheckedAtMs,
    string Summary,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<ImportantEmailAlertItem> Alerts);
