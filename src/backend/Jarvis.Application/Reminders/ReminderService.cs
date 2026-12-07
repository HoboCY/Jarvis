using System.Globalization;
using Jarvis.Contracts;
using Jarvis.Domain.Notifications;
using Jarvis.Domain.Reminders;

namespace Jarvis.Application.Reminders;

public enum ReminderOperationStatus
{
    Succeeded,
    Invalid,
    NotFound
}

public sealed record ReminderOperation<T>(
    ReminderOperationStatus Status,
    T? Value = default,
    string? Detail = null);

public interface IReminderStore
{
    Task<string?> GetUserTimeZoneAsync(Guid userId, CancellationToken cancellationToken);

    Task<Reminder?> FindBySourceRefAsync(Guid userId, string sourceRef, CancellationToken cancellationToken);

    Task<Reminder?> FindByIdAsync(Guid userId, Guid reminderId, CancellationToken cancellationToken);

    Task<IReadOnlyList<Reminder>> ListAsync(
        Guid userId,
        bool includeCompleted,
        int limit,
        CancellationToken cancellationToken);

    Task SaveAsync(Reminder reminder, bool isNew, CancellationToken cancellationToken);

    Task<IReadOnlyList<Reminder>> ListPendingWithDueDateAsync(int limit, CancellationToken cancellationToken);

    Task<bool> RecordDueNotificationAsync(
        Guid reminderId,
        ReminderStage stage,
        NotificationSeverity severity,
        string title,
        string body,
        string dedupKey,
        long nowMs,
        CancellationToken cancellationToken);
}

public sealed class ReminderService(IReminderStore store, TimeProvider timeProvider)
{
    public const int MaxTitleLength = 200;
    public const int MaxDetailLength = 2000;
    public const int MaxSourceKindLength = 32;
    public const int MaxSourceRefLength = 256;
    public const int MaxListLimit = 100;
    private const int MaxDueScanBatch = 200;

