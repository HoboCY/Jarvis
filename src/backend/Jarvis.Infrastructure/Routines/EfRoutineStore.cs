using System.Text.Json;
using Jarvis.Application.Routines;
using Jarvis.Domain.Notifications;
using Jarvis.Domain.Outbox;
using Jarvis.Domain.Routines;
using Jarvis.Infrastructure.Data;
using Jarvis.Infrastructure.Observability;
using Microsoft.EntityFrameworkCore;

namespace Jarvis.Infrastructure.Routines;

public sealed class EfRoutineStore(JarvisDbContext db) : IRoutineStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<ScheduledRoutine>> ListAsync(Guid userId, CancellationToken cancellationToken) =>
        await db.ScheduledRoutines
            .AsNoTracking()
            .Where(r => r.UserId == userId)
            .OrderBy(r => r.Name)
            .ToListAsync(cancellationToken);

    public Task<ScheduledRoutine?> GetAsync(Guid userId, Guid routineId, CancellationToken cancellationToken) =>
        db.ScheduledRoutines.SingleOrDefaultAsync(r => r.UserId == userId && r.Id == routineId, cancellationToken);

    public Task<ScheduledRoutine?> FindByNameAsync(Guid userId, string name, CancellationToken cancellationToken) =>
        db.ScheduledRoutines
            .AsNoTracking()
            .SingleOrDefaultAsync(r => r.UserId == userId && r.Name == name, cancellationToken);

    public async Task<IReadOnlyList<ScheduledRoutine>> ListDueEnabledAsync(
        long nowMs,
        int limit,
        CancellationToken cancellationToken) =>
        await db.ScheduledRoutines
            .Where(r => r.Enabled && r.NextRunAtMs != null && r.NextRunAtMs <= nowMs)
            .OrderBy(r => r.NextRunAtMs)
            .Take(limit)
            .ToListAsync(cancellationToken);

    public async Task AddAsync(ScheduledRoutine routine, CancellationToken cancellationToken)
    {
        db.ScheduledRoutines.Add(routine);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task UpdateAsync(ScheduledRoutine routine, CancellationToken cancellationToken)
    {
        if (db.Entry(routine).State == EntityState.Detached)
        {
            db.ScheduledRoutines.Update(routine);
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<bool> DeleteAsync(Guid userId, Guid routineId, CancellationToken cancellationToken)
    {
        var deleted = await db.ScheduledRoutines
            .Where(r => r.UserId == userId && r.Id == routineId)
            .ExecuteDeleteAsync(cancellationToken);
        return deleted > 0;
    }

    public async Task RecordRunWithNotificationAsync(
        ScheduledRoutine routine,
        Notification? notification,
        CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (db.Entry(routine).State == EntityState.Detached)
        {
            db.ScheduledRoutines.Update(routine);
        }

        if (notification is not null)
        {
            db.Notifications.Add(notification);
            var eventId = Guid.CreateVersion7();
            var nowMs = notification.CreatedAtMs;
            var outboxPayload = JsonSerializer.Serialize(new
            {
                eventId,
                occurredAt = nowMs,
                type = "notification.created",
                payload = new
                {
                    userId = notification.UserId,
                    notificationId = notification.Id,
                    taskId = (Guid?)null,
                    conversationId = notification.ConversationId,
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
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}
