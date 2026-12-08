using Jarvis.Application.Workspaces;
using Jarvis.Domain.Workspaces;
using Jarvis.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Jarvis.Infrastructure.Workspaces;

public sealed class EfProjectProfileStore(JarvisDbContext db) : IProjectProfileStore
{
    public async Task<IReadOnlyList<ProjectProfile>> ListAsync(Guid userId, CancellationToken cancellationToken) =>
        await db.ProjectProfiles
            .AsNoTracking()
            .Where(p => p.UserId == userId)
            .OrderByDescending(p => p.IsDefault)
            .ThenBy(p => p.Name)
            .ToListAsync(cancellationToken);

    public Task<ProjectProfile?> GetAsync(Guid userId, Guid profileId, CancellationToken cancellationToken) =>
        db.ProjectProfiles.SingleOrDefaultAsync(p => p.UserId == userId && p.Id == profileId, cancellationToken);

    public Task<ProjectProfile?> FindByNameAsync(Guid userId, string name, CancellationToken cancellationToken) =>
        db.ProjectProfiles
            .AsNoTracking()
            .SingleOrDefaultAsync(p => p.UserId == userId && p.Name == name, cancellationToken);

    public async Task AddAsync(ProjectProfile profile, CancellationToken cancellationToken)
    {
        db.ProjectProfiles.Add(profile);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task UpdateAsync(ProjectProfile profile, CancellationToken cancellationToken)
    {
        if (db.Entry(profile).State == EntityState.Detached)
        {
            db.ProjectProfiles.Update(profile);
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task ClearDefaultsAsync(Guid userId, Guid? exceptProfileId, long nowMs, CancellationToken cancellationToken)
    {
        var currentDefaults = await db.ProjectProfiles
            .Where(p => p.UserId == userId && p.IsDefault && (exceptProfileId == null || p.Id != exceptProfileId.Value))
            .ToListAsync(cancellationToken);

        foreach (var item in currentDefaults)
        {
            item.ClearDefault(nowMs);
        }

        if (currentDefaults.Count > 0)
        {
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task<bool> DeleteAsync(Guid userId, Guid profileId, CancellationToken cancellationToken)
    {
        var deleted = await db.ProjectProfiles
            .Where(p => p.UserId == userId && p.Id == profileId)
            .ExecuteDeleteAsync(cancellationToken);
        return deleted > 0;
    }
}
