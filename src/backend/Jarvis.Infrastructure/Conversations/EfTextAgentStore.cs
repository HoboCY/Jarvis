using Jarvis.Application.Conversations;
using Jarvis.Application.Knowledge;
using Jarvis.Application.Memory;
using Jarvis.Application.Realtime;
using Jarvis.Application.Reminders;
using Jarvis.Domain.Conversations;
using Jarvis.Domain.Notifications;
using Jarvis.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using DomainTaskStatus = Jarvis.Domain.Tasks.TaskStatus;

namespace Jarvis.Infrastructure.Conversations;

public sealed class EfTextAgentStore(
    JarvisDbContext db,
    IMemoryStore memoryStore,
    TimeProvider timeProvider,
    IKnowledgeEmbeddingGenerator? embeddingGenerator = null) : ITextAgentStore
{
    public async Task<ContextPackage?> GetContextAsync(
        Guid userId,
        Guid conversationId,
        ContextAssembler assembler,
        string fixedInstructions,
        long beforeSequence,
        CancellationToken cancellationToken,
        string? queryText = null)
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

        ReadOnlyMemory<float>? queryEmbedding = null;
        string? embeddingModel = null;
        if (!string.IsNullOrWhiteSpace(queryText)
            && embeddingGenerator is { IsConfigured: true }
            && await memoryStore.HasEmbeddedActiveFactsAsync(userId, cancellationToken))
        {
            try
            {
                var vectors = await embeddingGenerator.GenerateAsync([queryText.Trim()], cancellationToken);
                if (vectors is { Count: > 0 } && vectors[0].Values.Length > 0)
                {
                    queryEmbedding = vectors[0].Values;
                    embeddingModel = vectors[0].Model;
                }
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                // Fall back to lexical/alphabetical memory selection.
            }
        }

        var memoryFacts = await memoryStore.GetRelevantForContextAsync(
            userId,
            queryText,
            queryEmbedding,
            embeddingModel,
            cancellationToken,
            100);
        var memoryText = memoryFacts.Select(fact => $"{fact.Key}={fact.Value}").ToList();
        var taskText = activeTasks.Concat(recentTerminalTasks).Concat(unreadResults).ToList();

        var contextVersion = checked(
            user.Version + 1L
            + conversation.Version + 1L
            + (currentSummary?.Version ?? 0L));

        var localNow = TimeZoneInfo.ConvertTime(
            timeProvider.GetUtcNow(),
            ReminderService.ResolveTimeZone(user.TimeZone));

        return assembler.Assemble(new ContextAssemblyInput(
            contextVersion,
            fixedInstructions,
            $"locale={user.Locale}; timezone={user.TimeZone}; now={localNow:yyyy-MM-dd HH:mm zzz}",
            currentSummary?.Summary ?? string.Empty,
            messages,
            string.Join("\n", taskText),
            string.Join("\n", memoryText)));
    }
}
