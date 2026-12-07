namespace Jarvis.Domain.Reminders;

public enum ReminderStatus
{
    Pending = 0,
    Completed = 1,
    Dismissed = 2
}

public enum ReminderStage
{
    None = 0,
    ThreeDaysBefore = 1,
    OneDayBefore = 2,
    DueDay = 3
}

public static class ReminderSchedule
{
    public const long ThreeDaysMs = 72L * 60 * 60 * 1000;
    public const long OneDayMs = 24L * 60 * 60 * 1000;
    public const long OverdueGraceMs = 72L * 60 * 60 * 1000;

    public static ReminderStage ResolveCurrentStage(long? dueAtMs, long nowMs)
    {
        if (!dueAtMs.HasValue)
        {
            return ReminderStage.None;
        }

        var remaining = dueAtMs.Value - nowMs;
        if (remaining > ThreeDaysMs)
        {
            return ReminderStage.None;
        }

        if (remaining > OneDayMs)
        {
            return ReminderStage.ThreeDaysBefore;
        }

        if (remaining > 0)
        {
            return ReminderStage.OneDayBefore;
        }

        return remaining >= -OverdueGraceMs
            ? ReminderStage.DueDay
            : ReminderStage.None;
    }

    public static ReminderStage? ResolveNextDueStage(long? dueAtMs, long nowMs, ReminderStage lastNotifiedStage)
    {
        var current = ResolveCurrentStage(dueAtMs, nowMs);
        return current > lastNotifiedStage ? current : null;
    }

    public static ReminderStage ComputeInitialAcknowledgedStage(long? dueAtMs, long nowMs, bool suppressCurrentStage) =>
        suppressCurrentStage ? ResolveCurrentStage(dueAtMs, nowMs) : ReminderStage.None;
}

public sealed class Reminder
{
    private Reminder()
    {
    }

    private Reminder(
        Guid id,
        Guid userId,
        string title,
        string? detail,
        long? dueAtMs,
        string sourceKind,
        string? sourceRef,
        ReminderStage initialStage,
        long nowMs)
    {
        Id = id;
        UserId = userId;
        Title = title;
        Detail = detail;
        DueAtMs = dueAtMs;
        SourceKind = sourceKind;
        SourceRef = sourceRef;
        Status = ReminderStatus.Pending;
        LastReminderStage = initialStage;
        LastRemindedAtMs = initialStage == ReminderStage.None ? null : nowMs;
        CreatedAtMs = nowMs;
        UpdatedAtMs = nowMs;
    }

    public Guid Id { get; private set; }

    public Guid UserId { get; private set; }

    public string Title { get; private set; } = string.Empty;

    public string? Detail { get; private set; }

    public long? DueAtMs { get; private set; }

    public string SourceKind { get; private set; } = "manual";

    public string? SourceRef { get; private set; }

    public ReminderStatus Status { get; private set; }

    public ReminderStage LastReminderStage { get; private set; }

    public long? LastRemindedAtMs { get; private set; }

    public long CreatedAtMs { get; private set; }

    public long UpdatedAtMs { get; private set; }

    public long? CompletedAtMs { get; private set; }

    public long Version { get; private set; }

    public static Reminder Create(
        Guid id,
        Guid userId,
        string title,
        string? detail,
        long? dueAtMs,
        string sourceKind,
        string? sourceRef,
        long nowMs,
        bool suppressCurrentStage = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceKind);

        var normalizedDetail = string.IsNullOrWhiteSpace(detail) ? null : detail.Trim();
        var normalizedSourceRef = string.IsNullOrWhiteSpace(sourceRef) ? null : sourceRef.Trim();
        var initialStage = ReminderSchedule.ComputeInitialAcknowledgedStage(dueAtMs, nowMs, suppressCurrentStage);

        return new Reminder(
            id,
            userId,
            title.Trim(),
            normalizedDetail,
            dueAtMs,
            sourceKind.Trim().ToLowerInvariant(),
            normalizedSourceRef,
            initialStage,
            nowMs);
    }

    public void Update(
        string title,
        string? detail,
        long? dueAtMs,
        string sourceKind,
        long nowMs,
        bool suppressCurrentStage = true)
    {
        if (Status != ReminderStatus.Pending)
        {
            throw new InvalidOperationException($"A reminder in {Status} status cannot be updated.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceKind);

        if (DueAtMs != dueAtMs)
        {
            var initialStage = ReminderSchedule.ComputeInitialAcknowledgedStage(dueAtMs, nowMs, suppressCurrentStage);
            LastReminderStage = initialStage;
            LastRemindedAtMs = initialStage == ReminderStage.None ? null : nowMs;
        }

        Title = title.Trim();
        Detail = string.IsNullOrWhiteSpace(detail) ? null : detail.Trim();
        DueAtMs = dueAtMs;
        SourceKind = sourceKind.Trim().ToLowerInvariant();
        UpdatedAtMs = nowMs;
        Version++;
    }

    public bool Complete(long nowMs)
    {
        if (Status == ReminderStatus.Completed)
        {
            return false;
        }

        if (Status != ReminderStatus.Pending)
        {
            return false;
        }

        Status = ReminderStatus.Completed;
        CompletedAtMs = nowMs;
        UpdatedAtMs = nowMs;
        Version++;
        return true;
    }

    public bool Dismiss(long nowMs)
    {
        if (Status == ReminderStatus.Dismissed)
        {
            return false;
        }

        if (Status != ReminderStatus.Pending)
        {
            return false;
        }

        Status = ReminderStatus.Dismissed;
        CompletedAtMs = nowMs;
        UpdatedAtMs = nowMs;
        Version++;
        return true;
    }

    public bool MarkNotified(ReminderStage stage, long nowMs)
    {
        if (Status != ReminderStatus.Pending || stage <= LastReminderStage)
        {
            return false;
        }

        LastReminderStage = stage;
        LastRemindedAtMs = nowMs;
        UpdatedAtMs = nowMs;
        Version++;
        return true;
    }
}
