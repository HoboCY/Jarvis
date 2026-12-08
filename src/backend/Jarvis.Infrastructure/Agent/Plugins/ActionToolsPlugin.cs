using System.ComponentModel;
using System.Text.Json;
using Jarvis.Application.Actions;
using Jarvis.Contracts;
using Microsoft.Extensions.AI;

namespace Jarvis.Infrastructure.Agent.Plugins;

public sealed class ActionToolsPlugin(ExternalActionService actionService) : IAgentToolPlugin
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public string Name => "actions";

    public IReadOnlyList<AITool> CreateTools(JarvisAgentTurnContext context)
    {
        var listPending = AIFunctionFactory.Create(
            async (CancellationToken cancellationToken = default) =>
            {
                var list = await actionService.ListAsync(context.Request.UserId, "pending", 25, cancellationToken);
                context.RecordAction(new TextAgentActionResult(
                    "list_pending_actions",
                    true,
                    Detail: $"count={list.Items.Count}"));
                return JsonSerializer.Serialize(list, JsonOptions);
            },
            name: "list_pending_actions",
            description: "List pending external action proposals (email archive/draft/move or calendar creation) awaiting user confirmation.");

        var approveAction = AIFunctionFactory.Create(
            async (
                [Description("UUID of the pending external action proposal to approve and execute.")] string actionId,
                [Description("Set true to also mark the skill as TrustedAutoRun when approving a skill.run proposal.")] bool trustSkill = false,
                CancellationToken cancellationToken = default) =>
            {
                if (!Guid.TryParse(actionId, out var parsedId))
                {
                    return JsonSerializer.Serialize(new { executed = false, error = "Invalid actionId UUID." }, JsonOptions);
                }

                var result = await actionService.ApproveAndExecuteAsync(
                    context.Request.UserId,
                    parsedId,
                    context.Request.TurnIdempotencyKey,
                    cancellationToken,
                    trustSkill);

                var succeeded = result.Status == ExternalActionOperationStatus.Succeeded
                    && result.Value is not null
                    && string.Equals(result.Value.Status, "succeeded", StringComparison.OrdinalIgnoreCase);

                context.RecordAction(new TextAgentActionResult(
                    "approve_pending_action",
                    succeeded,
                    Detail: succeeded ? result.Value!.ResultSummary : (result.Value?.ErrorMessage ?? result.Detail)));

                return JsonSerializer.Serialize(new
                {
                    executed = succeeded,
                    action = result.Value,
                    error = succeeded ? null : (result.Value?.ErrorMessage ?? result.Detail)
                }, JsonOptions);
            },
            name: "approve_pending_action",
            description: "Execute a previously proposed external action ONLY after the user explicitly confirms in a follow-up message.");

        var rejectAction = AIFunctionFactory.Create(
            async (
                [Description("UUID of the pending external action proposal to reject/cancel.")] string actionId,
                CancellationToken cancellationToken = default) =>
            {
                if (!Guid.TryParse(actionId, out var parsedId))
                {
                    return JsonSerializer.Serialize(new { rejected = false, error = "Invalid actionId UUID." }, JsonOptions);
                }

                var result = await actionService.RejectAsync(context.Request.UserId, parsedId, cancellationToken);
                var succeeded = result.Status == ExternalActionOperationStatus.Succeeded;
                context.RecordAction(new TextAgentActionResult(
                    "reject_pending_action",
                    succeeded,
                    Detail: succeeded ? $"id={parsedId:D}" : result.Detail));

                return JsonSerializer.Serialize(new
                {
                    rejected = succeeded,
                    action = result.Value,
                    error = succeeded ? null : result.Detail
                }, JsonOptions);
            },
            name: "reject_pending_action",
            description: "Reject/cancel a pending external action proposal so it will not be executed.");

        return [listPending, approveAction, rejectAction];
    }
}
