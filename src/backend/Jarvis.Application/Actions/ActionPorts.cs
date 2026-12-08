using Jarvis.Domain.Actions;
using Jarvis.Domain.Notifications;

namespace Jarvis.Application.Actions;

public sealed record ExternalActionExecutionResult(
    bool Succeeded,
    string Summary,
    string? Error = null);

public interface IExternalActionStore
{
    Task<IReadOnlyList<ExternalActionProposal>> ListAsync(
        Guid userId,
        ExternalActionStatus? status,
        int limit,
        CancellationToken cancellationToken);

    Task<ExternalActionProposal?> GetAsync(
        Guid userId,
        Guid actionId,
        CancellationToken cancellationToken);

    Task AddWithNotificationAsync(
        ExternalActionProposal proposal,
        Notification notification,
        CancellationToken cancellationToken);

    Task UpdateAsync(
        ExternalActionProposal proposal,
        CancellationToken cancellationToken);
}

public interface IExternalActionExecutor
{
    bool CanExecute(string actionKind);

    Task<ExternalActionExecutionResult> ExecuteAsync(
        ExternalActionProposal proposal,
        CancellationToken cancellationToken);
}
