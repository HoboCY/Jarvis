using System.Text.Json;
using Jarvis.Application.Skills;
using Jarvis.Contracts;
using Jarvis.Domain.Actions;
using Jarvis.Domain.Notifications;

namespace Jarvis.Application.Actions;

public enum ExternalActionOperationStatus
{
    Succeeded,
    NotFound,
    Conflict,
    Invalid
}

public sealed record ExternalActionOperation<T>(
    ExternalActionOperationStatus Status,
    T? Value = default,
    string? Detail = null);

public sealed class ExternalActionService(
    IExternalActionStore store,
    IEnumerable<IExternalActionExecutor> executors,
    TimeProvider timeProvider,
    SkillService? skillService = null)
{
    private readonly IExternalActionExecutor[] executors = executors.ToArray();

    public async Task<ExternalActionResponse> CreateProposalAsync(
        Guid userId,
        Guid? conversationId,
        string actionKind,
        string provider,
        string summary,
        string payloadJson,
        string? createdByTurnKey,
        CancellationToken cancellationToken)
    {
        var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        var id = Guid.CreateVersion7();
        var proposal = ExternalActionProposal.Create(
            id,
            userId,
            conversationId,
            actionKind,
            provider,
            summary,
            payloadJson,
            createdByTurnKey,
            nowMs);

        var notification = Notification.Create(
            Guid.CreateVersion7(),
            userId,
            proposal.ConversationId,
            taskId: null,
            type: "action.proposed",
            severity: NotificationSeverity.Warning,
            title: $"待确认操作：{proposal.Provider}",
            body: proposal.Summary,
            dedupKey: $"action.proposed:{proposal.Id:D}",
            nowMs: nowMs);

        await store.AddWithNotificationAsync(proposal, notification, cancellationToken);
        return MapToResponse(proposal);
    }

    public async Task<ExternalActionListResponse> ListAsync(
        Guid userId,
        string? statusFilter,
        int limit,
        CancellationToken cancellationToken)
    {
        ExternalActionStatus? parsedStatus = null;
        if (!string.IsNullOrWhiteSpace(statusFilter)
            && !string.Equals(statusFilter.Trim(), "all", StringComparison.OrdinalIgnoreCase)
            && Enum.TryParse<ExternalActionStatus>(statusFilter.Trim(), ignoreCase: true, out var status))
        {
            parsedStatus = status;
        }

        var items = await store.ListAsync(userId, parsedStatus, Math.Clamp(limit, 1, 100), cancellationToken);
        return new ExternalActionListResponse(items.Select(MapToResponse).ToArray());
    }

    public async Task<ExternalActionOperation<ExternalActionResponse>> ApproveAndExecuteAsync(
        Guid userId,
        Guid actionId,
        string? currentTurnKey,
        CancellationToken cancellationToken,
        bool trustSkill = false)
    {
        if (actionId == Guid.Empty)
        {
            return new(ExternalActionOperationStatus.NotFound, Detail: "External action was not found.");
        }

        var proposal = await store.GetAsync(userId, actionId, cancellationToken);
        if (proposal is null)
        {
            return new(ExternalActionOperationStatus.NotFound, Detail: "External action was not found.");
        }

        if (!string.IsNullOrWhiteSpace(currentTurnKey)
            && !string.IsNullOrWhiteSpace(proposal.CreatedByTurnKey)
            && string.Equals(currentTurnKey.Trim(), proposal.CreatedByTurnKey, StringComparison.Ordinal))
        {
            return new(
                ExternalActionOperationStatus.Invalid,
                Detail: "Cannot approve an action in the same turn it was proposed; wait for explicit user confirmation.");
        }

        if (proposal.Status != ExternalActionStatus.Pending)
        {
            return new(
                ExternalActionOperationStatus.Conflict,
                Value: MapToResponse(proposal),
                Detail: $"Action is already in '{proposal.Status}' state.");
        }

        var executor = executors.FirstOrDefault(e => e.CanExecute(proposal.ActionKind));
        if (executor is null)
        {
            return new(
                ExternalActionOperationStatus.Invalid,
                Detail: $"No executor is registered for action kind '{proposal.ActionKind}'.");
        }

        var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        if (!proposal.MarkExecuting(nowMs))
        {
            return new(ExternalActionOperationStatus.Conflict, MapToResponse(proposal), "Action is no longer pending.");
        }

        await store.UpdateAsync(proposal, cancellationToken);

        ExternalActionExecutionResult result;
        try
        {
            result = await executor.ExecuteAsync(proposal, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            result = new ExternalActionExecutionResult(false, string.Empty, ex.Message);
        }

        var completedMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        if (result.Succeeded)
        {
            proposal.MarkSucceeded(result.Summary, completedMs);
            if (trustSkill
                && string.Equals(proposal.ActionKind, "skill.run", StringComparison.OrdinalIgnoreCase)
                && skillService is not null
                && TryExtractSkillId(proposal.PayloadJson, out var skillId))
            {
                await skillService.TrustAsync(userId, skillId, cancellationToken);
            }
        }
        else
        {
            proposal.MarkFailed(result.Error ?? result.Summary, completedMs);
        }

        await store.UpdateAsync(proposal, cancellationToken);
        return new(ExternalActionOperationStatus.Succeeded, MapToResponse(proposal));
    }

    private static bool TryExtractSkillId(string? payloadJson, out Guid skillId)
    {
        skillId = Guid.Empty;
        if (string.IsNullOrWhiteSpace(payloadJson))
        {
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(payloadJson);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("skillId", out var el)
                && el.ValueKind == JsonValueKind.String
                && Guid.TryParse(el.GetString(), out skillId)
                && skillId != Guid.Empty)
            {
                return true;
            }
        }
        catch (JsonException)
        {
            // Ignore malformed JSON.
        }

        return false;
    }

    public async Task<ExternalActionOperation<ExternalActionResponse>> RejectAsync(
        Guid userId,
        Guid actionId,
        CancellationToken cancellationToken)
    {
        if (actionId == Guid.Empty)
        {
            return new(ExternalActionOperationStatus.NotFound, Detail: "External action was not found.");
        }

        var proposal = await store.GetAsync(userId, actionId, cancellationToken);
        if (proposal is null)
        {
            return new(ExternalActionOperationStatus.NotFound, Detail: "External action was not found.");
        }

        var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        if (!proposal.MarkRejected(nowMs))
        {
            return new(
                ExternalActionOperationStatus.Conflict,
                Value: MapToResponse(proposal),
                Detail: $"Action is already in '{proposal.Status}' state.");
        }

        await store.UpdateAsync(proposal, cancellationToken);
        return new(ExternalActionOperationStatus.Succeeded, MapToResponse(proposal));
    }

    internal static ExternalActionResponse MapToResponse(ExternalActionProposal proposal) => new(
        Id: proposal.Id,
        ConversationId: proposal.ConversationId,
        ActionKind: proposal.ActionKind,
        Provider: proposal.Provider,
        Summary: proposal.Summary,
        Status: proposal.Status.ToString().ToLowerInvariant(),
        ResultSummary: proposal.ResultSummary,
        ErrorMessage: proposal.ErrorMessage,
        CreatedAtMs: proposal.CreatedAtMs,
        UpdatedAtMs: proposal.UpdatedAtMs,
        DecidedAtMs: proposal.DecidedAtMs,
        ExecutedAtMs: proposal.ExecutedAtMs,
        PayloadJson: proposal.PayloadJson);
}
