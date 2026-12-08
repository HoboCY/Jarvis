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

        var listMemories = AIFunctionFactory.Create(
            async (
                [Description("Maximum number of memory facts to return (1-200, default 50).")] int? limit = null,
                CancellationToken cancellationToken = default) =>
            {
                var result = await memoryService.ListActiveAsync(
                    context.Request.UserId,
                    query: null,
                    limit ?? 50,
                    cancellationToken);
                context.RecordAction(new TextAgentActionResult(
                    "list_memories",
                    true,
                    Detail: $"count={result.Items.Count}"));
                return JsonSerializer.Serialize(result, JsonOptions);
            },
            name: "list_memories",
            description: "List the user's active saved long-term memory facts.");

        var searchMemory = AIFunctionFactory.Create(
            async (
                [Description("Keyword or phrase to search in saved memory keys and values.")] string query,
                [Description("Maximum number of matching memory facts to return (default 20).")] int? limit = null,
                CancellationToken cancellationToken = default) =>
            {
                var result = await memoryService.ListActiveAsync(
                    context.Request.UserId,
                    query,
                    limit ?? 20,
                    cancellationToken);
                context.RecordAction(new TextAgentActionResult(
                    "search_memory",
                    true,
                    Detail: $"count={result.Items.Count}"));
                return JsonSerializer.Serialize(result, JsonOptions);
            },
            name: "search_memory",
            description: "Search active long-term memory facts by keyword.");

        var forgetFact = AIFunctionFactory.Create(
            async (
                [Description("Memory UUID or exact key name of the fact to forget/retract.")] string memoryIdOrKey,
                CancellationToken cancellationToken = default) =>
            {
                if (string.IsNullOrWhiteSpace(memoryIdOrKey))
                {
                    return JsonSerializer.Serialize(new { retracted = false, error = "memoryIdOrKey is required." }, JsonOptions);
                }

                var trimmed = memoryIdOrKey.Trim();
                Guid targetId;
                if (!Guid.TryParse(trimmed, out targetId))
                {
                    var all = await memoryService.ListActiveAsync(context.Request.UserId, trimmed, 200, cancellationToken);
                    var exact = all.Items.FirstOrDefault(item => string.Equals(item.Key, trimmed, StringComparison.OrdinalIgnoreCase))
                        ?? (all.Items.Count > 0 ? all.Items[0] : null);
                    if (exact is null)
                    {
                        context.RecordAction(new TextAgentActionResult("forget_fact", false, Detail: "not_found"));
                        return JsonSerializer.Serialize(new { retracted = false, error = $"No active memory found matching '{trimmed}'." }, JsonOptions);
                    }

                    targetId = exact.MemoryId;
                }

                var result = await memoryService.RetractAsync(
                    context.Request.UserId,
                    targetId,
                    context.NextActionIdempotencyKey("forget_fact"),
                    cancellationToken);

                var succeeded = result.Status is MemoryOperationStatus.Succeeded or MemoryOperationStatus.Replayed;
                context.RecordAction(new TextAgentActionResult(
                    "forget_fact",
                    succeeded,
                    MemoryId: targetId,
                    Detail: succeeded ? $"id={targetId:D}" : result.Detail));

                return JsonSerializer.Serialize(new
                {
                    retracted = succeeded,
                    memoryId = targetId,
                    error = succeeded ? null : result.Detail
                }, JsonOptions);
            },
            name: "forget_fact",
            description: "Forget/retract an active long-term memory fact by its UUID or key.");

        return [rememberFact, listMemories, searchMemory, forgetFact];
    }
}
