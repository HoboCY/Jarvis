using Jarvis.Contracts;
using Jarvis.Domain.Conversations;
using TaskState = Jarvis.Domain.Tasks.TaskStatus;

namespace Jarvis.Application.Conversations;

/// <summary>An admitted turn as handed to the Agent, whichever entry it came through.</summary>
public sealed record AcceptedAgentTurn(
    Guid UserId,
    Guid ConversationId,
    string Key,
    TextAgentTurnRequest Request,
    Guid InputMessageId,
    long InputSequence,
    bool Voice);

/// <summary>What a turn's reply becomes. <see cref="Error"/> is set only when the Agent produced no reply at all.</summary>
public sealed record AgentTurnOutcome(MessageStatus Status, string Text, string? SpokenText = null, string? Error = null);

public sealed record DelegatedTaskResult(TaskState Status, string? ResultSummary, string? ErrorMessage);

/// <summary>Decides how a turn ends. Pure, so the rules can be tested without a database or a model.</summary>
public static class AgentTurnOutcomes
{
    public const string Acknowledgement = "收到，我来处理。";
    public const string Delivered = "任务已完成，结果已发到当前对话。";
    public const string Replied = "回复已发到当前对话。";
    public const string NotCompleted = "任务未能完成，详情已发到当前对话。";
    public const string Partial = "任务未能全部完成，详情已发到当前对话。";
    public const string Interrupted = "这次处理已中断，部分操作可能已经执行。";

    public static string? AcknowledgementForTool(string? toolName) => toolName switch
    {
        "list_emails" => "好的，我帮你查一下邮件。",
        "read_email" => "好的，我打开邮件看一下。",
        "mark_emails_read" => "好的，我帮你标记已读。",
        "propose_email_action" => "好的，我来准备操作确认。",
        "list_email_accounts" => "好的，我查一下邮箱连接状态。",
        "get_email_monitor_status" or "configure_email_monitor" => "好的，我看一下邮件监控设置。",
        "delegate_task" => "好的，我帮你安排后台任务。",
        "get_task_status" => "好的，我查一下任务进度。",
        "cancel_task" => "好的，我帮你取消这个任务。",
        "remember_fact" => null,
        "upsert_reminder" or "list_reminders" or "complete_reminder" or "dismiss_reminder" => null,
        "web_search" => "好的，我帮你上网查一下。",
        "fetch_webpage" => "好的，我打开网页看一下。",
        "list_calendar_events" or "find_free_slots" => "好的，我帮你查一下日程。",
        "propose_calendar_event" => "好的，我来准备日程创建确认。",
        "approve_pending_action" => "好的，我来执行你批准的操作。",
        "reject_pending_action" or "list_pending_actions" => null,
        "run_routine_now" => "好的，我来执行定时例程并生成简报。",
        "list_routines" or "upsert_routine" or "delete_routine" => null,
        "list_memories" or "search_memory" or "forget_fact" => null,
        "list_project_profiles" => null,
        "list_skills" or "read_skill" or "list_available_secrets" => null,
        "save_skill" => "好的，我来整理并保存这个技能。",
        "run_skill" => "好的，我来执行这个技能。",
        "propose_script_run" => "好的，我来准备脚本执行确认。",
        "propose_mcp_server" => "好的，我来准备 MCP 服务安装确认。",
        _ when toolName is not null && toolName.StartsWith("mcp__", StringComparison.Ordinal) => "好的，我调用外部工具查一下。",
        _ when !string.IsNullOrWhiteSpace(toolName) => Acknowledgement,
        _ => null
    };

    public static AgentTurnOutcome InterruptedOutcome { get; } = new(MessageStatus.Failed, Interrupted, Error: Interrupted);

    public static Guid[] DelegatedTasks(IReadOnlyList<TextAgentActionResult>? actions) => actions?
        .Where(a => a is { Type: "delegate_task", Succeeded: true, TaskId: not null })
        .Select(a => a.TaskId!.Value).Distinct().ToArray() ?? [];

    public static AgentTurnOutcome AfterRun(bool voice, TextAgentRuntimeResult? result)
    {
        var replied = result is { Succeeded: true };
        if (DelegatedTasks(result?.Actions).Length > 0)
            return new(MessageStatus.WaitingForTasks, replied ? result!.AssistantText : "已创建后台任务，正在等待执行结果。");
        if (!replied)
            return new(MessageStatus.Failed, "这次指令未能完成，请查看会话后再试。",
                voice && result?.Actions.Any(a => a.Succeeded) == true ? Partial : null,
                result?.ErrorMessage ?? "The backend agent did not complete this turn.");
        // A typed reply stays readable history even when a tool failed. Only voice needs a spoken verdict.
        if (!voice) return new(MessageStatus.Completed, result!.AssistantText);
        if (result!.ReplyKind == VoiceReplyKind.Incomplete || (result.Actions.Count > 0 && result.Actions.All(a => !a.Succeeded)))
            return new(MessageStatus.Failed, result.AssistantText, result.Actions.Any(a => a.Succeeded) ? Partial : null);
        return new(MessageStatus.Completed, result.AssistantText, CompletedSpeech(result));
    }

    /// <summary>Returns null while any delegated task is still running.</summary>
    public static AgentTurnOutcome? AfterTasks(bool voice, int expected, IReadOnlyList<DelegatedTaskResult> tasks)
    {
        if (tasks.Any(t => t.Status is not (TaskState.Succeeded or TaskState.Failed or TaskState.Cancelled))) return null;
        var all = tasks.Count == expected;
        var success = all && tasks.All(t => t.Status == TaskState.Succeeded);
        var lines = tasks.Select(t => t.Status switch
        {
            TaskState.Succeeded => t.ResultSummary ?? "后台任务已完成。",
            TaskState.Cancelled => "后台任务已取消。",
            _ => "后台任务执行失败。" + t.ErrorMessage
        }).ToList();
        if (!all) lines.Add("部分后台任务的结果暂时无法确认。");
        var speech = success ? Delivered : NotCompleted;
        if (all && tasks.All(t => t.Status == TaskState.Cancelled))
            speech = "任务已取消，详情已发到当前对话。";
        else if (!success && tasks.Any(t => t.Status == TaskState.Succeeded))
            speech = Partial;
        return new(success ? MessageStatus.Completed : MessageStatus.Failed, string.Join("\n", lines), voice ? speech : null);
    }

    private static string CompletedSpeech(TextAgentRuntimeResult result)
    {
        var summary = string.IsNullOrWhiteSpace(result.SpokenSummary) ? null : result.SpokenSummary.Trim();
        if (result.Actions.Any(a => a is { Type: "propose_email_action" or "propose_calendar_event", Succeeded: true }))
            return summary ?? "操作建议已发到当前对话，等你确认。";
        if (result.Actions.Count == 0 && result.ReplyKind is VoiceReplyKind.Dialogue or VoiceReplyKind.NeedsInput)
            return summary ?? result.AssistantText;
        if (result.ReplyKind == VoiceReplyKind.NeedsInput)
            return summary ?? "还需要你补充信息，请看对话里的问题。";
        if (result.Actions.Any(a => !a.Succeeded)) return Partial;
        if (result.Actions.Any(a => a.Type == "cancel_task"))
            return summary ?? "取消请求已提交，详情已发到当前对话。";
        if (summary is not null)
            return summary;
        return result.Actions.Count > 0 || result.ReplyKind == VoiceReplyKind.TaskResult ? Delivered : Replied;
    }
}
