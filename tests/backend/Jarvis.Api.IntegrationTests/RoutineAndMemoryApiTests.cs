using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Jarvis.Contracts;
using Xunit;

namespace Jarvis.Api.IntegrationTests;

public sealed class RoutineAndMemoryApiTests : IClassFixture<TestApplicationFactory>
{
    private readonly TestApplicationFactory _factory;

    public RoutineAndMemoryApiTests(TestApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task RoutineCrudRunNowAndMemorySearchEndpointsWork()
    {
        using var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _factory.Token);

        var createResp = await client.PostAsJsonAsync("/api/v1/routines", new UpsertScheduledRoutineRequest(
            Name: "Morning Briefing",
            ActionKind: "dailyBriefing",
            ScheduleKind: "daily",
            HourOfDay: 9,
            MinuteOfHour: 0));
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        var created = (await createResp.Content.ReadFromJsonAsync<ScheduledRoutineResponse>())!;
        Assert.Equal("Morning Briefing", created.Name);

        var listResp = await client.GetFromJsonAsync<ScheduledRoutineListResponse>("/api/v1/routines");
        Assert.NotNull(listResp);
        Assert.Contains(listResp.Items, r => r.Id == created.Id);

        var runNowResp = await client.PostAsync($"/api/v1/routines/{created.Id}/run-now", null);
        Assert.Equal(HttpStatusCode.OK, runNowResp.StatusCode);
        var runNow = (await runNowResp.Content.ReadFromJsonAsync<RunRoutineResponse>())!;
        Assert.True(runNow.Succeeded);
        Assert.Contains("今日简报", runNow.Summary);

        var runDueResp = await client.PostAsync("/api/v1/routines/run-due", null);
        Assert.Equal(HttpStatusCode.OK, runDueResp.StatusCode);

        var deleteResp = await client.DeleteAsync($"/api/v1/routines/{created.Id}");
        Assert.Equal(HttpStatusCode.NoContent, deleteResp.StatusCode);

        // Memory list endpoint works
        var memList = await client.GetFromJsonAsync<MemoryFactListResponse>("/api/v1/memory-facts");
        Assert.NotNull(memList);
    }
}
