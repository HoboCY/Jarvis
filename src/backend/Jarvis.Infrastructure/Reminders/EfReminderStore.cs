using System.Text.Json;
using Jarvis.Application.Reminders;
using Jarvis.Domain.Notifications;
using Jarvis.Domain.Outbox;
using Jarvis.Domain.Reminders;
using Jarvis.Infrastructure.Data;
using Jarvis.Infrastructure.Observability;
using Microsoft.EntityFrameworkCore;

namespace Jarvis.Infrastructure.Reminders;

public sealed class EfReminderStore(JarvisDbContext db) : IReminderStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<string?> GetUserTimeZoneAsync(Guid userId, CancellationToken cancellationToken) =>
        await db.Users.AsNoTracking()
            .Where(user => user.Id == userId)
            .Select(user => user.TimeZone)
            .SingleOrDefaultAsync(cancellationToken);

    public Task<Reminder?> FindBySourceRefAsync(
        Guid userId,
        string sourceRef,
        CancellationToken cancellationToken) =>
        db.Reminders.SingleOrDefaultAsync(
            reminder => reminder.UserId == userId && reminder.SourceRef == sourceRef,
            cancellationToken);

    public Task<Reminder?> FindByIdAsync(
        Guid userId,
        Guid reminderId,
        CancellationToken cancellationToken) =>
        db.Reminders.SingleOrDefaultAsync(
            reminder => reminder.UserId == userId && reminder.Id == reminderId,
            cancellationToken);

    public async Task<IReadOnlyList<Reminder>> ListAsync(
        Guid userId,
        bool includeCompleted,
        int limit,
        CancellationToken cancellationToken)
    {
        var query = db.Reminders.AsNoTracking()
            .Where(reminder => reminder.UserId == userId);

        if (!includeCompleted)
        {
            query = query.Where(reminder => reminder.Status == ReminderStatus.Pending);
        }

        return await query
            .OrderBy(reminder => reminder.Status != ReminderStatus.Pending)
            .ThenBy(reminder => reminder.DueAtMs == null)
            .ThenBy(reminder => reminder.DueAtMs)
            .ThenByDescending(reminder => reminder.UpdatedAtMs)
            .Take(limit)
            .ToListAsync(cancellationToken);
    }

    public async Task SaveAsync(Reminder reminder, bool isNew, CancellationToken cancellationToken)
    {
        if (isNew)
        {
            db.Reminders.Add(reminder);
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Reminder>> ListPendingWithDueDateAsync(
        int limit,
        CancellationToken cancellationToken) =>
        await db.Reminders.AsNoTracking()
            .Where(reminder => reminder.Status == ReminderStatus.Pending && reminder.DueAtMs != null)
            .OrderBy(reminder => reminder.DueAtMs)
            .Take(limit)
            .ToListAsync(cancellationToken);

    public async Task<bool> RecordDueNotificationAsync(
        Guid reminderId,
        ReminderStage stage,
        NotificationSeverity severity,
        string title,
        string body,
        string dedupKey,
        long nowMs,
        CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var reminder = await db.Reminders.SingleOrDefaultAsync(
            item => item.Id == reminderId,
            cancellationToken);
        if (reminder is null || reminder.Status != ReminderStatus.Pending || stage <= reminder.LastReminderStage)
        {
            return false;
        }

        var alreadyNotified = await db.Notifications.AsNoTracking().AnyAsync(
            notification => notification.UserId == reminder.UserId && notification.DedupKey == dedupKey,
            cancellationToken);
        if (alreadyNotified)
        {
            if (reminder.MarkNotified(stage, nowMs))
            {
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }

            return false;
        }

        if (!reminder.MarkNotified(stage, nowMs))
        {
            return false;
        }

        var notificationId = Guid.CreateVersion7();
        var notification = Notification.Create(
            notificationId,
            reminder.UserId,
            conversationId: null,
            taskId: null,
            type: "reminder.due",
            severity: severity,
            title: title,
            body: body,
            dedupKey: dedupKey,
            nowMs: nowMs);
        db.Notifications.Add(notification);

        var eventId = Guid.CreateVersion7();
        var outboxPayload = JsonSerializer.Serialize(new
        {
            eventId,
            occurredAt = nowMs,
            type = "notification.created",
            payload = new
            {
                userId = reminder.UserId,
                notificationId = notification.Id,
                taskId = (Guid?)null,
                conversationId = (Guid?)null,
                type = notification.Type,
                severity = JsonNamingPolicy.CamelCase.ConvertName(notification.Severity.ToString()),
                title = notification.Title,
                body = notification.Body,
                status = "pending",
                actionsJson = notification.ActionsJson,
                dedupKey = notification.DedupKey,
                entityVersion = notification.Version
            }
        }, JsonOptions);
        db.OutboxMessages.Add(OutboxMessage.Create(eventId, "notification.created", outboxPayload, nowMs));
        JarvisTelemetry.RecordOutboxEnqueued("notification.created");

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }
}
