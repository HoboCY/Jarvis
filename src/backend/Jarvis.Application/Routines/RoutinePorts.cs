using Jarvis.Domain.Notifications;
using Jarvis.Domain.Routines;

namespace Jarvis.Application.Routines;

public interface IRoutineStore
{
    Task<IReadOnlyList<ScheduledRoutine>> ListAsync(Guid userId, CancellationToken cancellationToken);

    Task<ScheduledRoutine?> GetAsync(Guid userId, Guid routineId, CancellationToken cancellationToken);

    Task<ScheduledRoutine?> FindByNameAsync(Guid userId, string name, CancellationToken cancellationToken);

    Task<IReadOnlyList<ScheduledRoutine>> ListDueEnabledAsync(
        long nowMs,
        int limit,
        CancellationToken cancellationToken);

    Task AddAsync(ScheduledRoutine routine, CancellationToken cancellationToken);

    Task UpdateAsync(ScheduledRoutine routine, CancellationToken cancellationToken);

    Task<bool> DeleteAsync(Guid userId, Guid routineId, CancellationToken cancellationToken);

    Task RecordRunWithNotificationAsync(
        ScheduledRoutine routine,
        Notification? notification,
        CancellationToken cancellationToken);
}

public interface IRoutinePromptExecutor
{
    Task<(bool Succeeded, string Output, string? Error)> ExecutePromptAsync(
        Guid userId,
        Guid? targetConversationId,
        string prompt,
        CancellationToken cancellationToken);
}
