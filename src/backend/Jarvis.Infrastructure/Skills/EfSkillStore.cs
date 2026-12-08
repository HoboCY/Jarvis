using Jarvis.Application.Skills;
using Jarvis.Domain.Skills;
using Jarvis.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Jarvis.Infrastructure.Skills;

public sealed class EfSkillStore(JarvisDbContext db) : ISkillStore
{
    public async Task<IReadOnlyList<AgentSkill>> ListAsync(Guid userId, CancellationToken cancellationToken) =>
        await db.AgentSkills
            .AsNoTracking()
            .Where(s => s.UserId == userId)
            .OrderBy(s => s.Slug)
            .ToArrayAsync(cancellationToken);

    public Task<AgentSkill?> GetAsync(Guid userId, Guid skillId, CancellationToken cancellationToken) =>
        db.AgentSkills
            .FirstOrDefaultAsync(s => s.UserId == userId && s.Id == skillId, cancellationToken);

    public Task<AgentSkill?> FindBySlugAsync(Guid userId, string slug, CancellationToken cancellationToken) =>
        db.AgentSkills
            .FirstOrDefaultAsync(s => s.UserId == userId && s.Slug == slug, cancellationToken);

    public async Task AddAsync(AgentSkill skill, CancellationToken cancellationToken)
    {
        db.AgentSkills.Add(skill);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task UpdateAsync(AgentSkill skill, CancellationToken cancellationToken)
    {
        db.AgentSkills.Update(skill);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<bool> DeleteAsync(Guid userId, Guid skillId, CancellationToken cancellationToken)
    {
        var existing = await db.AgentSkills
            .FirstOrDefaultAsync(s => s.UserId == userId && s.Id == skillId, cancellationToken);
        if (existing is null)
        {
            return false;
        }

        db.AgentSkills.Remove(existing);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }
}
