using System.ComponentModel;
using System.Text.Json;
using Jarvis.Application.Tasks;
using Jarvis.Contracts;
using Microsoft.Extensions.AI;

namespace Jarvis.Infrastructure.Agent.Plugins;

public sealed class TaskToolsPlugin(TaskService taskService) : IAgentToolPlugin
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public string Name => "tasks";

    public IReadOnlyList<AITool> CreateTools(JarvisAgentTurnContext context)
    {
        var delegateTask = AIFunctionFactory.Create(
            async (
                [Description("Clear, actionable goal for the background task.")] string goal,
                [Description("Optional expected output format or deliverable description.")] string? expectedOutput = null,
                [Description("Required capabilities: deepReasoning, summary, structuredOutput, networkResearch, localFiles, writeFiles, runCommands.")] string[]? requiredCapabilities = null,
                CancellationToken cancellationToken = default) =>
            {
                var requested = (requiredCapabilities ?? ["deepReasoning", "summary"])
                    .Where(capability => !string.IsNullOrWhiteSpace(capability))
                    .Select(capability => capability.Trim())
                    .Where(WorkerRouter.KnownCapabilities.Contains)
                    .Distinct(StringComparer.Ordinal)
                    .ToList();
                if (requested.Count == 0)
                {
                    requested.Add("deepReasoning");
                }

                var requestsLocal = requested.Any(cap => cap is "localFiles" or "writeFiles" or "runCommands");
                var hasRoots = context.Request.AllowedRoots.Count > 0;
                if (requestsLocal && !hasRoots)
                {
                    const string error = "No authorized local workspace folder is selected. Ask the user to pick a workspace folder first or use cloud reasoning capabilities.";
                    context.RecordAction(new TextAgentActionResult("delegate_task", false, Detail: error));
                    return JsonSerializer.Serialize(new { accepted = false, error }, JsonOptions);
                }

                var effective = new List<string>();
                foreach (var capability in requested)
                {
                    if (capability == "writeFiles" && !context.Request.AllowWriteFiles)
                    {
                        continue;
                    }

                    if (capability == "runCommands" && !context.Request.AllowRunCommands)
                    {
                        continue;
                    }

                    effective.Add(capability);
                }

                if (effective.Count == 0)
                {
                    effective.Add(hasRoots ? "localFiles" : "deepReasoning");
                }

                var usesLocal = effective.Any(cap => cap is "localFiles" or "writeFiles" or "runCommands");
                var envelope = usesLocal
                    ? new CapabilityEnvelopeContract(
                        ReadFiles: true,
                        WriteFiles: context.Request.AllowWriteFiles && effective.Contains("writeFiles"),
                        RunCommands: context.Request.AllowRunCommands && effective.Contains("runCommands"),
                        Network: context.Request.AllowNetwork,
                        AllowedRoots: context.Request.AllowedRoots)
                    : null;

                var result = await taskService.CreateAsync(
                    context.Request.UserId,
                    context.NextActionIdempotencyKey("delegate_task"),
                    new CreateTaskRequest(
                        ConversationId: context.Request.ConversationId,
                        SourceMessageIds: [context.Request.UserMessageId],
                        Goal: goal,
                        ExpectedOutput: expectedOutput,
                        RequiredCapabilities: effective,
                        PreferredDeviceId: context.Request.PreferredDeviceId,
                        AttachmentRefs: Array.Empty<string>(),
                        CapabilityEnvelope: envelope),
                    cancellationToken);

                if (result.Status is TaskOperationStatus.Succeeded or TaskOperationStatus.Replayed && result.Value is not null)
                {
                    context.RecordAction(new TextAgentActionResult(
                        "delegate_task",
                        true,
                        TaskId: result.Value.TaskId,
                        Detail: $"worker={result.Value.WorkerKind}"));
                    return JsonSerializer.Serialize(new
                    {
                        accepted = true,
                        taskId = result.Value.TaskId,
                        status = result.Value.Status.ToString(),
                        workerKind = result.Value.WorkerKind.ToString()
                    }, JsonOptions);
                }

                var detail = result.Detail ?? "Task creation failed.";
                context.RecordAction(new TextAgentActionResult("delegate_task", false, Detail: detail));
                return JsonSerializer.Serialize(new { accepted = false, error = detail }, JsonOptions);
            },
            name: "delegate_task",
            description: "Queue a background task on Jarvis Control Plane (Codex local worker or Responses cloud worker) and return its taskId and status.");

        var getTaskStatus = AIFunctionFactory.Create(
            async (
                [Description("UUID of the Jarvis task to inspect.")] string taskId,
                CancellationToken cancellationToken) =>
            {
                if (!Guid.TryParse(taskId, out var parsedId) || parsedId == Guid.Empty)
                {
                    return JsonSerializer.Serialize(new { found = false, error = "Invalid taskId UUID." }, JsonOptions);
                }

                var result = await taskService.GetAsync(context.Request.UserId, parsedId, cancellationToken);
                if (result.Status != TaskOperationStatus.Succeeded || result.Value is null)
                {
                    return JsonSerializer.Serialize(new { found = false }, JsonOptions);
                }

                var task = result.Value;
                return JsonSerializer.Serialize(new
                {
                    found = true,
                    taskId = task.Id,
                    status = task.Status.ToString(),
                    workerKind = task.WorkerKind.ToString(),
                    goal = task.Goal,
                    progressSummary = task.ProgressSummary,
                    resultSummary = task.ResultSummary,
                    errorCode = task.ErrorCode,
                    errorMessage = task.ErrorMessage
                }, JsonOptions);
            },
            name: "get_task_status",
            description: "Read the current status, progress summary, or final result of an existing Jarvis background task.");

        var cancelTask = AIFunctionFactory.Create(
            async (
                [Description("UUID of the Jarvis task to cancel.")] string taskId,
                CancellationToken cancellationToken) =>
            {
                if (!Guid.TryParse(taskId, out var parsedId) || parsedId == Guid.Empty)
                {
                    context.RecordAction(new TextAgentActionResult("cancel_task", false, Detail: "Invalid taskId UUID."));
                    return JsonSerializer.Serialize(new { cancelled = false, error = "Invalid taskId UUID." }, JsonOptions);
                }

                var result = await taskService.CancelAsync(
                    context.Request.UserId,
                    parsedId,
                    context.NextActionIdempotencyKey("cancel_task"),
                    cancellationToken);

                var succeeded = result.Status is TaskOperationStatus.Succeeded or TaskOperationStatus.Replayed;
                context.RecordAction(new TextAgentActionResult(
                    "cancel_task",
                    succeeded,
                    TaskId: parsedId,
                    Detail: succeeded ? null : result.Detail));
                return JsonSerializer.Serialize(new
                {
                    cancelled = succeeded,
                    taskId = parsedId,
                    status = result.Value?.Status.ToString(),
                    error = succeeded ? null : result.Detail
                }, JsonOptions);
            },
            name: "cancel_task",
            description: "Request cancellation of an active Jarvis background task.");

        return [delegateTask, getTaskStatus, cancelTask];
    }
}
