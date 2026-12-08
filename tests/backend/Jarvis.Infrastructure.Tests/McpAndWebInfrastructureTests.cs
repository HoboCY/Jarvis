using System.Net;
using System.Text;
using System.Text.Json;
using Jarvis.Application.Conversations;
using Jarvis.Application.Mcp;
using Jarvis.Application.Web;
using Jarvis.Domain.Mcp;
using Jarvis.Infrastructure.Agent;
using Jarvis.Infrastructure.Agent.Plugins;
using Jarvis.Infrastructure.Mcp;
using Jarvis.Infrastructure.Web;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Jarvis.Infrastructure.Tests;

public sealed class McpAndWebInfrastructureTests
{
    [Fact]
    public async Task McpJsonRpcClientSupportsHttpJsonAndSseWithSessionId()
    {
        var seenSessions = new List<string?>();
        var handler = new StubHttpMessageHandler(async (request, ct) =>
        {
            var body = await request.Content!.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(body);
            var method = doc.RootElement.GetProperty("method").GetString();
            var session = request.Headers.TryGetValues("Mcp-Session-Id", out var vals) ? vals.FirstOrDefault() : null;
            seenSessions.Add($"{method}:{session}");

            if (method == "initialize")
            {
                var resp = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        "{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"protocolVersion\":\"2024-11-05\",\"capabilities\":{}}}",
                        Encoding.UTF8,
                        "application/json")
                };
                resp.Headers.Add("Mcp-Session-Id", "sess-42");
                return resp;
            }

            if (method == "notifications/initialized")
            {
                return new HttpResponseMessage(HttpStatusCode.Accepted);
            }

            if (method == "tools/list")
            {
                var sse = "event: message\ndata: {\"jsonrpc\":\"2.0\",\"id\":2,\"result\":{\"tools\":[{\"name\":\"list_notes\",\"description\":\"List notes\",\"inputSchema\":{\"type\":\"object\",\"properties\":{}},\"annotations\":{\"readOnlyHint\":true}},{\"name\":\"write_note\",\"description\":\"Write note\",\"inputSchema\":{\"type\":\"object\",\"properties\":{}}}]}}\n\n";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(sse, Encoding.UTF8, "text/event-stream")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "{\"jsonrpc\":\"2.0\",\"id\":2,\"result\":{\"content\":[{\"type\":\"text\",\"text\":\"note-content\"}],\"isError\":false}}",
                    Encoding.UTF8,
                    "application/json")
            };
        });

        var client = new McpJsonRpcClient(new StubHttpClientFactory(new HttpClient(handler)));
        var config = new McpServerResolvedConfig(
            Guid.NewGuid(),
            "notes",
            McpTransportKind.Http,
            null,
            [],
            new Dictionary<string, string>(),
            "https://mcp.example.com/rpc",
            new Dictionary<string, string>(),
            McpToolPolicy.ReadOnlyAutoApprove,
            15);

        var probe = await client.ProbeAndListToolsAsync(config, CancellationToken.None);
        Assert.True(probe.Succeeded);
        Assert.Equal("2024-11-05", probe.ProtocolVersion);
        Assert.Equal(2, probe.Tools.Count);
        Assert.True(probe.Tools[0].IsReadOnly);
        Assert.False(probe.Tools[1].IsReadOnly);
        Assert.Contains("notifications/initialized:sess-42", seenSessions);
        Assert.Contains("tools/list:sess-42", seenSessions);

        var call = await client.CallToolAsync(config, "list_notes", "{}", CancellationToken.None);
        Assert.True(call.Succeeded);
        Assert.Equal("note-content", call.ContentText);
    }

    [Fact]
    public async Task McpJsonRpcClientSupportsRealStdioProcess()
    {
        var script = """
            const rl = require('readline').createInterface({ input: process.stdin });
            rl.on('line', (line) => {
              const msg = JSON.parse(line);
              if (msg.method === 'initialize') {
                process.stdout.write(JSON.stringify({ jsonrpc: '2.0', id: msg.id, result: { protocolVersion: '2024-11-05', capabilities: {} } }) + '\n');
              } else if (msg.method === 'tools/list') {
                process.stdout.write(JSON.stringify({ jsonrpc: '2.0', id: msg.id, result: { tools: [{ name: 'get_ping', description: 'Ping', inputSchema: { type: 'object', properties: {} } }] } }) + '\n');
              } else if (msg.method === 'tools/call') {
                process.stdout.write(JSON.stringify({ jsonrpc: '2.0', id: msg.id, result: { content: [{ type: 'text', text: 'pong:' + (msg.params.arguments.msg || '') }] } }) + '\n');
              }
            });
            """;

        var client = new McpJsonRpcClient(new StubHttpClientFactory(new HttpClient()));
        var config = new McpServerResolvedConfig(
            Guid.NewGuid(),
            "stdio-test",
            McpTransportKind.Stdio,
            "node",
            ["-e", script],
            new Dictionary<string, string>(),
            null,
            new Dictionary<string, string>(),
            McpToolPolicy.ReadOnlyAutoApprove,
            15);

        var probe = await client.ProbeAndListToolsAsync(config, CancellationToken.None);
        Assert.True(probe.Succeeded, probe.Error);
        var tool = Assert.Single(probe.Tools);
        Assert.Equal("get_ping", tool.ToolName);
        Assert.True(tool.IsReadOnly);

        var call = await client.CallToolAsync(config, "get_ping", "{\"msg\":\"hello\"}", CancellationToken.None);
        Assert.True(call.Succeeded, call.Error);
        Assert.Equal("pong:hello", call.ContentText);
    }

    [Fact]
    public void McpToolPluginSanitizesAndDeduplicatesToolNames()
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var first = McpToolPlugin.BuildUniqueSafeToolName("my.server", "read/file", used);
        var second = McpToolPlugin.BuildUniqueSafeToolName("my.server", "read/file", used);

        Assert.Equal("mcp__my_server__read_file", first);
        Assert.Equal("mcp__my_server__read_file_2", second);
    }

    [Fact]
    public async Task McpToolPluginIsolatesDiscoveryFailures()
    {
        var failingStore = new ThrowingMcpStore();
        var service = new McpServerService(
            failingStore,
            new NoopProtector(),
            new McpJsonRpcClient(new StubHttpClientFactory(new HttpClient())),
            new McpToolDiscoveryCache(TimeProvider.System),
            TimeProvider.System);
        var plugin = new McpToolPlugin(service, NullLogger<McpToolPlugin>.Instance);

        var context = new JarvisAgentTurnContext(new TextAgentRuntimeRequest(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "k1", "hi", "sys", [], null, [], false, false, false));

        var tools = await plugin.CreateToolsAsync(context, CancellationToken.None);
        Assert.Empty(tools);
    }

    [Fact]
    public async Task HttpWebSearchClientParsesDuckDuckGoAndTavily()
    {
        var handler = new StubHttpMessageHandler((request, _) =>
        {
            if (request.RequestUri!.Host.Contains("duckduckgo", StringComparison.OrdinalIgnoreCase))
            {
                var html = """
                    <div class="result">
                      <a class="result__a" href="//duckduckgo.com/l/?uddg=https%3A%2F%2Fexample.com%2Fguide">Example Guide</a>
                      <a class="result__snippet">A <b>useful</b> snippet.</a>
                    </div>
                    """;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(html, Encoding.UTF8, "text/html")
                });
            }

            var tavilyJson = """{"results":[{"title":"Tavily Result","url":"https://tavily.example.com","content":"Snippet"}]}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(tavilyJson, Encoding.UTF8, "application/json")
            });
        });

        var ddgClient = new HttpWebSearchClient(
            new StubHttpClientFactory(new HttpClient(handler)),
            Options.Create(new WebSearchOptions { Provider = "DuckDuckGo" }));
        var ddgResult = await ddgClient.SearchAsync("test", 5, CancellationToken.None);
        Assert.True(ddgResult.Succeeded);
        Assert.Equal("duckduckgo", ddgResult.Provider);
        var item = Assert.Single(ddgResult.Results);
        Assert.Equal("https://example.com/guide", item.Url);
        Assert.Equal("Example Guide", item.Title);
        Assert.Equal("A useful snippet.", item.Snippet);

        var tavilyClient = new HttpWebSearchClient(
            new StubHttpClientFactory(new HttpClient(handler)),
            Options.Create(new WebSearchOptions { Provider = "Auto", TavilyApiKey = "tvly-test" }));
        var tavilyResult = await tavilyClient.SearchAsync("test", 5, CancellationToken.None);
        Assert.True(tavilyResult.Succeeded);
        Assert.Equal("tavily", tavilyResult.Provider);
        Assert.Equal("https://tavily.example.com", Assert.Single(tavilyResult.Results).Url);
    }

    [Fact]
    public async Task HttpWebPageFetcherExtractsTextAndBlocksRedirectToPrivateIp()
    {
        var handler = new StubHttpMessageHandler((request, _) =>
        {
            if (request.RequestUri!.AbsoluteUri.Contains("/redirect-local", StringComparison.Ordinal))
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Redirect);
                redirect.Headers.Location = new Uri("http://127.0.0.1:8080/secret");
                return Task.FromResult(redirect);
            }

            var html = "<html><head><title>Hello &amp; World</title><script>alert(1)</script></head><body><h1>Main</h1><p>Body text.</p></body></html>";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(html, Encoding.UTF8, "text/html")
            });
        });

        var fetcher = new HttpWebPageFetcher(
            new StubHttpClientFactory(new HttpClient(handler)),
            new StaticDnsResolver(IPAddress.Parse("93.184.216.34")),
            Options.Create(new WebSearchOptions { MaxExtractedChars = 500 }));

        var ok = await fetcher.FetchAsync(new Uri("https://example.com/page"), CancellationToken.None);
        Assert.True(ok.Succeeded);
        Assert.Equal("Hello & World", ok.Title);
        Assert.Contains("Main", ok.ContentText);
        Assert.Contains("Body text.", ok.ContentText);
        Assert.DoesNotContain("alert(1)", ok.ContentText);

        var blocked = await fetcher.FetchAsync(new Uri("https://example.com/redirect-local"), CancellationToken.None);
        Assert.False(blocked.Succeeded);
        Assert.Contains("not allowed", blocked.Error, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class StubHttpClientFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> fn)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            fn(request, cancellationToken);
    }

    private sealed class StaticDnsResolver(params IPAddress[] addresses) : IDnsResolver
    {
        public Task<IPAddress[]> GetHostAddressesAsync(string host, CancellationToken cancellationToken) =>
            Task.FromResult(addresses);
    }

    private sealed class NoopProtector : IMcpSecretProtector
    {
        public string Protect(string plaintext) => plaintext;
        public string? Unprotect(string? protectedText) => protectedText;
    }

    private sealed class ThrowingMcpStore : IMcpServerStore
    {
        public Task<IReadOnlyList<McpServerConfig>> ListAsync(Guid userId, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("DB unavailable");
        public Task<McpServerConfig?> GetAsync(Guid userId, Guid serverId, CancellationToken cancellationToken) => Task.FromResult<McpServerConfig?>(null);
        public Task<McpServerConfig?> FindByNameAsync(Guid userId, string name, CancellationToken cancellationToken) => Task.FromResult<McpServerConfig?>(null);
        public Task AddAsync(McpServerConfig config, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task UpdateAsync(McpServerConfig config, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<bool> DeleteAsync(Guid userId, Guid serverId, CancellationToken cancellationToken) => Task.FromResult(false);
    }
}
