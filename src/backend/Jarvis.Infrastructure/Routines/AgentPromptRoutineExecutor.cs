using Jarvis.Application.Conversations;
using Jarvis.Application.Routines;
using Microsoft.Extensions.DependencyInjection;

namespace Jarvis.Infrastructure.Routines;

public sealed class AgentPromptRoutineExecutor(IServiceScopeFactory scopeFactory) : IRoutinePromptExecutor
{
    public async Task<(bool Succeeded, string Output, string? Error)> ExecutePromptAsync(
        Guid userId,
        Guid? targetConversationId,
        string prompt,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(prompt))
        {
            return (false, string.Empty, "Routine prompt cannot be empty.");
        }

        await using var scope = scopeFactory.CreateAsyncScope();
        var agentRuntime = scope.ServiceProvider.GetRequiredService<ITextAgentRuntime>();

        var request = new TextAgentRuntimeRequest(
            UserId: userId,
            ConversationId: targetConversationId ?? Guid.Empty,
            UserMessageId: Guid.CreateVersion7(),
            TurnIdempotencyKey: $"routine:{Guid.CreateVersion7():N}",
            UserText: prompt,
            SystemInstructions: TextAgentService.TextAgentFixedInstructions + "\n\n[Routine execution]\nYou are running inside a scheduled routine. Produce a concise, actionable Chinese summary.",
            HistoryMessages: [],
            PreferredDeviceId: null,
            AllowedRoots: [],
            AllowWriteFiles: false,
            AllowRunCommands: false,
            AllowNetwork: true);

        var result = await agentRuntime.RunTurnAsync(
            request,
            _ => Task.CompletedTask,
            _ => Task.CompletedTask,
            cancellationToken);

        return result.Succeeded
            ? (true, result.AssistantText, null)
            : (false, string.Empty, result.ErrorMessage ?? result.ErrorCode ?? "Routine agent run failed.");
    }
}
