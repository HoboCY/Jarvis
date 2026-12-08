using System.Text.Json;
using Jarvis.Application.Actions;
using Jarvis.Application.Calendar;
using Jarvis.Application.Email;
using Jarvis.Domain.Actions;

namespace Jarvis.Infrastructure.Actions;

public sealed class EmailExternalActionExecutor(EmailToolService emailService) : IExternalActionExecutor
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public bool CanExecute(string actionKind) =>
        !string.IsNullOrWhiteSpace(actionKind)
        && actionKind.StartsWith("email.", StringComparison.OrdinalIgnoreCase);

    public async Task<ExternalActionExecutionResult> ExecuteAsync(
        ExternalActionProposal proposal,
        CancellationToken cancellationToken)
    {
        EmailProposedAction? action;
        try
        {
            action = JsonSerializer.Deserialize<EmailProposedAction>(proposal.PayloadJson, JsonOptions);
        }
        catch (JsonException ex)
        {
            return new ExternalActionExecutionResult(false, string.Empty, $"Invalid email action payload: {ex.Message}");
        }

        if (action is null)
        {
            return new ExternalActionExecutionResult(false, string.Empty, "Email action payload is empty.");
        }

        var result = await emailService.ExecuteApprovedActionAsync(proposal.UserId, action, cancellationToken);
        return new ExternalActionExecutionResult(
            result.Succeeded,
            result.Summary,
            result.Succeeded ? null : (result.Warning ?? "Email action execution failed."));
    }
}

public sealed class CalendarExternalActionExecutor(CalendarToolService calendarService) : IExternalActionExecutor
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public bool CanExecute(string actionKind) =>
        string.Equals(actionKind, "calendar.create_event", StringComparison.OrdinalIgnoreCase);

    public async Task<ExternalActionExecutionResult> ExecuteAsync(
        ExternalActionProposal proposal,
        CancellationToken cancellationToken)
    {
        CreateCalendarEventRequest? request;
        try
        {
            request = JsonSerializer.Deserialize<CreateCalendarEventRequest>(proposal.PayloadJson, JsonOptions);
        }
        catch (JsonException ex)
        {
            return new ExternalActionExecutionResult(false, string.Empty, $"Invalid calendar event payload: {ex.Message}");
        }

        if (request is null)
        {
            return new ExternalActionExecutionResult(false, string.Empty, "Calendar event payload is empty.");
        }

        var result = await calendarService.CreateApprovedEventAsync(proposal.UserId, request, cancellationToken);
        return new ExternalActionExecutionResult(
            result.Succeeded,
            result.Summary,
            result.Succeeded ? null : (result.Warning ?? "Calendar event creation failed."));
    }
}
