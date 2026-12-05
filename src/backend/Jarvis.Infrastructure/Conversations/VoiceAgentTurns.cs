using System.Text.Json;
using Jarvis.Application.Conversations;
using Jarvis.Contracts;
using Jarvis.Domain.Conversations;
using Jarvis.Domain.Outbox;
using Jarvis.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using TaskState = Jarvis.Domain.Tasks.TaskStatus;

namespace Jarvis.Infrastructure.Conversations;

public sealed class VoiceAgentTurns(JarvisDbContext db, TimeProvider clock, VoiceAgentWorker worker) : IVoiceAgentTurns
{
    private const string Acknowledgement = "收到，我来处理。";
    private const string Delivered = "任务已完成，结果已发到当前对话。";
    private const string NotCompleted = "任务未能完成，详情已发到当前对话。";
    private const string Partial = "任务未能全部完成，详情已发到当前对话。";
    private const string Interrupted = "这次处理已中断，部分操作可能已经执行。";
    private sealed record Work(Guid InputId, long InputSequence, TextAgentTurnRequest Request, string Acknowledgement,
        IReadOnlyList<TextAgentActionResult>? Actions = null, string? SpokenText = null);

    private IQueryable<Message> Replies => db.Messages.Where(m => m.RealtimeSessionId != null
        && m.Role == MessageRole.Assistant && m.ClientRequestId != null && m.ClientRequestId.StartsWith("voice-agent:"));

    public async Task<(TextAgentTurnStatus Status, VoiceAgentTurnResponse? Turn)> AcceptAsync(
        Guid userId, Guid conversationId, Guid sessionId, TextAgentTurnRequest request, CancellationToken cancellationToken)
    {
        // SQLite's immediate write transaction serializes admission, including two clients replaying an item.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var conversation = await db.Conversations.SingleOrDefaultAsync(c => c.Id == conversationId && c.UserId == userId
            && db.RealtimeSessions.Any(s => s.Id == sessionId && s.ConversationId == c.Id), cancellationToken);
        if (conversation is null) return (TextAgentTurnStatus.NotFound, null);

        var input = await db.Messages.SingleOrDefaultAsync(m => m.ConversationId == conversationId
            && m.ExternalItemId == request.ClientRequestId, cancellationToken);
        if (input is not null)
        {
            var key = $"voice-agent:{input.Id:D}";
            var existing = await Replies.AsNoTracking().SingleOrDefaultAsync(m => m.ConversationId == conversationId
                && m.RealtimeSessionId == sessionId && m.ClientRequestId == key, cancellationToken);
            if (existing is null || JsonSerializer.Serialize(ReadWork(existing).Request) != JsonSerializer.Serialize(request))
                return (TextAgentTurnStatus.Conflict, null);
            return (TextAgentTurnStatus.Replayed, Describe(existing));
        }