    public async Task<ReminderOperation<UpsertReminderResponse>> UpsertAsync(
        Guid userId,
        UpsertReminderRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Title))
        {
            return new(ReminderOperationStatus.Invalid, Detail: "Title is required.");
        }

        var title = request.Title.Trim();
        if (title.Length > MaxTitleLength)
        {
            return new(ReminderOperationStatus.Invalid, Detail: $"Title must be at most {MaxTitleLength} characters.");
        }

        var detail = string.IsNullOrWhiteSpace(request.Detail) ? null : request.Detail.Trim();
        if (detail is { Length: > MaxDetailLength })
        {
            return new(ReminderOperationStatus.Invalid, Detail: $"Detail must be at most {MaxDetailLength} characters.");
        }

        var sourceKind = string.IsNullOrWhiteSpace(request.SourceKind)
            ? "manual"
            : request.SourceKind.Trim().ToLowerInvariant();
        if (sourceKind.Length > MaxSourceKindLength)
        {
            return new(ReminderOperationStatus.Invalid, Detail: $"SourceKind must be at most {MaxSourceKindLength} characters.");
        }

        var sourceRef = string.IsNullOrWhiteSpace(request.SourceRef) ? null : request.SourceRef.Trim();
        if (sourceRef is { Length: > MaxSourceRefLength })
        {
            return new(ReminderOperationStatus.Invalid, Detail: $"SourceRef must be at most {MaxSourceRefLength} characters.");
        }

        var userTimeZone = await store.GetUserTimeZoneAsync(userId, cancellationToken);
        if (!TryResolveDueAtMs(request.DueAtMs, request.DueAt, userTimeZone, out var dueAtMs, out var dueError))
        {
            return new(ReminderOperationStatus.Invalid, Detail: dueError);
        }

        var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        if (sourceRef is not null)
        {
            var existing = await store.FindBySourceRefAsync(userId, sourceRef, cancellationToken);
            if (existing is not null)
            {
                if (existing.Status != ReminderStatus.Pending)
                {
                    return new(
                        ReminderOperationStatus.Succeeded,
                        new UpsertReminderResponse(ToResponse(existing), Created: false, AlreadyResolved: true));
                }

                existing.Update(
                    title,
                    detail,
                    dueAtMs,
                    sourceKind,
                    nowMs,
                    request.SuppressCurrentStageNotification);
                await store.SaveAsync(existing, isNew: false, cancellationToken);
                return new(
                    ReminderOperationStatus.Succeeded,
                    new UpsertReminderResponse(ToResponse(existing), Created: false, AlreadyResolved: false));
            }
        }

        var created = Reminder.Create(
            Guid.CreateVersion7(),
            userId,
            title,
            detail,
            dueAtMs,
            sourceKind,
            sourceRef,
            nowMs,
            request.SuppressCurrentStageNotification);
        await store.SaveAsync(created, isNew: true, cancellationToken);
        return new(
            ReminderOperationStatus.Succeeded,
            new UpsertReminderResponse(ToResponse(created), Created: true, AlreadyResolved: false));
    }

    public async Task<ReminderListResponse> ListAsync(
        Guid userId,
        bool includeCompleted = false,
        int limit = 50,
        CancellationToken cancellationToken = default)
    {
        var boundedLimit = Math.Clamp(limit, 1, MaxListLimit);
        var items = await store.ListAsync(userId, includeCompleted, boundedLimit, cancellationToken);
        return new ReminderListResponse(items.Select(ToResponse).ToList());
    }

    public async Task<ReminderOperation<ReminderItemResponse>> CompleteAsync(
        Guid userId,
        Guid reminderId,
        CancellationToken cancellationToken)
    {
        var reminder = await store.FindByIdAsync(userId, reminderId, cancellationToken);
        if (reminder is null)
        {
            return new(ReminderOperationStatus.NotFound, Detail: "Reminder not found.");
        }

        var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        if (reminder.Complete(nowMs))
        {
            await store.SaveAsync(reminder, isNew: false, cancellationToken);
        }

        return new(ReminderOperationStatus.Succeeded, ToResponse(reminder));
    }

    public async Task<ReminderOperation<ReminderItemResponse>> DismissAsync(
        Guid userId,
        Guid reminderId,
        CancellationToken cancellationToken)
    {
        var reminder = await store.FindByIdAsync(userId, reminderId, cancellationToken);
        if (reminder is null)
        {
            return new(ReminderOperationStatus.NotFound, Detail: "Reminder not found.");
        }

        var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        if (reminder.Dismiss(nowMs))
        {
            await store.SaveAsync(reminder, isNew: false, cancellationToken);
        }

        return new(ReminderOperationStatus.Succeeded, ToResponse(reminder));
    }

    public async Task<RunDueRemindersResponse> ProcessDueRemindersAsync(CancellationToken cancellationToken)
    {
        var pending = await store.ListPendingWithDueDateAsync(MaxDueScanBatch, cancellationToken);
        if (pending.Count == 0)
        {
            return new RunDueRemindersResponse(0, 0);
        }

        var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        var notificationsCreated = 0;
        var timeZoneCache = new Dictionary<Guid, TimeZoneInfo>();

        foreach (var reminder in pending)
        {
            var nextStage = ReminderSchedule.ResolveNextDueStage(
                reminder.DueAtMs,
                nowMs,
                reminder.LastReminderStage);
            if (nextStage is not { } stage)
            {
                continue;
            }

            if (!timeZoneCache.TryGetValue(reminder.UserId, out var userTimeZone))
            {
                var tzId = await store.GetUserTimeZoneAsync(reminder.UserId, cancellationToken);
                userTimeZone = ResolveTimeZone(tzId);
                timeZoneCache[reminder.UserId] = userTimeZone;
            }

            var severity = stage == ReminderStage.ThreeDaysBefore
                ? NotificationSeverity.Info
                : NotificationSeverity.Warning;
            var title = stage switch
            {
                ReminderStage.ThreeDaysBefore => $"待办提醒（3天内到期）：{reminder.Title}",
                ReminderStage.OneDayBefore => $"明天到期：{reminder.Title}",
                ReminderStage.DueDay => $"今日到期：{reminder.Title}",
                _ => reminder.Title
            };

            var dueLocal = TimeZoneInfo.ConvertTime(
                DateTimeOffset.FromUnixTimeMilliseconds(reminder.DueAtMs!.Value),
                userTimeZone);
            var body = string.IsNullOrWhiteSpace(reminder.Detail)
                ? $"截止时间：{dueLocal:yyyy-MM-dd HH:mm}。如已处理，告诉 Jarvis 已完成即可停止提醒。"
                : $"截止时间：{dueLocal:yyyy-MM-dd HH:mm} · {reminder.Detail}。如已处理，告诉 Jarvis 已完成即可停止提醒。";
            var dedupKey = $"reminder:{reminder.Id:D}:{stage.ToString().ToLowerInvariant()}";

            if (await store.RecordDueNotificationAsync(
                reminder.Id,
                stage,
                severity,
                title,
                body,
                dedupKey,
                nowMs,
                cancellationToken))
            {
                notificationsCreated++;
            }
        }

        return new RunDueRemindersResponse(pending.Count, notificationsCreated);
    }

    public static ReminderItemResponse ToResponse(Reminder reminder) => new(
        reminder.Id,
        reminder.Title,
        reminder.Detail,
        reminder.DueAtMs,
        reminder.SourceKind,
        reminder.SourceRef,
        reminder.Status.ToString().ToLowerInvariant(),
        reminder.LastReminderStage.ToString(),
        reminder.LastRemindedAtMs,
        reminder.CreatedAtMs,
        reminder.UpdatedAtMs,
        reminder.CompletedAtMs);

    public static bool TryResolveDueAtMs(
        long? dueAtMs,
        string? dueAtText,
        string? userTimeZoneId,
        out long? resolvedDueAtMs,
        out string? error)
    {
        if (dueAtMs.HasValue)
        {
            if (dueAtMs.Value <= 0)
            {
                resolvedDueAtMs = null;
                error = "dueAtMs must be a positive UTC epoch millisecond timestamp.";
                return false;
            }

            resolvedDueAtMs = dueAtMs.Value;
            error = null;
            return true;
        }

        if (string.IsNullOrWhiteSpace(dueAtText))
        {
            resolvedDueAtMs = null;
            error = null;
            return true;
        }

        var trimmed = dueAtText.Trim();
        var timeZone = ResolveTimeZone(userTimeZoneId);

        if (DateOnly.TryParseExact(trimmed, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dateOnly))
        {
            var localNineAm = dateOnly.ToDateTime(new TimeOnly(9, 0), DateTimeKind.Unspecified);
            var offset = timeZone.GetUtcOffset(localNineAm);
            resolvedDueAtMs = new DateTimeOffset(localNineAm, offset).ToUnixTimeMilliseconds();
            error = null;
            return true;
        }

        if (HasExplicitOffset(trimmed)
            && DateTimeOffset.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto))
        {
            resolvedDueAtMs = dto.ToUnixTimeMilliseconds();
            error = null;
            return true;
        }

        if (DateTime.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var localDateTime))
        {
            var unspecified = DateTime.SpecifyKind(localDateTime, DateTimeKind.Unspecified);
            var offset = timeZone.GetUtcOffset(unspecified);
            resolvedDueAtMs = new DateTimeOffset(unspecified, offset).ToUnixTimeMilliseconds();
            error = null;
            return true;
        }

        resolvedDueAtMs = null;
        error = "Invalid dueAt format. Use YYYY-MM-DD or ISO-8601 date-time.";
        return false;
    }

    public static TimeZoneInfo ResolveTimeZone(string? timeZoneId)
    {
        if (!string.IsNullOrWhiteSpace(timeZoneId))
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(timeZoneId.Trim());
            }
            catch (TimeZoneNotFoundException)
            {
            }
            catch (InvalidTimeZoneException)
            {
            }
        }

        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");
        }
        catch (TimeZoneNotFoundException)
        {
            return TimeZoneInfo.Utc;
        }
    }

    private static bool HasExplicitOffset(string value)
    {
        if (value.EndsWith("Z", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var tIndex = value.IndexOf('T');
        var searchStart = tIndex >= 0 ? tIndex + 1 : 0;
        return value.IndexOf('+', searchStart) >= 0 || value.IndexOf('-', searchStart) >= 0;
    }
}
