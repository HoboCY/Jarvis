using System.Text.Json;
using Jarvis.Application.Actions;
using Jarvis.Domain.Actions;
using Jarvis.Domain.Notifications;
using Jarvis.Domain.Outbox;
using Jarvis.Infrastructure.Data;
using Jarvis.Infrastructure.Observability;
using Microsoft.EntityFrameworkCore;

namespace Jarvis.Infrastructure.Actions;

public sealed class EfExternalActionStore(JarvisDbContext db) : IExternalActionStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<ExternalActionProposal>> ListAsync(
        Guid userId,
        ExternalActionStatus? status,
        int limit,
        CancellationToken cancellationToken)
    {
        var query = db.ExternalActionProposals
            .AsNoTracking()
            .Where(item => item.UserId == userId);

        if (status is not null)
        {
            query = query.Where(item => item.Status == status.Value);
        }

        return await query
            .OrderByDescending(item => item.CreatedAtMs)
            .Take(limit)
            .ToListAsync(cancellationToken);
    }

    public Task<ExternalActionProposal?> GetAsync(
        Guid userId,
        Guid actionId,
        CancellationToken cancellationToken)
    {
        return db.ExternalActionProposals
            .SingleOrDefaultAsync(item => item.UserId == userId && item.Id == actionId, cancellationToken);
    }

    public async Task AddWithNotificationAsync(
        ExternalActionProposal proposal,
        Notification notification,
        CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        db.ExternalActionProposals.Add(proposal);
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

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task UpdateAsync(
        ExternalActionProposal proposal,
        CancellationToken cancellationToken)
    {
        if (db.Entry(proposal).State == EntityState.Detached)
        {
            db.ExternalActionProposals.Update(proposal);
        }

        await db.SaveChangesAsync(cancellationToken);
    }
}
