namespace Jarvis.Domain.Mcp;

public enum McpTransportKind
{
    Stdio,
    Http
}

public enum McpToolPolicy
{
    ReadOnlyAutoApprove,
    AllowAll,
    Disabled
}

public sealed class McpServerConfig
{
    private McpServerConfig()
    {
    }

    private McpServerConfig(
        Guid id,
        Guid userId,
        string name,
        McpTransportKind transport,
        bool enabled,
        string? command,
        string argsJson,
        string? protectedEnvJson,
        string? endpointUrl,
        string? protectedHeadersJson,
        McpToolPolicy toolPolicy,
        int timeoutSeconds,
        long createdAtMs,
        long updatedAtMs)
    {
        Id = id;
        UserId = userId;
        Name = name;
        Transport = transport;
        Enabled = enabled;
        Command = command;
        ArgsJson = argsJson;
        ProtectedEnvJson = protectedEnvJson;
        EndpointUrl = endpointUrl;
        ProtectedHeadersJson = protectedHeadersJson;
        ToolPolicy = toolPolicy;
        TimeoutSeconds = timeoutSeconds;
        CreatedAtMs = createdAtMs;
        UpdatedAtMs = updatedAtMs;
    }

    public Guid Id { get; private set; }

    public Guid UserId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public McpTransportKind Transport { get; private set; }

    public bool Enabled { get; private set; }

    public string? Command { get; private set; }

    public string ArgsJson { get; private set; } = "[]";

    public string? ProtectedEnvJson { get; private set; }

    public string? EndpointUrl { get; private set; }

    public string? ProtectedHeadersJson { get; private set; }

    public McpToolPolicy ToolPolicy { get; private set; }

    public int TimeoutSeconds { get; private set; } = 30;

    public long CreatedAtMs { get; private set; }

    public long UpdatedAtMs { get; private set; }

    public long Version { get; private set; }

    public static McpServerConfig Create(
        Guid id,
        Guid userId,
        string name,
        McpTransportKind transport,
        bool enabled,
        string? command,
        string argsJson,
        string? protectedEnvJson,
        string? endpointUrl,
        string? protectedHeadersJson,
        McpToolPolicy toolPolicy,
        int timeoutSeconds,
        long nowMs)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(id, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(userId, Guid.Empty);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentOutOfRangeException.ThrowIfNegative(nowMs);

        var trimmedName = name.Trim();
        var (normalizedCommand, normalizedArgsJson, normalizedEnvJson, normalizedEndpointUrl, normalizedHeadersJson) =
            NormalizeTransportFields(transport, command, argsJson, protectedEnvJson, endpointUrl, protectedHeadersJson);

        return new McpServerConfig(
            id,
            userId,
            trimmedName,
            transport,
            enabled,
            normalizedCommand,
            normalizedArgsJson,
            normalizedEnvJson,
            normalizedEndpointUrl,
            normalizedHeadersJson,
            toolPolicy,
            ClampTimeout(timeoutSeconds),
            nowMs,
            nowMs);
    }

    public void Update(
        string name,
        McpTransportKind transport,
        bool enabled,
        string? command,
        string argsJson,
        string? protectedEnvJson,
        string? endpointUrl,
        string? protectedHeadersJson,
        McpToolPolicy toolPolicy,
        int timeoutSeconds,
        long nowMs)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentOutOfRangeException.ThrowIfNegative(nowMs);

        var (normalizedCommand, normalizedArgsJson, normalizedEnvJson, normalizedEndpointUrl, normalizedHeadersJson) =
            NormalizeTransportFields(transport, command, argsJson, protectedEnvJson, endpointUrl, protectedHeadersJson);

        Name = name.Trim();
        Transport = transport;
        Enabled = enabled;
        Command = normalizedCommand;
        ArgsJson = normalizedArgsJson;
        ProtectedEnvJson = normalizedEnvJson;
        EndpointUrl = normalizedEndpointUrl;
        ProtectedHeadersJson = normalizedHeadersJson;
        ToolPolicy = toolPolicy;
        TimeoutSeconds = ClampTimeout(timeoutSeconds);
        UpdatedAtMs = nowMs;
    }

    private static (
        string? Command,
        string ArgsJson,
        string? ProtectedEnvJson,
        string? EndpointUrl,
        string? ProtectedHeadersJson) NormalizeTransportFields(
        McpTransportKind transport,
        string? command,
        string? argsJson,
        string? protectedEnvJson,
        string? endpointUrl,
        string? protectedHeadersJson)
    {
        if (transport == McpTransportKind.Stdio)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(command);
            var trimmedCommand = command.Trim();
            if (trimmedCommand.Length > 500)
            {
                throw new ArgumentException("Command must be at most 500 characters.", nameof(command));
            }

            return (
                trimmedCommand,
                string.IsNullOrWhiteSpace(argsJson) ? "[]" : argsJson,
                string.IsNullOrWhiteSpace(protectedEnvJson) ? null : protectedEnvJson,
                null,
                null);
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(endpointUrl);
        var trimmedUrl = endpointUrl.Trim();
        if (trimmedUrl.Length > 1000)
        {
            throw new ArgumentException("EndpointUrl must be at most 1000 characters.", nameof(endpointUrl));
        }

        return (
            null,
            "[]",
            null,
            trimmedUrl,
            string.IsNullOrWhiteSpace(protectedHeadersJson) ? null : protectedHeadersJson);
    }

    private static int ClampTimeout(int timeoutSeconds) => Math.Clamp(timeoutSeconds, 5, 120);
}
