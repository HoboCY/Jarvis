using Jarvis.Domain.Mcp;
using Xunit;

namespace Jarvis.Domain.Tests;

public sealed class McpServerConfigTests
{
    [Fact]
    public void CreateStdioClampsTimeoutAndClearsHttpFields()
    {
        var server = McpServerConfig.Create(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            "  github  ",
            McpTransportKind.Stdio,
            enabled: true,
            command: "  npx  ",
            argsJson: "[\"-y\",\"@mcp/server-github\"]",
            protectedEnvJson: "encrypted",
            endpointUrl: "https://ignored.example.com",
            protectedHeadersJson: "ignored",
            McpToolPolicy.ReadOnlyAutoApprove,
            timeoutSeconds: 999,
            nowMs: 1_000);

        Assert.Equal("github", server.Name);
        Assert.Equal("npx", server.Command);
        Assert.Null(server.EndpointUrl);
        Assert.Null(server.ProtectedHeadersJson);
        Assert.Equal(120, server.TimeoutSeconds);
    }

    [Fact]
    public void CreateHttpRequiresEndpointAndClampsLowTimeout()
    {
        var server = McpServerConfig.Create(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            "remote-mcp",
            McpTransportKind.Http,
            enabled: false,
            command: "ignored",
            argsJson: "[]",
            protectedEnvJson: "ignored",
            endpointUrl: "https://mcp.example.com/rpc",
            protectedHeadersJson: "enc-headers",
            McpToolPolicy.AllowAll,
            timeoutSeconds: 1,
            nowMs: 2_000);

        Assert.Equal(McpTransportKind.Http, server.Transport);
        Assert.Null(server.Command);
        Assert.Null(server.ProtectedEnvJson);
        Assert.Equal("https://mcp.example.com/rpc", server.EndpointUrl);
        Assert.Equal("enc-headers", server.ProtectedHeadersJson);
        Assert.Equal(5, server.TimeoutSeconds);
    }

    [Fact]
    public void CreateStdioWithoutCommandThrows()
    {
        Assert.Throws<ArgumentException>(() => McpServerConfig.Create(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            "bad",
            McpTransportKind.Stdio,
            enabled: true,
            command: "   ",
            argsJson: "[]",
            protectedEnvJson: null,
            endpointUrl: null,
            protectedHeadersJson: null,
            McpToolPolicy.ReadOnlyAutoApprove,
            timeoutSeconds: 30,
            nowMs: 1_000));
    }
}
