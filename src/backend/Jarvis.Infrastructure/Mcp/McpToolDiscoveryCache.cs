using System.Collections.Concurrent;
using Jarvis.Application.Mcp;

namespace Jarvis.Infrastructure.Mcp;

public sealed class McpToolDiscoveryCache(TimeProvider timeProvider) : IMcpToolDiscoveryCache
{
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(60);
    private readonly ConcurrentDictionary<Guid, CacheEntry> entries = new();

    public bool TryGet(Guid userId, out IReadOnlyList<McpDiscoveredTool> tools)
    {
        if (entries.TryGetValue(userId, out var entry) && entry.ExpiresAt > timeProvider.GetUtcNow())
        {
            tools = entry.Tools;
            return true;
        }

        tools = [];
        return false;
    }

    public void SetTools(Guid userId, IReadOnlyList<McpDiscoveredTool> tools)
    {
        entries[userId] = new CacheEntry(tools, timeProvider.GetUtcNow().Add(CacheTtl));
    }

    public void Invalidate(Guid userId)
    {
        entries.TryRemove(userId, out _);
    }

    private sealed record CacheEntry(IReadOnlyList<McpDiscoveredTool> Tools, DateTimeOffset ExpiresAt);
}
