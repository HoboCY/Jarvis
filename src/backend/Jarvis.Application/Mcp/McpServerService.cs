using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jarvis.Domain.Mcp;
using Jarvis.Contracts;

namespace Jarvis.Application.Mcp;

public enum McpOperationStatus
{
    Succeeded,
    NotFound,
    Conflict,
    Invalid
}

public sealed record McpOperation<T>(
    McpOperationStatus Status,
    T? Value = default,
    string? Detail = null);

public sealed partial class McpServerService(
    IMcpServerStore store,
    IMcpSecretProtector secretProtector,
    IMcpClientRuntime clientRuntime,
    IMcpToolDiscoveryCache discoveryCache,
    TimeProvider timeProvider)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [GeneratedRegex("^[a-zA-Z0-9_-]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex ServerNameRegex();

    public async Task<McpServerListResponse> ListAsync(Guid userId, CancellationToken cancellationToken)
    {
        var items = await store.ListAsync(userId, cancellationToken);
        return new McpServerListResponse(items.Select(MapToResponse).ToArray());
    }

    public async Task<McpOperation<McpServerResponse>> CreateAsync(
        Guid userId,
        UpsertMcpServerRequest? request,
        CancellationToken cancellationToken)
    {
        if (!TryValidateAndNormalizeRequest(request, out var normalized, out var error))
        {
            return new(McpOperationStatus.Invalid, Detail: error);
        }

        var existing = await store.FindByNameAsync(userId, normalized.Name, cancellationToken);
        if (existing is not null)
        {
            return new(McpOperationStatus.Conflict, Detail: $"An MCP server named '{normalized.Name}' already exists.");
        }

        var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        var protectedEnv = ProtectDictionary(normalized.Env);
        var protectedHeaders = ProtectDictionary(normalized.Headers);

        var config = McpServerConfig.Create(
            Guid.CreateVersion7(),
            userId,
            normalized.Name,
            normalized.Transport,
            normalized.Enabled,
            normalized.Command,
            JsonSerializer.Serialize(normalized.Args, JsonOptions),
            protectedEnv,
            normalized.EndpointUrl,
            protectedHeaders,
            normalized.ToolPolicy,
            normalized.TimeoutSeconds,
            nowMs);

        await store.AddAsync(config, cancellationToken);
        discoveryCache.Invalidate(userId);
        return new(McpOperationStatus.Succeeded, MapToResponse(config));
    }

    public async Task<McpOperation<McpServerResponse>> UpdateAsync(
        Guid userId,
        Guid serverId,
        UpsertMcpServerRequest? request,
        CancellationToken cancellationToken)
    {
        if (serverId == Guid.Empty)
        {
            return new(McpOperationStatus.NotFound, Detail: "MCP server was not found.");
        }

        if (!TryValidateAndNormalizeRequest(request, out var normalized, out var error))
        {
            return new(McpOperationStatus.Invalid, Detail: error);
        }

        var existing = await store.GetAsync(userId, serverId, cancellationToken);
        if (existing is null)
        {
            return new(McpOperationStatus.NotFound, Detail: "MCP server was not found.");
        }

        var duplicate = await store.FindByNameAsync(userId, normalized.Name, cancellationToken);
        if (duplicate is not null && duplicate.Id != existing.Id)
        {
            return new(McpOperationStatus.Conflict, Detail: $"An MCP server named '{normalized.Name}' already exists.");
        }

        var protectedEnv = normalized.Env is null
            ? existing.ProtectedEnvJson
            : ProtectDictionary(normalized.Env);
        var protectedHeaders = normalized.Headers is null
            ? existing.ProtectedHeadersJson
            : ProtectDictionary(normalized.Headers);

        var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        existing.Update(
            normalized.Name,
            normalized.Transport,
            normalized.Enabled,
            normalized.Command,
            JsonSerializer.Serialize(normalized.Args, JsonOptions),
            protectedEnv,
            normalized.EndpointUrl,
            protectedHeaders,
            normalized.ToolPolicy,
            normalized.TimeoutSeconds,
            nowMs);

        await store.UpdateAsync(existing, cancellationToken);
        discoveryCache.Invalidate(userId);
        return new(McpOperationStatus.Succeeded, MapToResponse(existing));
    }

    public async Task<bool> DeleteAsync(Guid userId, Guid serverId, CancellationToken cancellationToken)
    {
        if (serverId == Guid.Empty)
        {
            return false;
        }

        var deleted = await store.DeleteAsync(userId, serverId, cancellationToken);
        if (deleted)
        {
            discoveryCache.Invalidate(userId);
        }

        return deleted;
    }

    public async Task<McpOperation<TestMcpServerResponse>> TestAsync(
        Guid userId,
        Guid serverId,
        CancellationToken cancellationToken)
    {
        if (serverId == Guid.Empty)
        {
            return new(McpOperationStatus.NotFound, Detail: "MCP server was not found.");
        }

        var existing = await store.GetAsync(userId, serverId, cancellationToken);
        if (existing is null)
        {
            return new(McpOperationStatus.NotFound, Detail: "MCP server was not found.");
        }

        discoveryCache.Invalidate(userId);
        var resolved = ResolveConfig(existing);
        var probe = await clientRuntime.ProbeAndListToolsAsync(resolved, cancellationToken);

        return new(
            McpOperationStatus.Succeeded,
            new TestMcpServerResponse(
                Succeeded: probe.Succeeded,
                ServerName: existing.Name,
                ProtocolVersion: probe.ProtocolVersion,
                Tools: probe.Tools.Select(t => new McpToolDescriptorResponse(t.ToolName, t.Description, t.IsReadOnly)).ToArray(),
                Error: probe.Error));
    }

    public async Task<IReadOnlyList<McpDiscoveredTool>> ListEnabledToolsAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        if (discoveryCache.TryGet(userId, out var cached))
        {
            return cached;
        }

        var servers = await store.ListAsync(userId, cancellationToken);
        var activeServers = servers
            .Where(server => server.Enabled && server.ToolPolicy != McpToolPolicy.Disabled)
            .ToArray();
        if (activeServers.Length == 0)
        {
            discoveryCache.SetTools(userId, []);
            return [];
        }

        var probeTasks = activeServers.Select(async server =>
        {
            var resolved = ResolveConfig(server);
            try
            {
                var probe = await clientRuntime.ProbeAndListToolsAsync(resolved, cancellationToken);
                return probe.Succeeded ? probe.Tools : Array.Empty<McpDiscoveredTool>();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                return Array.Empty<McpDiscoveredTool>();
            }
        });

        var results = await Task.WhenAll(probeTasks);
        var flattened = results.SelectMany(list => list).ToArray();
        discoveryCache.SetTools(userId, flattened);
        return flattened;
    }

    public async Task<McpToolCallResult> InvokeToolAsync(
        Guid userId,
        Guid serverId,
        string toolName,
        string argumentsJson,
        bool isReadOnly,
        CancellationToken cancellationToken)
    {
        var server = await store.GetAsync(userId, serverId, cancellationToken);
        if (server is null || !server.Enabled || server.ToolPolicy == McpToolPolicy.Disabled)
        {
            return new McpToolCallResult(
                Succeeded: false,
                ContentText: string.Empty,
                IsError: true,
                Error: "The requested MCP server is missing or disabled.");
        }

        if (server.ToolPolicy == McpToolPolicy.ReadOnlyAutoApprove && !isReadOnly)
        {
            return new McpToolCallResult(
                Succeeded: false,
                ContentText: string.Empty,
                IsError: true,
                Error: $"MCP server '{server.Name}' is set to read-only policy. Tool '{toolName}' may modify external state and is blocked until the user enables 'allowAll' in Settings -> MCP 工具.");
        }

        var resolved = ResolveConfig(server);
        return await clientRuntime.CallToolAsync(resolved, toolName, argumentsJson, cancellationToken);
    }

    private McpServerResolvedConfig ResolveConfig(McpServerConfig config)
    {
        var args = DeserializeArgs(config.ArgsJson);
        var env = UnprotectDictionary(config.ProtectedEnvJson);
        var headers = UnprotectDictionary(config.ProtectedHeadersJson);
        return new McpServerResolvedConfig(
            config.Id,
            config.Name,
            config.Transport,
            config.Command,
            args,
            env,
            config.EndpointUrl,
            headers,
            config.ToolPolicy,
            config.TimeoutSeconds);
    }

    private McpServerResponse MapToResponse(McpServerConfig config)
    {
        var args = DeserializeArgs(config.ArgsJson);
        var envKeys = UnprotectDictionary(config.ProtectedEnvJson).Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
        var headerKeys = UnprotectDictionary(config.ProtectedHeadersJson).Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();

        return new McpServerResponse(
            Id: config.Id,
            Name: config.Name,
            Transport: FormatTransport(config.Transport),
            Enabled: config.Enabled,
            Command: config.Command,
            Args: args,
            EnvKeys: envKeys,
            EndpointUrl: config.EndpointUrl,
            HeaderKeys: headerKeys,
            ToolPolicy: FormatPolicy(config.ToolPolicy),
            TimeoutSeconds: config.TimeoutSeconds,
            CreatedAtMs: config.CreatedAtMs,
            UpdatedAtMs: config.UpdatedAtMs);
    }

    private string? ProtectDictionary(IReadOnlyDictionary<string, string>? values)
    {
        if (values is null || values.Count == 0)
        {
            return null;
        }

        var json = JsonSerializer.Serialize(values, JsonOptions);
        return secretProtector.Protect(json);
    }

    private Dictionary<string, string> UnprotectDictionary(string? protectedText)
    {
        if (string.IsNullOrWhiteSpace(protectedText))
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        var plaintext = secretProtector.Unprotect(protectedText);
        if (string.IsNullOrWhiteSpace(plaintext))
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(plaintext, JsonOptions);
            return parsed is null
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                : new Dictionary<string, string>(parsed, StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }
    }

    private static string[] DeserializeArgs(string? argsJson)
    {
        if (string.IsNullOrWhiteSpace(argsJson))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<string[]>(argsJson, JsonOptions) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static bool TryValidateAndNormalizeRequest(
        UpsertMcpServerRequest? request,
        out NormalizedMcpServerRequest normalized,
        out string error)
    {
        normalized = null!;
        error = string.Empty;
        if (request is null)
        {
            error = "Request body is required.";
            return false;
        }

        var name = request.Name?.Trim() ?? string.Empty;
        if (!ServerNameRegex().IsMatch(name))
        {
            error = "Name must be 1 to 64 characters using only letters, digits, '-' or '_'.";
            return false;
        }

        if (!TryParseTransport(request.Transport, out var transport))
        {
            error = "Transport must be 'stdio' or 'http'.";
            return false;
        }

        if (!TryParsePolicy(request.ToolPolicy, out var policy))
        {
            error = "ToolPolicy must be 'readOnlyAutoApprove', 'allowAll', or 'disabled'.";
            return false;
        }

        var timeout = request.TimeoutSeconds ?? 30;
        if (timeout is < 5 or > 120)
        {
            error = "TimeoutSeconds must be between 5 and 120.";
            return false;
        }

        string? command = null;
        IReadOnlyList<string> args = [];
        string? endpointUrl = null;
        IReadOnlyDictionary<string, string>? env = null;
        IReadOnlyDictionary<string, string>? headers = null;

        if (transport == McpTransportKind.Stdio)
        {
            command = request.Command?.Trim();
            if (string.IsNullOrWhiteSpace(command) || command.Length > 500)
            {
                error = "Command is required for stdio MCP servers and must be at most 500 characters.";
                return false;
            }

            args = (request.Args ?? [])
                .Where(item => !string.IsNullOrWhiteSpace(item))
                .Select(item => item.Trim())
                .ToArray();
            env = NormalizeKeyValueMap(request.Env);
        }
        else
        {
            endpointUrl = request.EndpointUrl?.Trim();
            if (string.IsNullOrWhiteSpace(endpointUrl)
                || endpointUrl.Length > 1000
                || !Uri.TryCreate(endpointUrl, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                || !string.IsNullOrEmpty(uri.UserInfo))
            {
                error = "EndpointUrl must be a valid http or https URL without embedded credentials.";
                return false;
            }

            if (IPAddress.TryParse(uri.Host, out var ip) && IsCloudMetadataAddress(ip))
            {
                error = "EndpointUrl cannot target cloud metadata IP addresses.";
                return false;
            }

            headers = NormalizeKeyValueMap(request.Headers);
        }

        normalized = new NormalizedMcpServerRequest(
            name,
            transport,
            request.Enabled,
            command,
            args,
            env,
            endpointUrl,
            headers,
            policy,
            timeout);
        return true;
    }

    private static Dictionary<string, string>? NormalizeKeyValueMap(IReadOnlyDictionary<string, string>? source)
    {
        if (source is null)
        {
            return null;
        }

        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in source)
        {
            if (string.IsNullOrWhiteSpace(pair.Key))
            {
                continue;
            }

            result[pair.Key.Trim()] = pair.Value ?? string.Empty;
        }

        return result;
    }

    private static bool IsCloudMetadataAddress(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }

        var bytes = ip.GetAddressBytes();
        return bytes.Length == 4 && bytes[0] == 169 && bytes[1] == 254;
    }

    private static bool TryParseTransport(string? raw, out McpTransportKind transport)
    {
        transport = default;
        if (string.Equals(raw?.Trim(), "stdio", StringComparison.OrdinalIgnoreCase))
        {
            transport = McpTransportKind.Stdio;
            return true;
        }

        if (string.Equals(raw?.Trim(), "http", StringComparison.OrdinalIgnoreCase))
        {
            transport = McpTransportKind.Http;
            return true;
        }

        return false;
    }

    private static bool TryParsePolicy(string? raw, out McpToolPolicy policy)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            policy = McpToolPolicy.ReadOnlyAutoApprove;
            return true;
        }

        switch (raw.Trim().ToLowerInvariant())
        {
            case "readonlyautoapprove":
            case "read_only_auto_approve":
                policy = McpToolPolicy.ReadOnlyAutoApprove;
                return true;
            case "allowall":
            case "allow_all":
                policy = McpToolPolicy.AllowAll;
                return true;
            case "disabled":
                policy = McpToolPolicy.Disabled;
                return true;
            default:
                policy = default;
                return false;
        }
    }

    private static string FormatTransport(McpTransportKind transport) => transport switch
    {
        McpTransportKind.Stdio => "stdio",
        McpTransportKind.Http => "http",
        _ => "stdio"
    };

    private static string FormatPolicy(McpToolPolicy policy) => policy switch
    {
        McpToolPolicy.ReadOnlyAutoApprove => "readOnlyAutoApprove",
        McpToolPolicy.AllowAll => "allowAll",
        McpToolPolicy.Disabled => "disabled",
        _ => "readOnlyAutoApprove"
    };

    private sealed record NormalizedMcpServerRequest(
        string Name,
        McpTransportKind Transport,
        bool Enabled,
        string? Command,
        IReadOnlyList<string> Args,
        IReadOnlyDictionary<string, string>? Env,
        string? EndpointUrl,
        IReadOnlyDictionary<string, string>? Headers,
        McpToolPolicy ToolPolicy,
        int TimeoutSeconds);
}
