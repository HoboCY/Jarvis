using Jarvis.Domain.Workspaces;

namespace Jarvis.Application.Workspaces;

public interface IProjectProfileStore
{
    Task<IReadOnlyList<ProjectProfile>> ListAsync(Guid userId, CancellationToken cancellationToken);

    Task<ProjectProfile?> GetAsync(Guid userId, Guid profileId, CancellationToken cancellationToken);

    Task<ProjectProfile?> FindByNameAsync(Guid userId, string name, CancellationToken cancellationToken);

    Task AddAsync(ProjectProfile profile, CancellationToken cancellationToken);

    Task UpdateAsync(ProjectProfile profile, CancellationToken cancellationToken);

    Task ClearDefaultsAsync(Guid userId, Guid? exceptProfileId, long nowMs, CancellationToken cancellationToken);

    Task<bool> DeleteAsync(Guid userId, Guid profileId, CancellationToken cancellationToken);
}
