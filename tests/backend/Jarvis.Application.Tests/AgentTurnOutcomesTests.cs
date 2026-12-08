using Jarvis.Application.Conversations;
using Jarvis.Contracts;
using Jarvis.Domain.Conversations;
using Xunit;
using TaskState = Jarvis.Domain.Tasks.TaskStatus;

namespace Jarvis.Application.Tests;

public sealed class AgentTurnOutcomesTests
{
    private static readonly TextAgentActionResult ToolSucceeded = new("list_emails", true);
    private static readonly TextAgentActionResult ToolFailed = new("list_emails", false);
    private static readonly TextAgentActionResult Delegation = new("delegate_task", true, TaskId: Guid.NewGuid());

    private static TextAgentRuntimeResult Reply(VoiceReplyKind kind = VoiceReplyKind.Unspecified, params TextAgentActionResult[] actions) =>
        new(true, "回复原文", actions, ReplyKind: kind);

    [Fact]
    public void ATurnWithoutAReplyFailsAndCarriesTheErrorForBothEntries()
    {
        var noReply = new TextAgentRuntimeResult(false, "", [ToolSucceeded], ErrorMessage: "provider down");

        var typed = AgentTurnOutcomes.AfterRun(voice: false, noReply);
        var spoken = AgentTurnOutcomes.AfterRun(voice: true, noReply);
        var lost = AgentTurnOutcomes.AfterRun(voice: false, null);

        Assert.Equal((MessageStatus.Failed, "provider down", null), (typed.Status, typed.Error, typed.SpokenText));
        Assert.Equal((MessageStatus.Failed, "provider down", AgentTurnOutcomes.Partial), (spoken.Status, spoken.Error, spoken.SpokenText));
        Assert.Equal(MessageStatus.Failed, lost.Status);
        Assert.NotNull(lost.Error);
    }

    [Fact]
    public void ATypedReplyStaysCompletedEvenWhenEveryToolFailedButAVoiceReplyDoesNot()
    {
        var typed = AgentTurnOutcomes.AfterRun(voice: false, Reply(VoiceReplyKind.Unspecified, ToolFailed));
        var spoken = AgentTurnOutcomes.AfterRun(voice: true, Reply(VoiceReplyKind.Unspecified, ToolFailed));

        Assert.Equal(new AgentTurnOutcome(MessageStatus.Completed, "回复原文"), typed);
        Assert.Equal(new AgentTurnOutcome(MessageStatus.Failed, "回复原文"), spoken);
    }

    [Fact]
    public void ADelegatingTurnWaitsForItsTasksWithoutSpeechOrError()
    {
        foreach (var voice in new[] { false, true })
        {
            Assert.Equal(new AgentTurnOutcome(MessageStatus.WaitingForTasks, "回复原文"),
                AgentTurnOutcomes.AfterRun(voice, Reply(VoiceReplyKind.TaskResult, Delegation)));
        }
    }

    [Theory]
    [InlineData(VoiceReplyKind.TaskResult, false, AgentTurnOutcomes.Delivered)]
    [InlineData(VoiceReplyKind.Dialogue, false, "回复原文")]
    [InlineData(VoiceReplyKind.NeedsInput, false, "回复原文")]
    [InlineData(VoiceReplyKind.NeedsInput, true, "还需要你补充信息，请看对话里的问题。")]
    [InlineData(VoiceReplyKind.Unspecified, false, AgentTurnOutcomes.Replied)]
    [InlineData(VoiceReplyKind.Unspecified, true, AgentTurnOutcomes.Delivered)]
    public void ACompletedVoiceTurnSpeaksAShortVerdict(VoiceReplyKind kind, bool usedTool, string speech)
    {
        var outcome = AgentTurnOutcomes.AfterRun(voice: true, usedTool ? Reply(kind, ToolSucceeded) : Reply(kind));

        Assert.Equal(new AgentTurnOutcome(MessageStatus.Completed, "回复原文", speech), outcome);
    }

    [Fact]
    public void DelegatedTasksSettleTheTurnOnlyOnceAllAreTerminal()
    {
        DelegatedTaskResult done = new(TaskState.Succeeded, "结果一", null);
        DelegatedTaskResult failed = new(TaskState.Failed, null, "文件无法打开。");
        DelegatedTaskResult cancelled = new(TaskState.Cancelled, null, null);
        DelegatedTaskResult running = new(TaskState.Running, null, null);

        Assert.Null(AgentTurnOutcomes.AfterTasks(voice: true, 2, [done, running]));
        Assert.Equal(new AgentTurnOutcome(MessageStatus.Completed, "结果一", AgentTurnOutcomes.Delivered),
            AgentTurnOutcomes.AfterTasks(voice: true, 1, [done]));
        Assert.Equal(new AgentTurnOutcome(MessageStatus.Completed, "结果一"),
            AgentTurnOutcomes.AfterTasks(voice: false, 1, [done]));
        Assert.Equal(new AgentTurnOutcome(MessageStatus.Failed, "结果一\n后台任务执行失败。文件无法打开。", AgentTurnOutcomes.Partial),
            AgentTurnOutcomes.AfterTasks(voice: true, 2, [done, failed]));
        Assert.Equal(new AgentTurnOutcome(MessageStatus.Failed, "后台任务已取消。", "任务已取消，详情已发到当前对话。"),
            AgentTurnOutcomes.AfterTasks(voice: true, 1, [cancelled]));
        Assert.Equal(new AgentTurnOutcome(MessageStatus.Failed, "结果一\n部分后台任务的结果暂时无法确认。", AgentTurnOutcomes.Partial),
            AgentTurnOutcomes.AfterTasks(voice: true, 2, [done]));
    }

