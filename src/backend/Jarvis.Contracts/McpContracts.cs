namespace Jarvis.Contracts;

public sealed record McpServerResponse(
    Guid Id,
    string Name,
    string Transport,
    bool Enabled,
    string? Command,
    IReadOnlyList<string> Args,
    IReadOnlyList<string> EnvKeys,
    string? EndpointUrl,
    IReadOnlyList<string> HeaderKeys,
    string ToolPolicy,
    int TimeoutSeconds,
    long CreatedAtMs,
    long UpdatedAtMs);

public sealed record McpServerListResponse(IReadOnlyList<McpServerResponse> Items);

public sealed record UpsertMcpServerRequest(
    string Name,
    string Transport,
    bool Enabled = true,
    string? Command = null,
    IReadOnlyList<string>? Args = null,
    IReadOnlyDictionary<string, string>? Env = null,
    string? EndpointUrl = null,
    IReadOnlyDictionary<string, string>? Headers = null,
    string? ToolPolicy = null,
    int? TimeoutSeconds = null);

public sealed record McpToolDescriptorResponse(
    string Name,
    string? Description,
    bool IsReadOnly);

public sealed record TestMcpServerResponse(
    bool Succeeded,
    string? ServerName,
    string? ProtocolVersion,
    IReadOnlyList<McpToolDescriptorResponse> Tools,
    string? Error);
