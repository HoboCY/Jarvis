using System.Data.Common;
using System.Text.Json;
using Jarvis.Application.Conversations;
using Jarvis.Application.Memory;
using Jarvis.Application.Realtime;
using Jarvis.Contracts;
using Jarvis.Domain.Conversations;
using Jarvis.Domain.Idempotency;
using Jarvis.Domain.Notifications;
using Jarvis.Domain.Outbox;
using Jarvis.Infrastructure.Data;
using Jarvis.Infrastructure.Idempotency;
using Jarvis.Infrastructure.Observability;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using DomainTaskStatus = Jarvis.Domain.Tasks.TaskStatus;
using Task = System.Threading.Tasks.Task;

namespace Jarvis.Infrastructure.Conversations;

public sealed class EfTextAgentStore(
    JarvisDbContext db,
    TimeProvider timeProvider,
    IOptions<IdempotencyOptions> idempotencyOptions,
    IMemoryStore memoryStore) : ITextAgentStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private const int MaxWriteAttempts = 5;

    public async Task<TextAgentReplayLookup> FindTurnReplayAsync(
        Guid userId,
        Guid conversationId,
        string idempotencyKey,
        string requestHash,
        CancellationToken cancellationToken)
    {
        var scope = TurnScope(conversationId);
        var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        var existing = await db.IdempotencyRecords
            .AsNoTracking()
            .SingleOrDefaultAsync(
                record => record.UserId == userId
                    && record.Scope == scope
                    && record.IdempotencyKey == idempotencyKey
                    && record.ExpiresAtMs > nowMs,
                cancellationToken);
        if (existing is null)
        {
            return new TextAgentReplayLookup(Found: false, Conflict: false);
        }

        if (!string.Equals(existing.RequestHash, requestHash, StringComparison.Ordinal))
        {
            return new TextAgentReplayLookup(
                Found: true,
                Conflict: true,
                Detail: "The Idempotency-Key was already used with a different payload.");
        }

        var response = JsonSerializer.Deserialize<TextAgentTurnResponse>(existing.ResponseJson, JsonOptions);
        return new TextAgentReplayLookup(Found: true, Conflict: false, Response: response);
    }

    public async Task<ContextPackage?> GetContextAsync(
        Guid userId,
        Guid conversationId,
        ContextAssembler assembler,
        string fixedInstructions,
        long beforeSequence,
        CancellationToken cancellationToken)
    {
        var conversation = await db.Conversations.AsNoTracking().SingleOrDefaultAsync(
            item => item.Id == conversationId && item.UserId == userId,
            cancellationToken);
        if (conversation is null)
        {
            return null;
        }

        var user = await db.Users.AsNoTracking().SingleAsync(item => item.Id == userId, cancellationToken);
        var currentSummary = conversation.CurrentSummaryId is Guid summaryId
            ? await db.ConversationSummaries.AsNoTracking().SingleOrDefaultAsync(
                item => item.Id == summaryId && item.ConversationId == conversationId,
                cancellationToken)
            : null;
        if (currentSummary?.ToSequence >= beforeSequence) currentSummary = null;
        var summaryToSequence = currentSummary?.ToSequence ?? 0L;
        var messages = await db.Messages.AsNoTracking()
            .Where(message => message.ConversationId == conversationId
                && message.Sequence > summaryToSequence && message.Sequence < beforeSequence
                && message.Status == MessageStatus.Completed
                && message.Text != null)
            .OrderByDescending(message => message.Sequence)
            .Take(60)
            .OrderBy(message => message.Sequence)
            .Select(message => new ContextMessage(message.Role.ToString(), message.Text!))
            .ToListAsync(cancellationToken);

        var activeTasks = await db.Tasks.AsNoTracking()
            .Where(task => task.UserId == userId
                && task.ConversationId == conversationId
                && task.Status != DomainTaskStatus.Succeeded
                && task.Status != DomainTaskStatus.Failed
                && task.Status != DomainTaskStatus.Cancelled)
            .OrderBy(task => task.Priority)
            .ThenBy(task => task.CreatedAtMs)
            .Take(25)
            .Select(task => $"taskId={task.Id} status={task.Status}: {task.Goal}; progress={task.ProgressSummary ?? "none"}")
            .ToListAsync(cancellationToken);

        var recentTerminalTasks = await db.Tasks.AsNoTracking()
            .Where(task => task.UserId == userId
                && task.ConversationId == conversationId
                && (task.Status == DomainTaskStatus.Succeeded
                    || task.Status == DomainTaskStatus.Failed
                    || task.Status == DomainTaskStatus.Cancelled))
            .OrderByDescending(task => task.CompletedAtMs ?? task.CreatedAtMs)
            .Take(10)
            .Select(task => $"completed taskId={task.Id} status={task.Status}: {task.Goal}; result={task.ResultSummary ?? task.ErrorMessage ?? "none"}")
            .ToListAsync(cancellationToken);

        var unreadResults = await (
            from notification in db.Notifications.AsNoTracking()
            join task in db.Tasks.AsNoTracking() on notification.TaskId equals task.Id
            where notification.UserId == userId
                && task.UserId == userId
                && notification.ConversationId == conversationId
                && (notification.Status == NotificationStatus.Pending
                    || notification.Status == NotificationStatus.Delivered)
            orderby notification.CreatedAtMs descending
            select $"notification: {notification.Title}: {notification.Body}")
            .Take(20)
            .ToListAsync(cancellationToken);

        var memoryFacts = await memoryStore.GetActiveForContextAsync(userId, cancellationToken, 100);
        var memoryText = memoryFacts.Select(fact => $"{fact.Key}={fact.Value}").ToList();
        var taskText = activeTasks.Concat(recentTerminalTasks).Concat(unreadResults).ToList();

        var contextVersion = checked(
            user.Version + 1L
            + conversation.Version + 1L
            + (currentSummary?.Version ?? 0L));

        return assembler.Assemble(new ContextAssemblyInput(
            contextVersion,
            fixedInstructions,
            $"locale={user.Locale}; timezone={user.TimeZone}",
            currentSummary?.Summary ?? string.Empty,
            messages,
            string.Join("\n", taskText),
            string.Join("\n", memoryText)));
    }

    public async Task<TextAgentAssistantSaveResult> SaveAssistantReplyAsync(
        Guid userId,
        Guid conversationId,
        string idempotencyKey,
        string requestHash,
        Guid userMessageId,
        long userMessageSequence,
        string assistantText,
        IReadOnlyList<TextAgentActionResult> actions,
        CancellationToken cancellationToken)
    {
        var scope = TurnScope(conversationId);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await SaveAssistantReplyOnceAsync(
                    userId,
                    conversationId,
                    scope,
                    idempotencyKey,
                    requestHash,
                    userMessageId,
                    userMessageSequence,
                    assistantText,
                    actions,
                    cancellationToken);
            }
            catch (Exception exception) when (attempt < MaxWriteAttempts && IsWriteRace(exception))
            {
                db.ChangeTracker.Clear();
                var replay = await FindTurnReplayAsync(
                    userId,
                    conversationId,
                    idempotencyKey,
                    requestHash,
                    cancellationToken);
                if (replay.Conflict)
                {
                    return new TextAgentAssistantSaveResult(false, false, true, Detail: replay.Detail);
                }

                if (replay.Found && replay.Response is not null)
                {
                    return new TextAgentAssistantSaveResult(false, false, false, Response: replay.Response);
                }

                await Task.Delay(TimeSpan.FromMilliseconds(10L * attempt), cancellationToken);
            }
        }
    }

    private async Task<TextAgentAssistantSaveResult> SaveAssistantReplyOnceAsync(
        Guid userId,
        Guid conversationId,
        string scope,
        string idempotencyKey,
        string requestHash,
        Guid userMessageId,
        long userMessageSequence,
        string assistantText,
        IReadOnlyList<TextAgentActionResult> actions,
        CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        var conversation = await db.Conversations.SingleOrDefaultAsync(
            item => item.Id == conversationId && item.UserId == userId,
            cancellationToken);
        if (conversation is null)
        {
            return new TextAgentAssistantSaveResult(false, true, false);
        }

        await db.IdempotencyRecords
            .Where(record => record.UserId == userId
                && record.Scope == scope
                && record.IdempotencyKey == idempotencyKey
                && record.ExpiresAtMs <= nowMs)
            .ExecuteDeleteAsync(cancellationToken);

        var sequence = (await db.Messages
            .Where(message => message.ConversationId == conversationId)
            .Select(message => (long?)message.Sequence)
            .MaxAsync(cancellationToken) ?? 0L) + 1L;
        var assistantMessage = Message.CreateAssistantTextMessage(
            Guid.CreateVersion7(),
            conversationId,
            assistantText,
            sequence,
            nowMs);
        conversation.RecordActivity(nowMs);
        db.Messages.Add(assistantMessage);

        var response = new TextAgentTurnResponse(
            ConversationId: conversationId,
            UserMessageId: userMessageId,
            UserMessageSequence: userMessageSequence,
            AssistantMessageId: assistantMessage.Id,
            AssistantMessageSequence: assistantMessage.Sequence,
            AssistantText: assistantMessage.Text ?? assistantText,
            Actions: actions);

        db.IdempotencyRecords.Add(IdempotencyRecord.Create(
            userId,
            scope,
            idempotencyKey,
            requestHash,
            200,
            JsonSerializer.Serialize(response, JsonOptions),
            nowMs,
            checked(nowMs + idempotencyOptions.Value.RetentionMs)));

        var eventId = Guid.CreateVersion7();
        var payloadJson = JsonSerializer.Serialize(new
        {
            eventId,
            occurredAt = nowMs,
            type = "message.assistant.created",
            payload = new
            {
                userId,
                conversationId,
                messageId = assistantMessage.Id,
                sequence = assistantMessage.Sequence
            }
        }, JsonOptions);
        db.OutboxMessages.Add(OutboxMessage.Create(eventId, "message.assistant.created", payloadJson, nowMs));
        JarvisTelemetry.RecordOutboxEnqueued("message.assistant.created");

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new TextAgentAssistantSaveResult(true, false, false, Response: response);
    }

    private static string TurnScope(Guid conversationId) => $"conversations:{conversationId}:turns:text";

    private static bool IsWriteRace(Exception exception) =>
        exception is DbUpdateException
        || exception is SqliteException { SqliteErrorCode: 5 or 6 or 19 }
        || exception.InnerException is SqliteException { SqliteErrorCode: 5 or 6 or 19 }
        || exception is DbException && exception.InnerException is SqliteException { SqliteErrorCode: 5 or 6 or 19 };
}
