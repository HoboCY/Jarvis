using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Jarvis.Application.Mcp;
using Jarvis.Domain.Mcp;
using Jarvis.Infrastructure.Skills;

namespace Jarvis.Infrastructure.Mcp;

public sealed class McpJsonRpcClient(IHttpClientFactory httpClientFactory) : IMcpClientRuntime
{
    public const string HttpClientName = "McpHttpClient";
    private const string ProtocolVersion = "2024-11-05";
    private const int MaxOutputChars = 32_000;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static readonly string[] ReadOnlyPrefixes =
    [
        "get_", "list_", "read_", "search_", "query_", "find_", "fetch_", "describe_", "show_", "count_", "check_"
    ];

    public async Task<McpServerProbeResult> ProbeAndListToolsAsync(
        McpServerResolvedConfig config,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(config.TimeoutSeconds, 5, 120)));

        try
        {
            if (config.Transport == McpTransportKind.Stdio)
            {
                return await ProbeStdioAsync(config, timeoutCts.Token);
            }

            return await ProbeHttpAsync(config, timeoutCts.Token);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return new McpServerProbeResult(false, null, [], $"MCP server '{config.Name}' timed out after {config.TimeoutSeconds}s.");
        }
        catch (Exception ex)
        {
            return new McpServerProbeResult(false, null, [], $"MCP server '{config.Name}' failed: {ex.Message}");
        }
    }

    public async Task<McpToolCallResult> CallToolAsync(
        McpServerResolvedConfig config,
        string toolName,
        string argumentsJson,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentException.ThrowIfNullOrWhiteSpace(toolName);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(config.TimeoutSeconds, 5, 120)));

        try
        {
            if (config.Transport == McpTransportKind.Stdio)
            {
                return await CallStdioToolAsync(config, toolName, argumentsJson, timeoutCts.Token);
            }

            return await CallHttpToolAsync(config, toolName, argumentsJson, timeoutCts.Token);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return new McpToolCallResult(false, string.Empty, true, $"MCP tool '{toolName}' timed out after {config.TimeoutSeconds}s.");
        }
        catch (Exception ex)
        {
            return new McpToolCallResult(false, string.Empty, true, $"MCP tool '{toolName}' failed: {ex.Message}");
        }
    }

    private static async Task<McpServerProbeResult> ProbeStdioAsync(
        McpServerResolvedConfig config,
        CancellationToken cancellationToken)
    {
        var (process, stderrBuffer) = StartStdioProcess(config);
        try
        {
            var initPayload = BuildInitializeRequest(1);
            await WriteStdioMessageAsync(process, initPayload, cancellationToken);
            using var initDoc = await ReadStdioResponseAsync(process, stderrBuffer, 1, cancellationToken);
            if (TryGetRpcError(initDoc.RootElement, out var initError))
            {
                return new McpServerProbeResult(false, null, [], initError);
            }

            var protocolVersion = TryGetProtocolVersion(initDoc.RootElement);
            await WriteStdioMessageAsync(process, BuildInitializedNotification(), cancellationToken);

            var listPayload = BuildToolsListRequest(2);
            await WriteStdioMessageAsync(process, listPayload, cancellationToken);
            using var listDoc = await ReadStdioResponseAsync(process, stderrBuffer, 2, cancellationToken);
            if (TryGetRpcError(listDoc.RootElement, out var listError))
            {
                return new McpServerProbeResult(false, protocolVersion, [], listError);
            }

            var tools = ParseTools(config, listDoc.RootElement);
            return new McpServerProbeResult(true, protocolVersion, tools);
        }
        finally
        {
            KillProcessTreeQuietly(process);
            process.Dispose();
        }
    }

    private static async Task<McpToolCallResult> CallStdioToolAsync(
        McpServerResolvedConfig config,
        string toolName,
        string argumentsJson,
        CancellationToken cancellationToken)
    {
        var (process, stderrBuffer) = StartStdioProcess(config);
        try
        {
            await WriteStdioMessageAsync(process, BuildInitializeRequest(1), cancellationToken);
            using var initDoc = await ReadStdioResponseAsync(process, stderrBuffer, 1, cancellationToken);
            if (TryGetRpcError(initDoc.RootElement, out var initError))
            {
                return new McpToolCallResult(false, string.Empty, true, initError);
            }

            await WriteStdioMessageAsync(process, BuildInitializedNotification(), cancellationToken);

            var callPayload = BuildToolCallRequest(2, toolName, argumentsJson);
            await WriteStdioMessageAsync(process, callPayload, cancellationToken);
            using var callDoc = await ReadStdioResponseAsync(process, stderrBuffer, 2, cancellationToken);
            if (TryGetRpcError(callDoc.RootElement, out var callError))
            {
                return new McpToolCallResult(false, string.Empty, true, callError);
            }

            return ParseToolCallResult(callDoc.RootElement);
        }
        finally
        {
            KillProcessTreeQuietly(process);
            process.Dispose();
        }
    }

    private async Task<McpServerProbeResult> ProbeHttpAsync(
        McpServerResolvedConfig config,
        CancellationToken cancellationToken)
    {
        var client = httpClientFactory.CreateClient(HttpClientName);
        var (initDoc, sessionId, initHttpError) = await SendHttpRpcAsync(
            client,
            config,
            BuildInitializeRequest(1),
            sessionId: null,
            expectResponse: true,
            cancellationToken);

        if (initHttpError is not null || initDoc is null)
        {
            return new McpServerProbeResult(false, null, [], initHttpError ?? "Empty initialize response.");
        }

        using (initDoc)
        {
            if (TryGetRpcError(initDoc.RootElement, out var rpcError))
            {
                return new McpServerProbeResult(false, null, [], rpcError);
            }

            var protocolVersion = TryGetProtocolVersion(initDoc.RootElement);
            await SendHttpRpcAsync(
                client,
                config,
                BuildInitializedNotification(),
                sessionId,
                expectResponse: false,
                cancellationToken);

            var (listDoc, _, listHttpError) = await SendHttpRpcAsync(
                client,
                config,
                BuildToolsListRequest(2),
                sessionId,
                expectResponse: true,
                cancellationToken);

            if (listHttpError is not null || listDoc is null)
            {
                return new McpServerProbeResult(false, protocolVersion, [], listHttpError ?? "Empty tools/list response.");
            }

            using (listDoc)
            {
                if (TryGetRpcError(listDoc.RootElement, out var listRpcError))
                {
                    return new McpServerProbeResult(false, protocolVersion, [], listRpcError);
                }

                var tools = ParseTools(config, listDoc.RootElement);
                return new McpServerProbeResult(true, protocolVersion, tools);
            }
        }
    }

    private async Task<McpToolCallResult> CallHttpToolAsync(
        McpServerResolvedConfig config,
        string toolName,
        string argumentsJson,
        CancellationToken cancellationToken)
    {
        var client = httpClientFactory.CreateClient(HttpClientName);
        var (initDoc, sessionId, initHttpError) = await SendHttpRpcAsync(
            client,
            config,
            BuildInitializeRequest(1),
            sessionId: null,
            expectResponse: true,
            cancellationToken);

        if (initHttpError is not null || initDoc is null)
        {
            return new McpToolCallResult(false, string.Empty, true, initHttpError ?? "Empty initialize response.");
        }

        using (initDoc)
        {
            if (TryGetRpcError(initDoc.RootElement, out var initRpcError))
            {
                return new McpToolCallResult(false, string.Empty, true, initRpcError);
            }

            await SendHttpRpcAsync(
                client,
                config,
                BuildInitializedNotification(),
                sessionId,
                expectResponse: false,
                cancellationToken);

            var (callDoc, _, callHttpError) = await SendHttpRpcAsync(
                client,
                config,
                BuildToolCallRequest(2, toolName, argumentsJson),
                sessionId,
                expectResponse: true,
                cancellationToken);

            if (callHttpError is not null || callDoc is null)
            {
                return new McpToolCallResult(false, string.Empty, true, callHttpError ?? "Empty tools/call response.");
            }

            using (callDoc)
            {
                if (TryGetRpcError(callDoc.RootElement, out var callRpcError))
                {
                    return new McpToolCallResult(false, string.Empty, true, callRpcError);
                }

                return ParseToolCallResult(callDoc.RootElement);
            }
        }
    }

    private static async Task<(JsonDocument? Doc, string? SessionId, string? Error)> SendHttpRpcAsync(
        HttpClient client,
        McpServerResolvedConfig config,
        string jsonPayload,
        string? sessionId,
        bool expectResponse,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, config.EndpointUrl);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        foreach (var header in config.Headers)
        {
            request.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        if (!string.IsNullOrWhiteSpace(sessionId))
        {
            request.Headers.TryAddWithoutValidation("Mcp-Session-Id", sessionId);
        }

        request.Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");

        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        var nextSessionId = response.Headers.TryGetValues("Mcp-Session-Id", out var values)
            ? values.FirstOrDefault() ?? sessionId
            : sessionId;

        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            var snippet = body.Length > 300 ? body[..300] : body;
            return (null, nextSessionId, $"HTTP {(int)response.StatusCode}: {snippet}");
        }

        if (!expectResponse)
        {
            return (null, nextSessionId, null);
        }

        var mediaType = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
        var rawBody = await response.Content.ReadAsStringAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(rawBody))
        {
            return (null, nextSessionId, "MCP HTTP server returned an empty body.");
        }

        if (mediaType.Contains("text/event-stream", StringComparison.OrdinalIgnoreCase))
        {
            var doc = ParseSseJsonRpcDocument(rawBody);
            return doc is null
                ? (null, nextSessionId, "MCP SSE stream did not contain a JSON-RPC response.")
                : (doc, nextSessionId, null);
        }

        return (JsonDocument.Parse(rawBody), nextSessionId, null);
    }

    private static JsonDocument? ParseSseJsonRpcDocument(string sseBody)
    {
        JsonDocument? lastDoc = null;
        var dataBuffer = new StringBuilder();
        using var reader = new StringReader(sseBody);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (line.Length == 0)
            {
                if (dataBuffer.Length > 0)
                {
                    lastDoc?.Dispose();
                    if (TryParseJson(dataBuffer.ToString(), out var parsed))
                    {
                        lastDoc = parsed;
                        if (parsed.RootElement.TryGetProperty("id", out _))
                        {
                            return lastDoc;
                        }
                    }

                    dataBuffer.Clear();
                }

                continue;
            }

            if (line.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                if (dataBuffer.Length > 0)
                {
                    dataBuffer.Append('\n');
                }

                dataBuffer.Append(line[5..].TrimStart());
            }
        }

        if (dataBuffer.Length > 0 && TryParseJson(dataBuffer.ToString(), out var trailing))
        {
            lastDoc?.Dispose();
            lastDoc = trailing;
        }

        return lastDoc;
    }

    private static (Process Process, StringBuilder StderrBuffer) StartStdioProcess(McpServerResolvedConfig config)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = config.Command!,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardOutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)
        };

        ProcessSkillScriptRunner.EnrichPath(startInfo);
        foreach (var arg in config.Args)
        {
            startInfo.ArgumentList.Add(arg);
        }

        foreach (var pair in config.Env)
        {
            startInfo.Environment[pair.Key] = pair.Value;
        }

        var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            throw new InvalidOperationException($"Failed to start MCP command '{config.Command}'.");
        }

        var stderrBuffer = new StringBuilder();
        // Drain stderr asynchronously to avoid pipe buffer deadlocks and capture diagnostic tail.
        _ = Task.Run(async () =>
        {
            try
            {
                string? errLine;
                while ((errLine = await process.StandardError.ReadLineAsync()) is not null)
                {
                    lock (stderrBuffer)
                    {
                        if (stderrBuffer.Length < 2_048)
                        {
                            stderrBuffer.AppendLine(errLine);
                        }
                    }
                }
            }
            catch
            {
                // Ignore stream teardown errors.
            }
        });

        return (process, stderrBuffer);
    }

    private static async Task WriteStdioMessageAsync(
        Process process,
        string jsonPayload,
        CancellationToken cancellationToken)
    {
        await process.StandardInput.WriteLineAsync(jsonPayload.AsMemory(), cancellationToken);
        await process.StandardInput.FlushAsync(cancellationToken);
    }

    private static async Task<JsonDocument> ReadStdioResponseAsync(
        Process process,
        StringBuilder stderrBuffer,
        int expectedId,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            var line = await process.StandardOutput.ReadLineAsync(cancellationToken);
            if (line is null)
            {
                string stderrTail;
                lock (stderrBuffer)
                {
                    stderrTail = stderrBuffer.ToString().Trim();
                }

                var detail = string.IsNullOrEmpty(stderrTail)
                    ? "MCP stdio server closed stdout before sending a response."
                    : $"MCP stdio server closed stdout before sending a response. Stderr: {stderrTail}";
                throw new InvalidOperationException(detail);
            }

            if (string.IsNullOrWhiteSpace(line) || !TryParseJson(line, out var doc))
            {
                continue;
            }

            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("id", out var idElement)
                && idElement.ValueKind == JsonValueKind.Number
                && idElement.TryGetInt32(out var actualId)
                && actualId == expectedId)
            {
                return doc;
            }

            doc.Dispose();
        }
    }

    private static void KillProcessTreeQuietly(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Ignore cleanup failures.
        }
    }

    private static string BuildInitializeRequest(int id) => JsonSerializer.Serialize(new
    {
        jsonrpc = "2.0",
        id,
        method = "initialize",
        @params = new
        {
            protocolVersion = ProtocolVersion,
            capabilities = new { },
            clientInfo = new { name = "jarvis", version = "1.0.0" }
        }
    }, JsonOptions);

    private static string BuildInitializedNotification() => JsonSerializer.Serialize(new
    {
        jsonrpc = "2.0",
        method = "notifications/initialized"
    }, JsonOptions);

    private static string BuildToolsListRequest(int id) => JsonSerializer.Serialize(new
    {
        jsonrpc = "2.0",
        id,
        method = "tools/list",
        @params = new { }
    }, JsonOptions);

    private static string BuildToolCallRequest(int id, string toolName, string argumentsJson)
    {
        using var argsDoc = TryParseJson(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson, out var parsed)
            ? parsed
            : JsonDocument.Parse("{}");

        return JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            id,
            method = "tools/call",
            @params = new
            {
                name = toolName,
                arguments = argsDoc.RootElement
            }
        }, JsonOptions);
    }

    private static bool TryParseJson(string raw, out JsonDocument doc)
    {
        try
        {
            doc = JsonDocument.Parse(raw);
            return true;
        }
        catch (JsonException)
        {
            doc = null!;
            return false;
        }
    }

    private static bool TryGetRpcError(JsonElement root, out string error)
    {
        error = string.Empty;
        if (!root.TryGetProperty("error", out var errorElement) || errorElement.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        var code = errorElement.TryGetProperty("code", out var codeEl) ? codeEl.ToString() : "unknown";
        var message = errorElement.TryGetProperty("message", out var msgEl) ? msgEl.GetString() : "MCP JSON-RPC error";
        error = $"MCP error ({code}): {message}";
        return true;
    }

    private static string? TryGetProtocolVersion(JsonElement root)
    {
        if (root.TryGetProperty("result", out var result)
            && result.TryGetProperty("protocolVersion", out var version)
            && version.ValueKind == JsonValueKind.String)
        {
            return version.GetString();
        }

        return null;
    }

    private static List<McpDiscoveredTool> ParseTools(McpServerResolvedConfig config, JsonElement root)
    {
        if (!root.TryGetProperty("result", out var result)
            || !result.TryGetProperty("tools", out var toolsEl)
            || toolsEl.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var list = new List<McpDiscoveredTool>();
        foreach (var item in toolsEl.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("name", out var nameEl)
                || nameEl.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var toolName = nameEl.GetString()?.Trim();
            if (string.IsNullOrWhiteSpace(toolName))
            {
                continue;
            }

            var description = item.TryGetProperty("description", out var descEl) && descEl.ValueKind == JsonValueKind.String
                ? descEl.GetString() ?? string.Empty
                : string.Empty;

            var schemaJson = item.TryGetProperty("inputSchema", out var schemaEl) && schemaEl.ValueKind == JsonValueKind.Object
                ? schemaEl.GetRawText()
                : "{\"type\":\"object\",\"properties\":{}}";

            var isReadOnly = ClassifyReadOnly(toolName, item);
            list.Add(new McpDiscoveredTool(
                config.Id,
                config.Name,
                toolName,
                description,
                schemaJson,
                isReadOnly));
        }

        return list;
    }

    private static bool ClassifyReadOnly(string toolName, JsonElement toolElement)
    {
        if (toolElement.TryGetProperty("annotations", out var annotations) && annotations.ValueKind == JsonValueKind.Object)
        {
            if (annotations.TryGetProperty("readOnlyHint", out var readOnlyHint)
                && readOnlyHint.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                return readOnlyHint.GetBoolean();
            }

            if (annotations.TryGetProperty("destructiveHint", out var destructiveHint)
                && destructiveHint.ValueKind == JsonValueKind.True)
            {
                return false;
            }
        }

        var lower = toolName.ToLowerInvariant();
        return ReadOnlyPrefixes.Any(prefix => lower.StartsWith(prefix, StringComparison.Ordinal));
    }

    private static McpToolCallResult ParseToolCallResult(JsonElement root)
    {
        if (!root.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object)
        {
            return new McpToolCallResult(false, string.Empty, true, "MCP tools/call returned no result.");
        }

        var isError = result.TryGetProperty("isError", out var errEl)
            && errEl.ValueKind == JsonValueKind.True;

        var parts = new List<string>();
        if (result.TryGetProperty("content", out var contentEl) && contentEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in contentEl.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var type = item.TryGetProperty("type", out var typeEl) ? typeEl.GetString() : null;
                if (string.Equals(type, "text", StringComparison.OrdinalIgnoreCase)
                    && item.TryGetProperty("text", out var textEl)
                    && textEl.ValueKind == JsonValueKind.String)
                {
                    var text = textEl.GetString();
                    if (!string.IsNullOrEmpty(text))
                    {
                        parts.Add(text);
                    }
                }
                else if (string.Equals(type, "resource", StringComparison.OrdinalIgnoreCase)
                    && item.TryGetProperty("resource", out var resEl)
                    && resEl.ValueKind == JsonValueKind.Object)
                {
                    if (resEl.TryGetProperty("text", out var resText) && resText.ValueKind == JsonValueKind.String)
                    {
                        parts.Add(resText.GetString() ?? string.Empty);
                    }
                    else if (resEl.TryGetProperty("uri", out var resUri))
                    {
                        parts.Add($"[resource: {resUri.GetString()}]");
                    }
                }
                else if (string.Equals(type, "image", StringComparison.OrdinalIgnoreCase))
                {
                    var mime = item.TryGetProperty("mimeType", out var mimeEl) ? mimeEl.GetString() : "image";
                    parts.Add($"[image content ({mime})]");
                }
            }
        }

        var combined = string.Join("\n", parts);
        if (combined.Length > MaxOutputChars)
        {
            combined = combined[..MaxOutputChars] + "\n...[truncated]";
        }

        return new McpToolCallResult(
            Succeeded: !isError,
            ContentText: combined,
            IsError: isError,
            Error: isError ? (string.IsNullOrWhiteSpace(combined) ? "MCP tool reported an error." : combined) : null);
    }
}
