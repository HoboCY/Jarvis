using System.Net;
using Jarvis.Application.Mcp;
using Jarvis.Application.Web;
using Jarvis.Contracts;
using Jarvis.Domain.Mcp;
using Xunit;

namespace Jarvis.Application.Tests;

public sealed class McpAndWebTests
{
    [Fact]
    public async Task McpServerServiceMasksSecretsPreservesOnUpdateAndEnforcesPolicy()
    {
        var userId = Guid.CreateVersion7();
        var store = new InMemoryMcpServerStore();
        var protector = new PrefixMcpSecretProtector();
        var runtime = new FakeMcpClientRuntime();
        var cache = new InMemoryMcpCache();
        var service = new McpServerService(store, protector, runtime, cache, TimeProvider.System);

        var created = await service.CreateAsync(userId, new UpsertMcpServerRequest(
            Name: "github",
            Transport: "stdio",
            Enabled: true,
            Command: "npx",
            Args: ["-y", "server-github"],
            Env: new Dictionary<string, string> { ["GITHUB_TOKEN"] = "secret-123" },
            ToolPolicy: "readOnlyAutoApprove",
            TimeoutSeconds: 30), CancellationToken.None);

        Assert.Equal(McpOperationStatus.Succeeded, created.Status);
        Assert.Equal(["GITHUB_TOKEN"], created.Value!.EnvKeys);

        // Duplicate name returns Conflict.
        var dup = await service.CreateAsync(userId, new UpsertMcpServerRequest(
            Name: "github",
            Transport: "stdio",
            Command: "npx"), CancellationToken.None);
        Assert.Equal(McpOperationStatus.Conflict, dup.Status);

        // Update without Env preserves existing encrypted Env.
        var updated = await service.UpdateAsync(userId, created.Value.Id, new UpsertMcpServerRequest(
            Name: "github",
            Transport: "stdio",
            Enabled: true,
            Command: "npx",
            Args: ["-y", "server-github"],
            Env: null,
            ToolPolicy: "readOnlyAutoApprove",
            TimeoutSeconds: 45), CancellationToken.None);
        Assert.Equal(McpOperationStatus.Succeeded, updated.Status);
        Assert.Equal(["GITHUB_TOKEN"], updated.Value!.EnvKeys);
        Assert.Equal(45, updated.Value.TimeoutSeconds);

        // Read-only tool allowed under ReadOnlyAutoApprove.
        var readCall = await service.InvokeToolAsync(userId, created.Value.Id, "list_issues", "{}", isReadOnly: true, CancellationToken.None);
        Assert.True(readCall.Succeeded);

        // Write tool blocked under ReadOnlyAutoApprove.
        var writeBlocked = await service.InvokeToolAsync(userId, created.Value.Id, "create_issue", "{}", isReadOnly: false, CancellationToken.None);
        Assert.False(writeBlocked.Succeeded);
        Assert.Contains("read-only policy", writeBlocked.Error, StringComparison.OrdinalIgnoreCase);

        // Switch to AllowAll -> write tool succeeds.
        await service.UpdateAsync(userId, created.Value.Id, new UpsertMcpServerRequest(
            Name: "github",
            Transport: "stdio",
            Enabled: true,
            Command: "npx",
            ToolPolicy: "allowAll"), CancellationToken.None);
        var writeAllowed = await service.InvokeToolAsync(userId, created.Value.Id, "create_issue", "{}", isReadOnly: false, CancellationToken.None);
        Assert.True(writeAllowed.Succeeded);

        // Delete removes server.
        Assert.True(await service.DeleteAsync(userId, created.Value.Id, CancellationToken.None));
        Assert.Empty((await service.ListAsync(userId, CancellationToken.None)).Items);
    }

    [Theory]
    [InlineData("http://localhost:8080/secret", false)]
    [InlineData("http://127.0.0.1:5000", false)]
    [InlineData("http://10.0.0.5/admin", false)]
    [InlineData("http://172.16.0.1", false)]
    [InlineData("http://192.168.1.10", false)]
    [InlineData("http://169.254.169.254/latest/meta-data", false)]
    [InlineData("http://[::1]:8080", false)]
    [InlineData("http://[fc00::1]/", false)]
    [InlineData("http://[::ffff:127.0.0.1]/", false)]
    [InlineData("http://api.internal/v1", false)]
    [InlineData("http://printer.local", false)]
    [InlineData("file:///etc/passwd", false)]
    [InlineData("https://user:pass@example.com", false)]
    [InlineData("https://example.com/docs?q=1", true)]
    public void WebUrlGuardValidatesPublicHttpUrls(string url, bool expected)
    {
        var ok = WebUrlGuard.TryValidatePublicHttpUri(url, out _, out _);
        Assert.Equal(expected, ok);
    }

    private sealed class PrefixMcpSecretProtector : IMcpSecretProtector
    {
        public string Protect(string plaintext) => "ENC:" + plaintext;
        public string? Unprotect(string? protectedText) =>
            protectedText is not null && protectedText.StartsWith("ENC:", StringComparison.Ordinal)
                ? protectedText[4..]
                : null;
    }

    private sealed class InMemoryMcpServerStore : IMcpServerStore
    {
        private readonly List<McpServerConfig> items = [];

        public Task<IReadOnlyList<McpServerConfig>> ListAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<McpServerConfig>>(items.Where(x => x.UserId == userId).ToArray());

        public Task<McpServerConfig?> GetAsync(Guid userId, Guid serverId, CancellationToken cancellationToken) =>
            Task.FromResult(items.SingleOrDefault(x => x.UserId == userId && x.Id == serverId));

        public Task<McpServerConfig?> FindByNameAsync(Guid userId, string name, CancellationToken cancellationToken) =>
            Task.FromResult(items.SingleOrDefault(x => x.UserId == userId && x.Name == name));

        public Task AddAsync(McpServerConfig config, CancellationToken cancellationToken)
        {
            items.Add(config);
            return Task.CompletedTask;
        }

        public Task UpdateAsync(McpServerConfig config, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<bool> DeleteAsync(Guid userId, Guid serverId, CancellationToken cancellationToken) =>
            Task.FromResult(items.RemoveAll(x => x.UserId == userId && x.Id == serverId) > 0);
    }

    private sealed class InMemoryMcpCache : IMcpToolDiscoveryCache
    {
        private readonly Dictionary<Guid, IReadOnlyList<McpDiscoveredTool>> map = [];

        public bool TryGet(Guid userId, out IReadOnlyList<McpDiscoveredTool> tools) =>
            map.TryGetValue(userId, out tools!);

        public void SetTools(Guid userId, IReadOnlyList<McpDiscoveredTool> tools) => map[userId] = tools;

        public void Invalidate(Guid userId) => map.Remove(userId);
    }

    private sealed class FakeMcpClientRuntime : IMcpClientRuntime
    {
        public Task<McpServerProbeResult> ProbeAndListToolsAsync(McpServerResolvedConfig config, CancellationToken cancellationToken) =>
            Task.FromResult(new McpServerProbeResult(true, "2024-11-05", []));

        public Task<McpToolCallResult> CallToolAsync(McpServerResolvedConfig config, string toolName, string argumentsJson, CancellationToken cancellationToken) =>
            Task.FromResult(new McpToolCallResult(true, $"called {toolName}"));
    }
}