        var sequence = await db.Messages.Where(m => m.ConversationId == conversationId)
            .MaxAsync(m => (long?)m.Sequence, cancellationToken) ?? 0;
        var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
        input = Message.CreateRealtimeMessage(Guid.CreateVersion7(), conversationId, sessionId, MessageRole.User,
            MessageInputModality.Voice, null, MessageStatus.Completed, request.Text, request.ClientRequestId, sequence + 1, now);
        var reply = Message.QueueVoiceReply(input, Acknowledgement,
            JsonSerializer.Serialize(new Work(input.Id, input.Sequence, request, Acknowledgement)), now);
        db.Messages.AddRange(input, reply);
        conversation.RecordActivity(now);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        worker.Notify();
        return (TextAgentTurnStatus.Succeeded, Describe(reply));
    }

    public async Task<VoiceAgentTurnResponse?> GetAsync(Guid userId, Guid conversationId, Guid turnId, CancellationToken cancellationToken)
    {
        var reply = await Replies.AsNoTracking().SingleOrDefaultAsync(m => m.Id == turnId && m.ConversationId == conversationId
            && db.Conversations.Any(c => c.Id == conversationId && c.UserId == userId), cancellationToken);
        return reply is null ? null : Describe(reply);
    }

    internal async Task<bool> RunNextAsync(TextAgentService agent, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
        // The harness limits a call to ten minutes. A lost worker must never replay possibly applied tools.
        var cutoff = now - (long)TimeSpan.FromMinutes(12).TotalMilliseconds;
        var interrupted = await Replies.AsNoTracking().Where(m => m.Status == MessageStatus.Streaming && m.StartedAtMs < cutoff)
            .ToListAsync(cancellationToken);
        foreach (var stale in interrupted)
            await SaveReplyAsync(stale.Id, MessageStatus.Failed, Interrupted, ReadWork(stale), now, cancellationToken, stale.Version);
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
        TextAgentRuntimeResult? result;
        try
        {
            result = await agent.RunAcceptedTurnAsync(userId, reply.ConversationId, reply.ClientRequestId!,
                work.Request, work.InputId, work.InputSequence, voice: true, cancellationToken);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            await SaveReplyAsync(reply.Id, MessageStatus.Failed, Interrupted, work,
                clock.GetUtcNow().ToUnixTimeMilliseconds(), cancellationToken);
            throw;
        }
        work = work with { Actions = result?.Actions };
        var status = MessageStatus.Completed;
        if (DelegatedTasks(work).Length > 0)
            status = MessageStatus.WaitingForTasks;
        else if (result is not { Succeeded: true } || result.ReplyKind == VoiceReplyKind.Incomplete
            || (result.Actions.Count > 0 && result.Actions.All(a => !a.Succeeded)))
            status = MessageStatus.Failed;

        var text = result is { Succeeded: true } ? result.AssistantText :
            status == MessageStatus.WaitingForTasks ? "已创建后台任务，正在等待执行结果。" : "这次指令未能完成，请查看会话后再试。";
        if (status == MessageStatus.Completed)
            work = work with { SpokenText = CompletedSpeech(result!) };
        else if (status == MessageStatus.Failed && result?.Actions.Any(a => a.Succeeded) == true)
            work = work with { SpokenText = Partial };
        await SaveReplyAsync(reply.Id, status, text, work, clock.GetUtcNow().ToUnixTimeMilliseconds(), cancellationToken);
        return true;
    }

    private async Task CompleteDelegatedTurnsAsync(long now, CancellationToken cancellationToken)
    {
        var waiting = await Replies.AsNoTracking().Where(m => m.Status == MessageStatus.WaitingForTasks).ToListAsync(cancellationToken);
        foreach (var reply in waiting)
        {
            var work = ReadWork(reply);
            var ids = DelegatedTasks(work);
            var tasks = await db.Tasks.AsNoTracking().Where(t => t.ConversationId == reply.ConversationId
                && t.CreatedByMessageId == work.InputId && ids.Contains(t.Id))
                .OrderBy(t => t.CreatedAtMs).ThenBy(t => t.Id).ToListAsync(cancellationToken);
            if (tasks.Any(t => t.Status is not (TaskState.Succeeded or TaskState.Failed or TaskState.Cancelled))) continue;
            var success = tasks.Count == ids.Length && tasks.All(t => t.Status == TaskState.Succeeded);
            var lines = tasks.Select(t => t.Status switch
            {
                TaskState.Succeeded => t.ResultSummary ?? "后台任务已完成。",
                TaskState.Cancelled => "后台任务已取消。",
                _ => "后台任务执行失败。" + t.ErrorMessage
            }).ToList();
            if (tasks.Count != ids.Length) lines.Add("部分后台任务的结果暂时无法确认。");
            var speech = success ? Delivered : NotCompleted;
            if (tasks.Count == ids.Length && tasks.All(t => t.Status == TaskState.Cancelled))
                speech = "任务已取消，详情已发到当前对话。";
            else if (!success && tasks.Any(t => t.Status == TaskState.Succeeded))
                speech = Partial;
            await SaveReplyAsync(reply.Id, success ? MessageStatus.Completed : MessageStatus.Failed,
                string.Join("\n", lines), work with { SpokenText = speech }, now, cancellationToken);
        }
    }

    private static Guid[] DelegatedTasks(Work work) => work.Actions?
        .Where(a => a is { Type: "delegate_task", Succeeded: true, TaskId: not null })
        .Select(a => a.TaskId!.Value).Distinct().ToArray() ?? [];

    private async Task SaveReplyAsync(Guid id, MessageStatus status, string text, Work work, long now, CancellationToken cancellationToken,
        long? expectedVersion = null)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var reply = await Replies.SingleAsync(m => m.Id == id, cancellationToken);
        if (reply.Status is MessageStatus.Completed or MessageStatus.Failed || expectedVersion.HasValue && reply.Version != expectedVersion) return;
        var conversation = await db.Conversations.SingleAsync(c => c.Id == reply.ConversationId, cancellationToken);
        reply.UpdateVoiceReply(status, text, JsonSerializer.Serialize(work), now);
        conversation.RecordActivity(now);
        var eventId = Guid.CreateVersion7();
        const string type = "message.assistant.created";
        db.OutboxMessages.Add(OutboxMessage.Create(eventId, type, JsonSerializer.Serialize(new
        {
            eventId,
            occurredAt = now,
            type,
            payload = new
            {
                userId = conversation.UserId,
                conversationId = conversation.Id,
                messageId = reply.Id,
                sequence = reply.Sequence,
                voiceTurn = true
            }
        }), now));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    internal static string? GetAcknowledgement(Message message) =>
        message.Role == MessageRole.Assistant && message.RealtimeSessionId.HasValue
        && message.ClientRequestId?.StartsWith("voice-agent:", StringComparison.Ordinal) == true
            ? ReadWork(message).Acknowledgement : null;

    private static Work ReadWork(Message reply) => JsonSerializer.Deserialize<Work>(reply.MetadataJson)!;

    private static string CompletedSpeech(TextAgentRuntimeResult result)
    {
        if (result.Actions.Any(a => a is { Type: "propose_email_action", Succeeded: true }))
            return "操作建议已发到当前对话，等你确认。";
        if (result.Actions.Count == 0 && result.ReplyKind is VoiceReplyKind.Dialogue or VoiceReplyKind.NeedsInput)
            return result.AssistantText;
        if (result.ReplyKind == VoiceReplyKind.NeedsInput)
            return "还需要你补充信息，请看对话里的问题。";
        if (result.Actions.Any(a => !a.Succeeded)) return Partial;
        if (result.Actions.Any(a => a.Type == "cancel_task"))
            return "取消请求已提交，详情已发到当前对话。";
        return result.Actions.Count > 0 || result.ReplyKind == VoiceReplyKind.TaskResult ? Delivered : "回复已发到当前对话。";
    }

    private static VoiceAgentTurnResponse Describe(Message reply)
    {
        var work = ReadWork(reply);
        return reply.Status switch
        {
            MessageStatus.Completed => new(reply.Id, "completed", work.Acknowledgement, reply.Text,
                work.SpokenText ?? (work.Actions is { Count: > 0 } ? Delivered : "回复已发到当前对话。")),
            MessageStatus.Failed => new(reply.Id, "failed", work.Acknowledgement, reply.Text, work.SpokenText ?? NotCompleted),
            MessageStatus.WaitingForTasks => new(reply.Id, "delegated", work.Acknowledgement, reply.Text),
            _ => new(reply.Id, "accepted", work.Acknowledgement, null)
        };
    }
}
