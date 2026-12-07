using System.ComponentModel;
using System.Text.Json;
using Jarvis.Application.Reminders;
using Jarvis.Contracts;
using Microsoft.Extensions.AI;

namespace Jarvis.Infrastructure.Agent.Plugins;

public sealed class ReminderToolsPlugin(ReminderService reminderService) : IAgentToolPlugin
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public string Name => "reminders";

    public IReadOnlyList<AITool> CreateTools(JarvisAgentTurnContext context)
    {
        var upsertReminder = AIFunctionFactory.Create(
            async (
                [Description("Concise action title (e.g. 'DMIT 续费 $11.90', '招行信用卡还款 ¥1,730.20').")] string title,
                [Description("Optional due date/time in YYYY-MM-DD or ISO-8601 format (interpreted in user's local timezone if offset omitted).")] string? dueAt = null,
                [Description("Optional concise details such as invoice number, amount, or account.")] string? detail = null,
                [Description("Origin of the reminder: 'email' or 'manual' (default 'manual').")] string? sourceKind = null,
                [Description("Optional stable deduplication key (e.g. 'outlook:<messageId>' or 'dmit:invoice-12677694') so updates do not duplicate.")] string? sourceRef = null,
                CancellationToken cancellationToken = default) =>
            {
                var result = await reminderService.UpsertAsync(
                    context.Request.UserId,
                    new UpsertReminderRequest(
                        Title: title,
                        Detail: detail,
                        DueAt: dueAt,
                        SourceKind: sourceKind,
                        SourceRef: sourceRef,
                        SuppressCurrentStageNotification: true),
                    cancellationToken);

                var succeeded = result.Status == ReminderOperationStatus.Succeeded && result.Value is not null;
                context.RecordAction(new TextAgentActionResult(
                    "upsert_reminder",
                    succeeded,
                    Detail: succeeded
                        ? $"id={result.Value!.Reminder.Id:D}, created={result.Value.Created}, alreadyResolved={result.Value.AlreadyResolved}"
                        : result.Detail));

                if (!succeeded)
                {
                    return JsonSerializer.Serialize(new { saved = false, error = result.Detail }, JsonOptions);
                }

                return JsonSerializer.Serialize(new
                {
                    saved = true,
                    created = result.Value!.Created,
                    alreadyResolved = result.Value.AlreadyResolved,
                    reminder = result.Value.Reminder
                }, JsonOptions);
            },
            name: "upsert_reminder",
            description: "Create or update a tracked follow-up/deadline reminder (from email or manual request).");

        var listReminders = AIFunctionFactory.Create(
            async (
                [Description("Include completed and dismissed reminders (default false).")] bool includeCompleted = false,
                CancellationToken cancellationToken = default) =>
            {
                var list = await reminderService.ListAsync(
                    context.Request.UserId,
                    includeCompleted: includeCompleted,
                    limit: 50,
                    cancellationToken: cancellationToken);
                context.RecordAction(new TextAgentActionResult(
                    "list_reminders",
                    true,
                    Detail: $"count={list.Items.Count}"));

                return JsonSerializer.Serialize(new { items = list.Items }, JsonOptions);
            },
            name: "list_reminders",
            description: "List the user's tracked follow-up items and deadline reminders.");

        var completeReminder = AIFunctionFactory.Create(
            async (
                [Description("UUID of the reminder to mark as completed.")] string reminderId,
                CancellationToken cancellationToken = default) =>
            {
                if (!Guid.TryParse(reminderId, out var parsedId))
                {
                    context.RecordAction(new TextAgentActionResult("complete_reminder", false, Detail: "Invalid reminderId UUID."));
                    return JsonSerializer.Serialize(new { completed = false, error = "Invalid reminderId UUID." }, JsonOptions);
                }

                var result = await reminderService.CompleteAsync(context.Request.UserId, parsedId, cancellationToken);
                var succeeded = result.Status == ReminderOperationStatus.Succeeded && result.Value is not null;
                context.RecordAction(new TextAgentActionResult(
                    "complete_reminder",
                    succeeded,
                    Detail: succeeded ? $"id={parsedId:D}" : result.Detail));

                return JsonSerializer.Serialize(new
                {
                    completed = succeeded,
                    reminder = result.Value,
                    error = succeeded ? null : result.Detail
                }, JsonOptions);
            },
            name: "complete_reminder",
            description: "Mark a reminder as completed so it stops notifying.");

        var dismissReminder = AIFunctionFactory.Create(
            async (
                [Description("UUID of the reminder to dismiss/ignore permanently.")] string reminderId,
                CancellationToken cancellationToken = default) =>
            {
                if (!Guid.TryParse(reminderId, out var parsedId))
                {
                    context.RecordAction(new TextAgentActionResult("dismiss_reminder", false, Detail: "Invalid reminderId UUID."));
                    return JsonSerializer.Serialize(new { dismissed = false, error = "Invalid reminderId UUID." }, JsonOptions);
                }

                var result = await reminderService.DismissAsync(context.Request.UserId, parsedId, cancellationToken);
                var succeeded = result.Status == ReminderOperationStatus.Succeeded && result.Value is not null;
                context.RecordAction(new TextAgentActionResult(
                    "dismiss_reminder",
                    succeeded,
                    Detail: succeeded ? $"id={parsedId:D}" : result.Detail));

                return JsonSerializer.Serialize(new
                {
                    dismissed = succeeded,
                    reminder = result.Value,
                    error = succeeded ? null : result.Detail
                }, JsonOptions);
            },
            name: "dismiss_reminder",
            description: "Dismiss/ignore a reminder permanently so it stops notifying.");

        return [upsertReminder, listReminders, completeReminder, dismissReminder];
    }
}
