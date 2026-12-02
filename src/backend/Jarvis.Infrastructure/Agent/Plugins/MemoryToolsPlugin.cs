using System.ComponentModel;
using System.Text.Json;
using Jarvis.Application.Memory;
using Jarvis.Contracts;
using Microsoft.Extensions.AI;

namespace Jarvis.Infrastructure.Agent.Plugins;

public sealed class MemoryToolsPlugin(MemoryService memoryService) : IAgentToolPlugin
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public string Name => "memory";

    public IReadOnlyList<AITool> CreateTools(JarvisAgentTurnContext context)
    {
        var rememberFact = AIFunctionFactory.Create(
            async (
                [Description("Short stable key for the user preference or durable fact (e.g. email.vip_senders).")] string key,
                [Description("Non-sensitive durable value explicitly confirmed by the user.")] string value,
                [Description("Whether the fact is sensitive. Sensitive facts require explicit confirmation and are rejected here.")] bool sensitive = false,
                CancellationToken cancellationToken = default) =>
            {
                var result = await memoryService.SaveAsync(
                    context.Request.UserId,
                    context.NextActionIdempotencyKey("remember_fact"),
                    new CreateMemoryFactRequest(key, value, context.Request.UserMessageId, sensitive),
                    allowSensitive: false,
                    cancellationToken);

                var succeeded = result.Status is MemoryOperationStatus.Succeeded or MemoryOperationStatus.Replayed
                    && result.Value is not null;
                context.RecordAction(new TextAgentActionResult(
                    "remember_fact",
                    succeeded,
                    MemoryId: result.Value?.MemoryId,
                    Detail: succeeded ? null : result.Detail));

                return JsonSerializer.Serialize(new
                {
                    saved = succeeded,
                    memoryId = result.Value?.MemoryId,
                    error = succeeded ? null : result.Detail
                }, JsonOptions);
            },
            name: "remember_fact",
            description: "Store an explicitly confirmed non-sensitive long-term fact or triage preference for the user.");

        return [rememberFact];
    }
}
