using Jarvis.Application.Skills;
using Jarvis.Domain.Skills;
using Jarvis.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Jarvis.Infrastructure.Skills;

public sealed class EfUserSecretStore(JarvisDbContext db) : IUserSecretStore
{
    public async Task<IReadOnlyList<UserSecret>> ListAsync(Guid userId, CancellationToken cancellationToken) =>
        await db.UserSecrets
            .AsNoTracking()
            .Where(s => s.UserId == userId)
            .OrderBy(s => s.Name)
            .ToArrayAsync(cancellationToken);

    public Task<UserSecret?> FindByNameAsync(Guid userId, string name, CancellationToken cancellationToken) =>
        db.UserSecrets
            .FirstOrDefaultAsync(s => s.UserId == userId && s.Name == name, cancellationToken);

    public async Task<IReadOnlyList<UserSecret>> GetManyByNamesAsync(
        Guid userId,
        IReadOnlyList<string> names,
        CancellationToken cancellationToken)
    {
        if (names.Count == 0)
        {
            return [];
        }

        return await db.UserSecrets
            .AsNoTracking()
            .Where(s => s.UserId == userId && names.Contains(s.Name))
            .ToArrayAsync(cancellationToken);
    }

    public async Task AddAsync(UserSecret secret, CancellationToken cancellationToken)
    {
        db.UserSecrets.Add(secret);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task UpdateAsync(UserSecret secret, CancellationToken cancellationToken)
    {
        db.UserSecrets.Update(secret);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<bool> DeleteAsync(Guid userId, string name, CancellationToken cancellationToken)
    {
        var existing = await db.UserSecrets
            .FirstOrDefaultAsync(s => s.UserId == userId && s.Name == name, cancellationToken);
        if (existing is null)
        {
            return false;
        }

        db.UserSecrets.Remove(existing);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }
}
