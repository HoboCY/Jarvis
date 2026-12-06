using System.Text.Json;
using Jarvis.Application.Conversations;
using Jarvis.Contracts;
using Jarvis.Domain.Conversations;
using Jarvis.Domain.Outbox;
using Jarvis.Infrastructure.Data;
using Jarvis.Infrastructure.Observability;
using Microsoft.EntityFrameworkCore;

namespace Jarvis.Infrastructure.Conversations;

/// <summary>
/// The Agent turn lifecycle for both entries. A turn lives on its pending assistant message: the message status is
/// the queue state and <see cref="Message.MetadataJson"/> holds the <see cref="Work"/> needed to run and report it.
/// A voice turn is the one whose messages belong to a Realtime session.
/// </summary>
public sealed class AgentTurns(JarvisDbContext db, TimeProvider clock, AgentTurnWorker worker,
    IReplyFragmentPublisher fragments) : IAgentTurns
{
    // Replies queued before text and voice shared this lifecycle carry the older prefix.
    private const string LegacyReplyKeyPrefix = "voice-agent:";
    private static readonly TimeSpan TextPollInterval = TimeSpan.FromMilliseconds(50);

    private sealed record Work(Guid InputId, long InputSequence, TextAgentTurnRequest Request, string? Acknowledgement,
        IReadOnlyList<TextAgentActionResult>? Actions = null, string? SpokenText = null, string? Error = null);

    private IQueryable<Message> Replies => db.Messages.Where(m => m.Role == MessageRole.Assistant && m.ClientRequestId != null
        && (m.ClientRequestId.StartsWith(Message.AgentReplyKeyPrefix) || m.ClientRequestId.StartsWith(LegacyReplyKeyPrefix)));

    public async Task<(TextAgentTurnStatus Status, VoiceAgentTurnResponse? Turn)> AcceptVoiceAsync(
        Guid userId, Guid conversationId, Guid sessionId, TextAgentTurnRequest request, CancellationToken cancellationToken)
    {
        var (status, reply) = await AdmitAsync(userId, conversationId, sessionId, request.ClientRequestId, request, cancellationToken);
        return (status, reply is null ? null : Describe(reply));
    }

    public async Task<VoiceAgentTurnResponse?> GetAsync(Guid userId, Guid conversationId, Guid turnId, CancellationToken cancellationToken)
    {
        var reply = await Replies.AsNoTracking().SingleOrDefaultAsync(m => m.Id == turnId && m.ConversationId == conversationId
            && db.Conversations.Any(c => c.Id == conversationId && c.UserId == userId), cancellationToken);
        return reply is null ? null : Describe(reply);
    }

    public async Task<TextAgentTurnOperation> ExecuteTextAsync(
        Guid userId, Guid conversationId, string idempotencyKey, TextAgentTurnRequest request, CancellationToken cancellationToken)
    {
        var (status, reply) = await AdmitAsync(userId, conversationId, null, idempotencyKey, request, cancellationToken);
        if (reply is null)
            return new(status, Detail: status == TextAgentTurnStatus.Conflict
                ? "The Idempotency-Key or clientRequestId was already used with a different payload." : null);

        // shortcut: polls the turn's row, which also works when another process runs the worker;
        // switch to an in-process signal if the added latency or query load ever matters.
        var turnId = reply.Id;
        while (reply.Status is MessageStatus.Pending or MessageStatus.Streaming)
        {
            await Task.Delay(TextPollInterval, cancellationToken);
            reply = await Replies.AsNoTracking().SingleAsync(m => m.Id == turnId, cancellationToken);
        }

        var work = ReadWork(reply);
        return work.Error is not null
            ? new(TextAgentTurnStatus.ProviderFailed, Detail: work.Error)
            : new(status, new TextAgentTurnResponse(conversationId, work.InputId, work.InputSequence, reply.Id, reply.Sequence,
                reply.Text ?? string.Empty, work.Actions ?? []));
    }

    /// <summary>
    /// Saves the user's message and its pending reply in one transaction. <paramref name="key"/> identifies the turn
    /// within the conversation for good: the same key returns the same turn, different content is a conflict.
    /// </summary>
    private async Task<(TextAgentTurnStatus Status, Message? Reply)> AdmitAsync(Guid userId, Guid conversationId, Guid? sessionId,
        string key, TextAgentTurnRequest request, CancellationToken cancellationToken)
    {
        // SQLite's immediate write transaction serializes admission, including two clients replaying a key.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var conversation = await db.Conversations.SingleOrDefaultAsync(c => c.Id == conversationId && c.UserId == userId
            && (sessionId == null || db.RealtimeSessions.Any(s => s.Id == sessionId && s.ConversationId == c.Id)), cancellationToken);
        if (conversation is null) return (TextAgentTurnStatus.NotFound, null);

        var input = await db.Messages.SingleOrDefaultAsync(m => m.ConversationId == conversationId
            && m.ExternalItemId == key, cancellationToken);
        if (input is not null)
        {
            var replyKey = $"{Message.AgentReplyKeyPrefix}{input.Id:D}";
            var legacyReplyKey = $"{LegacyReplyKeyPrefix}{input.Id:D}";
            var existing = await Replies.AsNoTracking().SingleOrDefaultAsync(m => m.ConversationId == conversationId
                && m.RealtimeSessionId == sessionId
                && (m.ClientRequestId == replyKey || m.ClientRequestId == legacyReplyKey), cancellationToken);
            if (existing is null || JsonSerializer.Serialize(ReadWork(existing).Request) != JsonSerializer.Serialize(request))
                return (TextAgentTurnStatus.Conflict, null);
            return (TextAgentTurnStatus.Replayed, existing);
        }

        // A typed message also carries the client's own id, which may not be reused for another turn.
        if (sessionId is null && await db.Messages.AnyAsync(m => m.ConversationId == conversationId
                && m.ClientRequestId == request.ClientRequestId, cancellationToken))
            return (TextAgentTurnStatus.Conflict, null);

        var sequence = await db.Messages.Where(m => m.ConversationId == conversationId)
            .MaxAsync(m => (long?)m.Sequence, cancellationToken) ?? 0;
        var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
        input = sessionId is Guid session
            ? Message.CreateRealtimeMessage(Guid.CreateVersion7(), conversationId, session, MessageRole.User,
                MessageInputModality.Voice, null, MessageStatus.Completed, request.Text, key, sequence + 1, now)
            : Message.CreateTypedUserMessage(Guid.CreateVersion7(), conversationId, request.Text, request.ClientRequestId,
                sequence + 1, now, externalItemId: key);
        var reply = Message.QueueAgentReply(input, null,
            JsonSerializer.Serialize(new Work(input.Id, input.Sequence, request, null)), now);
        db.Messages.AddRange(input, reply);
        conversation.RecordActivity(now);
        if (sessionId is null) AddOutbox("message.typed.created", conversation.UserId, input, now);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        worker.Notify();
        return (TextAgentTurnStatus.Succeeded, reply);
    }

    internal async Task<bool> RunNextAsync(TextAgentService agent, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
        // The harness limits a call to ten minutes. A lost worker must never replay possibly applied tools.
        var cutoff = now - (long)TimeSpan.FromMinutes(12).TotalMilliseconds;
        var interrupted = await Replies.AsNoTracking().Where(m => m.Status == MessageStatus.Streaming && m.StartedAtMs < cutoff)
            .ToListAsync(cancellationToken);
        foreach (var stale in interrupted)
            await SaveReplyAsync(stale.Id, AgentTurnOutcomes.InterruptedOutcome, ReadWork(stale), now, cancellationToken, stale.Version);
        await CompleteDelegatedTurnsAsync(now, cancellationToken);
        var ready = Replies.Where(m => m.Status == MessageStatus.Pending && !Replies.Any(previous =>
            previous.ConversationId == m.ConversationId && previous.Sequence < m.Sequence &&
            (previous.Status == MessageStatus.Pending || previous.Status == MessageStatus.Streaming)));
        var id = await ready.OrderBy(m => m.StartedAtMs).ThenBy(m => m.Sequence)
            .Select(m => (Guid?)m.Id).FirstOrDefaultAsync(cancellationToken);
        if (id is null) return false;
        if (await ready.Where(m => m.Id == id).ExecuteUpdateAsync(s => s.SetProperty(m => m.Status, MessageStatus.Streaming)
            .SetProperty(m => m.StartedAtMs, now).SetProperty(m => m.Version, m => m.Version + 1), cancellationToken) == 0)
            return true;

        var reply = await Replies.AsNoTracking().SingleAsync(m => m.Id == id, cancellationToken);
        var userId = await db.Conversations.Where(c => c.Id == reply.ConversationId).Select(c => c.UserId).SingleAsync(cancellationToken);
        var work = ReadWork(reply);
        var currentWork = work;
        var voice = reply.RealtimeSessionId.HasValue;
        TextAgentRuntimeResult? result;
        try
        {
            result = await agent.RunAsync(new(userId, reply.ConversationId, reply.ClientRequestId!, work.Request,
                work.InputId, work.InputSequence, voice), async text =>
            {
                // A preview that cannot be delivered must not fail a turn whose tools may already have run.
                try { await fragments.PublishAsync(userId, reply.ConversationId, reply.Id, voice, text, cancellationToken); }
                catch (Exception) when (!cancellationToken.IsCancellationRequested) { }
            },
            async acknowledgement =>
            {
                currentWork = currentWork with { Acknowledgement = acknowledgement };
                var metadataJson = JsonSerializer.Serialize(currentWork);
                try
                {
                    await Replies.Where(m => m.Id == reply.Id && m.Status == MessageStatus.Streaming)
                        .ExecuteUpdateAsync(s => s
                            .SetProperty(m => m.Text, m => string.IsNullOrWhiteSpace(m.Text) ? acknowledgement : m.Text)
                            .SetProperty(m => m.MetadataJson, metadataJson)
                            .SetProperty(m => m.Version, m => m.Version + 1),
                            cancellationToken);
                }
                catch (Exception) when (!cancellationToken.IsCancellationRequested) { }
            },
            cancellationToken);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            await SaveReplyAsync(reply.Id, AgentTurnOutcomes.InterruptedOutcome, currentWork,
                clock.GetUtcNow().ToUnixTimeMilliseconds(), cancellationToken);
            throw;
        }
        await SaveReplyAsync(reply.Id, AgentTurnOutcomes.AfterRun(voice, result), currentWork with { Actions = result?.Actions },
            clock.GetUtcNow().ToUnixTimeMilliseconds(), cancellationToken);
        return true;
    }

    private async Task CompleteDelegatedTurnsAsync(long now, CancellationToken cancellationToken)
    {
        var waiting = await Replies.AsNoTracking().Where(m => m.Status == MessageStatus.WaitingForTasks).ToListAsync(cancellationToken);
        foreach (var reply in waiting)
        {
            var work = ReadWork(reply);
            var ids = AgentTurnOutcomes.DelegatedTasks(work.Actions);
            var tasks = await db.Tasks.AsNoTracking().Where(t => t.ConversationId == reply.ConversationId
                && t.CreatedByMessageId == work.InputId && ids.Contains(t.Id))
                .OrderBy(t => t.CreatedAtMs).ThenBy(t => t.Id)
                .Select(t => new DelegatedTaskResult(t.Status, t.ResultSummary, t.ErrorMessage)).ToListAsync(cancellationToken);
            if (AgentTurnOutcomes.AfterTasks(reply.RealtimeSessionId.HasValue, ids.Length, tasks) is { } outcome)
                await SaveReplyAsync(reply.Id, outcome, work, now, cancellationToken);
        }
    }

    private async Task SaveReplyAsync(Guid id, AgentTurnOutcome outcome, Work work, long now, CancellationToken cancellationToken,
        long? expectedVersion = null)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var reply = await Replies.SingleAsync(m => m.Id == id, cancellationToken);
        if (reply.Status is MessageStatus.Completed or MessageStatus.Failed || expectedVersion.HasValue && reply.Version != expectedVersion) return;
        var conversation = await db.Conversations.SingleAsync(c => c.Id == reply.ConversationId, cancellationToken);
        reply.UpdateAgentReply(outcome.Status, outcome.Text,
            JsonSerializer.Serialize(work with { SpokenText = outcome.SpokenText, Error = outcome.Error }), now);
        conversation.RecordActivity(now);
        AddOutbox("message.assistant.created", conversation.UserId, reply, now);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private void AddOutbox(string type, Guid userId, Message message, long now)
    {
        var eventId = Guid.CreateVersion7();
        db.OutboxMessages.Add(OutboxMessage.Create(eventId, type, JsonSerializer.Serialize(new
        {
            eventId,
            occurredAt = now,
            type,
            payload = new
            {
                userId,
                conversationId = message.ConversationId,
                messageId = message.Id,
                sequence = message.Sequence,
                voiceTurn = message.RealtimeSessionId.HasValue
            }
        }), now));
        JarvisTelemetry.RecordOutboxEnqueued(type);
    }

    internal static string? GetAcknowledgement(Message message) =>
        message.Role == MessageRole.Assistant && message.RealtimeSessionId.HasValue
        && message.ClientRequestId is { } key
        && (key.StartsWith(Message.AgentReplyKeyPrefix, StringComparison.Ordinal) || key.StartsWith(LegacyReplyKeyPrefix, StringComparison.Ordinal))
            ? ReadWork(message).Acknowledgement : null;

    private static Work ReadWork(Message reply) => JsonSerializer.Deserialize<Work>(reply.MetadataJson)!;

    private static VoiceAgentTurnResponse Describe(Message reply)
    {
        var work = ReadWork(reply);
        return reply.Status switch
        {
            MessageStatus.Completed => new(reply.Id, "completed", work.Acknowledgement, reply.Text,
                work.SpokenText ?? (work.Actions is { Count: > 0 } ? AgentTurnOutcomes.Delivered : AgentTurnOutcomes.Replied)),
            MessageStatus.Failed => new(reply.Id, "failed", work.Acknowledgement, reply.Text,
                work.SpokenText ?? AgentTurnOutcomes.NotCompleted),
            MessageStatus.WaitingForTasks => new(reply.Id, "delegated", work.Acknowledgement, reply.Text),
            _ => new(reply.Id, "accepted", work.Acknowledgement, null)
        };
    }
}
