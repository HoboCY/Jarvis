using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Jarvis.Contracts;
using Xunit;

namespace Jarvis.Api.IntegrationTests;

public sealed class McpApiTests : IClassFixture<TestApplicationFactory>
{
    private readonly TestApplicationFactory _factory;

    public McpApiTests(TestApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task McpServerCrudAndTestEndpointWorkAndMaskSecrets()
    {
        using var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", _factory.Token);

        var createResponse = await client.PostAsJsonAsync("/api/v1/mcp/servers", new UpsertMcpServerRequest(
            Name: "test-stdio-mcp",
            Transport: "stdio",
            Enabled: true,
            Command: "node",
            Args: ["-e", "process.exit(0)"],
            Env: new Dictionary<string, string> { ["API_KEY"] = "super-secret" },
            ToolPolicy: "readOnlyAutoApprove",
            TimeoutSeconds: 15));

        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        var created = (await createResponse.Content.ReadFromJsonAsync<McpServerResponse>())!;
        Assert.Equal("test-stdio-mcp", created.Name);
        Assert.Equal(["API_KEY"], created.EnvKeys);

        var listResponse = await client.GetFromJsonAsync<McpServerListResponse>("/api/v1/mcp/servers");
        Assert.NotNull(listResponse);
        Assert.Contains(listResponse.Items, item => item.Id == created.Id);

        var dupResponse = await client.PostAsJsonAsync("/api/v1/mcp/servers", new UpsertMcpServerRequest(
            Name: "test-stdio-mcp",
            Transport: "stdio",
            Command: "node"));
        Assert.Equal(HttpStatusCode.Conflict, dupResponse.StatusCode);

        var testResponse = await client.PostAsync($"/api/v1/mcp/servers/{created.Id}/test", null);
        Assert.Equal(HttpStatusCode.OK, testResponse.StatusCode);
        var testBody = (await testResponse.Content.ReadFromJsonAsync<TestMcpServerResponse>())!;
        Assert.False(testBody.Succeeded);

        var deleteResponse = await client.DeleteAsync($"/api/v1/mcp/servers/{created.Id}");
        Assert.Equal(HttpStatusCode.NoContent, deleteResponse.StatusCode);

        var missingTest = await client.PostAsync($"/api/v1/mcp/servers/{Guid.NewGuid()}/test", null);
        Assert.Equal(HttpStatusCode.NotFound, missingTest.StatusCode);
    }
}
