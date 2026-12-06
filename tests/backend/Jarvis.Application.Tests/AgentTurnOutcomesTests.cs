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
}
