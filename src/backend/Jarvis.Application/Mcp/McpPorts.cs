using Jarvis.Domain.Mcp;

namespace Jarvis.Application.Mcp;

public interface IMcpSecretProtector
{
    string Protect(string plaintext);

    string? Unprotect(string? protectedText);
}

public interface IMcpServerStore
{
    Task<IReadOnlyList<McpServerConfig>> ListAsync(Guid userId, CancellationToken cancellationToken);

    Task<McpServerConfig?> GetAsync(Guid userId, Guid serverId, CancellationToken cancellationToken);

    Task<McpServerConfig?> FindByNameAsync(Guid userId, string name, CancellationToken cancellationToken);

    Task AddAsync(McpServerConfig config, CancellationToken cancellationToken);

    Task UpdateAsync(McpServerConfig config, CancellationToken cancellationToken);

    Task<bool> DeleteAsync(Guid userId, Guid serverId, CancellationToken cancellationToken);
}

public sealed record McpServerResolvedConfig(
    Guid Id,
    string Name,
    McpTransportKind Transport,
    string? Command,
    IReadOnlyList<string> Args,
    IReadOnlyDictionary<string, string> Env,
    string? EndpointUrl,
    IReadOnlyDictionary<string, string> Headers,
    McpToolPolicy ToolPolicy,
    int TimeoutSeconds);

public sealed record McpDiscoveredTool(
    Guid ServerId,
    string ServerName,
    string ToolName,
    string Description,
    string InputSchemaJson,
    bool IsReadOnly);

public sealed record McpServerProbeResult(
    bool Succeeded,
    string? ProtocolVersion,
    IReadOnlyList<McpDiscoveredTool> Tools,
    string? Error = null);

public sealed record McpToolCallResult(
    bool Succeeded,
    string ContentText,
    bool IsError = false,
    string? Error = null);

public interface IMcpClientRuntime
{
    Task<McpServerProbeResult> ProbeAndListToolsAsync(
        McpServerResolvedConfig config,
        CancellationToken cancellationToken);

    Task<McpToolCallResult> CallToolAsync(
        McpServerResolvedConfig config,
        string toolName,
        string argumentsJson,
        CancellationToken cancellationToken);
}

public interface IMcpToolDiscoveryCache
{
    bool TryGet(Guid userId, out IReadOnlyList<McpDiscoveredTool> tools);

    void SetTools(Guid userId, IReadOnlyList<McpDiscoveredTool> tools);

    void Invalidate(Guid userId);
}
