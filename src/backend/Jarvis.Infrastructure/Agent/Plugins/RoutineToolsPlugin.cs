using System.ComponentModel;
using System.Text.Json;
using Jarvis.Application.Routines;
using Jarvis.Contracts;
using Microsoft.Extensions.AI;

namespace Jarvis.Infrastructure.Agent.Plugins;

public sealed class RoutineToolsPlugin(RoutineService routineService) : IAgentToolPlugin
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public string Name => "routines";

    public IReadOnlyList<AITool> CreateTools(JarvisAgentTurnContext context)
    {
        var listRoutines = AIFunctionFactory.Create(
            async (CancellationToken cancellationToken = default) =>
            {
                var result = await routineService.ListAsync(context.Request.UserId, cancellationToken);
                context.RecordAction(new TextAgentActionResult(
                    "list_routines",
                    true,
                    Detail: $"count={result.Items.Count}"));
                return JsonSerializer.Serialize(result, JsonOptions);
            },
            name: "list_routines",
            description: "List the user's configured scheduled routines and daily briefings.");

        var upsertRoutine = AIFunctionFactory.Create(
            async (
                [Description("Unique name for the routine (e.g. '晨间简报', '周五周报提醒').")] string name,
                [Description("Action kind: 'dailyBriefing' (calendar+reminders+unread emails), 'agentPrompt' (custom prompt), or 'skill' (zero-token trusted skill execution).")] string actionKind,
                [Description("Schedule kind: 'daily', 'weekdays', 'weekly', or 'intervalMinutes'.")] string scheduleKind,
                [Description("Hour of day (0-23) in local timezone (default 9).")] int? hourOfDay = null,
                [Description("Minute of hour (0-59, default 0).")] int? minuteOfHour = null,
                [Description("Day of week 0 (Sunday) to 6 (Saturday) when scheduleKind is 'weekly'.")] int? dayOfWeek = null,
                [Description("Interval in minutes (15-10080) when scheduleKind is 'intervalMinutes'.")] int? intervalMinutes = null,
                [Description("Prompt instruction when actionKind is 'agentPrompt'.")] string? prompt = null,
                [Description("Trusted skill slug when actionKind is 'skill'.")] string? skillSlug = null,
                [Description("Optional JSON arguments for skill routines.")] string? skillArgumentsJson = null,
                [Description("Whether the routine is enabled (default true).")] bool enabled = true,
                CancellationToken cancellationToken = default) =>
            {
                var result = await routineService.UpsertByNameAsync(
                    context.Request.UserId,
                    new UpsertScheduledRoutineRequest(
                        Name: name,
                        ActionKind: actionKind,
                        ScheduleKind: scheduleKind,
                        Prompt: prompt,
                        HourOfDay: hourOfDay ?? 9,
                        MinuteOfHour: minuteOfHour ?? 0,
                        DayOfWeek: dayOfWeek,
                        IntervalMinutes: intervalMinutes,
                        Enabled: enabled,
                        TargetConversationId: context.Request.ConversationId,
                        SkillSlug: skillSlug,
                        SkillArgumentsJson: skillArgumentsJson),
                    cancellationToken);

                var succeeded = result.Status == RoutineOperationStatus.Succeeded && result.Value is not null;
                context.RecordAction(new TextAgentActionResult(
                    "upsert_routine",
                    succeeded,
                    Detail: succeeded ? $"id={result.Value!.Id:D}" : result.Detail));

                return JsonSerializer.Serialize(new
                {
                    saved = succeeded,
                    routine = result.Value,
                    error = succeeded ? null : result.Detail
                }, JsonOptions);
            },
            name: "upsert_routine",
            description: "Create or update a scheduled routine (e.g. daily 9:00 morning briefing or weekly prompt).");

        var deleteRoutine = AIFunctionFactory.Create(
            async (
                [Description("UUID of the scheduled routine to delete.")] string routineId,
                CancellationToken cancellationToken = default) =>
            {
                if (!Guid.TryParse(routineId, out var parsedId))
                {
                    return JsonSerializer.Serialize(new { deleted = false, error = "Invalid routineId UUID." }, JsonOptions);
                }

                var deleted = await routineService.DeleteAsync(context.Request.UserId, parsedId, cancellationToken);
                context.RecordAction(new TextAgentActionResult(
                    "delete_routine",
                    deleted,
                    Detail: deleted ? $"id={parsedId:D}" : "not_found"));

                return JsonSerializer.Serialize(new { deleted, routineId = parsedId }, JsonOptions);
            },
            name: "delete_routine",
            description: "Delete a scheduled routine by ID.");

        var runRoutineNow = AIFunctionFactory.Create(
            async (
                [Description("UUID of the scheduled routine to execute immediately.")] string routineId,
                CancellationToken cancellationToken = default) =>
            {
                if (!Guid.TryParse(routineId, out var parsedId))
                {
                    return JsonSerializer.Serialize(new { executed = false, error = "Invalid routineId UUID." }, JsonOptions);
                }

                var result = await routineService.RunNowAsync(context.Request.UserId, parsedId, cancellationToken);
                var succeeded = result.Status == RoutineOperationStatus.Succeeded && result.Value is { Succeeded: true };
                context.RecordAction(new TextAgentActionResult(
                    "run_routine_now",
                    succeeded,
                    Detail: succeeded ? $"id={parsedId:D}" : (result.Value?.Error ?? result.Detail)));

                return JsonSerializer.Serialize(new
                {
                    executed = result.Status == RoutineOperationStatus.Succeeded,
                    result = result.Value,
                    error = result.Status == RoutineOperationStatus.Succeeded ? result.Value?.Error : result.Detail
                }, JsonOptions);
            },
            name: "run_routine_now",
            description: "Run an existing scheduled routine or daily briefing immediately.");

        return [listRoutines, upsertRoutine, deleteRoutine, runRoutineNow];
    }
}
