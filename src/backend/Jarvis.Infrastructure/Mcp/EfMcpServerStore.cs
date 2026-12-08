using Jarvis.Application.Mcp;
using Jarvis.Domain.Mcp;
using Jarvis.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Jarvis.Infrastructure.Mcp;

public sealed class EfMcpServerStore(JarvisDbContext db) : IMcpServerStore
{
    public async Task<IReadOnlyList<McpServerConfig>> ListAsync(Guid userId, CancellationToken cancellationToken)
    {
        return await db.McpServers
            .AsNoTracking()
            .Where(server => server.UserId == userId)
            .OrderBy(server => server.Name)
            .ToListAsync(cancellationToken);
    }

    public Task<McpServerConfig?> GetAsync(Guid userId, Guid serverId, CancellationToken cancellationToken)
    {
        return db.McpServers
            .SingleOrDefaultAsync(server => server.UserId == userId && server.Id == serverId, cancellationToken);
    }

    public Task<McpServerConfig?> FindByNameAsync(Guid userId, string name, CancellationToken cancellationToken)
    {
        return db.McpServers
            .AsNoTracking()
            .SingleOrDefaultAsync(server => server.UserId == userId && server.Name == name, cancellationToken);
    }

    public async Task AddAsync(McpServerConfig config, CancellationToken cancellationToken)
    {
        db.McpServers.Add(config);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task UpdateAsync(McpServerConfig config, CancellationToken cancellationToken)
    {
        if (db.Entry(config).State == EntityState.Detached)
        {
            db.McpServers.Update(config);
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<bool> DeleteAsync(Guid userId, Guid serverId, CancellationToken cancellationToken)
    {
        var deleted = await db.McpServers
            .Where(server => server.UserId == userId && server.Id == serverId)
            .ExecuteDeleteAsync(cancellationToken);
        return deleted > 0;
    }
}
