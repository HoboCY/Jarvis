namespace Jarvis.Contracts;

public sealed record ReminderItemResponse(
    Guid Id,
    string Title,
    string? Detail,
    long? DueAtMs,
    string SourceKind,
    string? SourceRef,
    string Status,
    string LastReminderStage,
    long? LastRemindedAtMs,
    long CreatedAtMs,
    long UpdatedAtMs,
    long? CompletedAtMs);

public sealed record ReminderListResponse(IReadOnlyList<ReminderItemResponse> Items);

public sealed record UpsertReminderRequest(
    string Title,
    string? Detail = null,
    string? DueAt = null,
    long? DueAtMs = null,
    string? SourceKind = null,
    string? SourceRef = null,
    bool SuppressCurrentStageNotification = true);

public sealed record UpsertReminderResponse(
    ReminderItemResponse Reminder,
    bool Created,
    bool AlreadyResolved);

public sealed record RunDueRemindersResponse(
    int CheckedCount,
    int NotificationsCreated);