    [Theory]
    [InlineData("list_emails", "好的，我帮你查一下邮件。")]
    [InlineData("read_email", "好的，我打开邮件看一下。")]
    [InlineData("mark_emails_read", "好的，我帮你标记已读。")]
    [InlineData("propose_email_action", "好的，我来准备操作确认。")]
    [InlineData("list_email_accounts", "好的，我查一下邮箱连接状态。")]
    [InlineData("get_email_monitor_status", "好的，我看一下邮件监控设置。")]
    [InlineData("configure_email_monitor", "好的，我看一下邮件监控设置。")]
    [InlineData("delegate_task", "好的，我帮你安排后台任务。")]
    [InlineData("get_task_status", "好的，我查一下任务进度。")]
    [InlineData("cancel_task", "好的，我帮你取消这个任务。")]
    [InlineData("remember_fact", null)]
    [InlineData("upsert_reminder", null)]
    [InlineData("list_reminders", null)]
    [InlineData("complete_reminder", null)]
    [InlineData("dismiss_reminder", null)]
    [InlineData("web_search", "好的，我帮你上网查一下。")]
    [InlineData("fetch_webpage", "好的，我打开网页看一下。")]
    [InlineData("list_calendar_events", "好的，我帮你查一下日程。")]
    [InlineData("find_free_slots", "好的，我帮你查一下日程。")]
    [InlineData("propose_calendar_event", "好的，我来准备日程创建确认。")]
    [InlineData("approve_pending_action", "好的，我来执行你批准的操作。")]
    [InlineData("reject_pending_action", null)]
    [InlineData("list_pending_actions", null)]
    [InlineData("run_routine_now", "好的，我来执行定时例程并生成简报。")]
    [InlineData("list_routines", null)]
    [InlineData("upsert_routine", null)]
    [InlineData("delete_routine", null)]
    [InlineData("list_memories", null)]
    [InlineData("search_memory", null)]
    [InlineData("forget_fact", null)]
    [InlineData("mcp__github__list_issues", "好的，我调用外部工具查一下。")]
    [InlineData("custom_tool", AgentTurnOutcomes.Acknowledgement)]
    [InlineData(null, null)]
    [InlineData("   ", null)]
    public void AcknowledgementForToolMatchesActionIntent(string? toolName, string? expected)
    {
        Assert.Equal(expected, AgentTurnOutcomes.AcknowledgementForTool(toolName));
    }

    [Fact]
    public void CompletedVoiceTurnUsesSpokenSummaryWhenProvidedUnlessAToolPartiallyFailed()
    {
        var taskWithTools = new TextAgentRuntimeResult(true, "### 🔴 最紧急\n- DMIT 账单", [ToolSucceeded],
            ReplyKind: VoiceReplyKind.TaskResult, SpokenSummary: "有两件要处理：DMIT 账单 10 号到期。");
        var taskWithoutTools = new TextAgentRuntimeResult(true, "完整总结", [],
            ReplyKind: VoiceReplyKind.TaskResult, SpokenSummary: "简短播报总结。");
        var dialogue = new TextAgentRuntimeResult(true, "书面详情", [],
            ReplyKind: VoiceReplyKind.Dialogue, SpokenSummary: "口语简答。");
        var needsInput = new TextAgentRuntimeResult(true, "问题详情", [ToolSucceeded],
            ReplyKind: VoiceReplyKind.NeedsInput, SpokenSummary: "请告诉我选哪个邮箱。");
        var proposeEmail = new TextAgentRuntimeResult(true, "确认单", [new TextAgentActionResult("propose_email_action", true)],
            ReplyKind: VoiceReplyKind.TaskResult, SpokenSummary: "草稿已拟好，等你确认。");
        var partialFailure = new TextAgentRuntimeResult(true, "部分失败", [ToolSucceeded, ToolFailed],
            ReplyKind: VoiceReplyKind.TaskResult, SpokenSummary: "不应覆盖部分失败提示。");

        Assert.Equal("有两件要处理：DMIT 账单 10 号到期。", AgentTurnOutcomes.AfterRun(voice: true, taskWithTools).SpokenText);
        Assert.Equal("简短播报总结。", AgentTurnOutcomes.AfterRun(voice: true, taskWithoutTools).SpokenText);
        Assert.Equal("口语简答。", AgentTurnOutcomes.AfterRun(voice: true, dialogue).SpokenText);
        Assert.Equal("请告诉我选哪个邮箱。", AgentTurnOutcomes.AfterRun(voice: true, needsInput).SpokenText);
        Assert.Equal("草稿已拟好，等你确认。", AgentTurnOutcomes.AfterRun(voice: true, proposeEmail).SpokenText);
        Assert.Equal(AgentTurnOutcomes.Partial, AgentTurnOutcomes.AfterRun(voice: true, partialFailure).SpokenText);
    }
}
