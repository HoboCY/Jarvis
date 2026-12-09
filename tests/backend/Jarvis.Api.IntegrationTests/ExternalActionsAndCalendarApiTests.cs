using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Jarvis.Application.Actions;
using Jarvis.Contracts;
using Jarvis.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jarvis.Api.IntegrationTests;

public sealed class ExternalActionsAndCalendarApiTests : IClassFixture<TestApplicationFactory>
{
    private static readonly string[] SingleMessageIds = ["m1"];
    private readonly TestApplicationFactory _factory;

    public ExternalActionsAndCalendarApiTests(TestApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ExternalActionListApproveRejectAndCalendarEventsEndpointsWork()
    {
        Guid userId;
        Guid approveId;
        Guid rejectId;

        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<JarvisDbContext>();
            var user = await db.Users.FirstAsync();
            userId = user.Id;
            var actionService = scope.ServiceProvider.GetRequiredService<ExternalActionService>();

            var a1 = await actionService.CreateProposalAsync(
                userId,
                null,
                "email.archive",
                "outlook",
                "Archive 1 message",
                JsonSerializer.Serialize(new { provider = 0, actionType = "archive", messageIds = SingleMessageIds }),
                "turn-1",
                CancellationToken.None);
            var a2 = await actionService.CreateProposalAsync(
                userId,
                null,
                "calendar.create_event",
                "gmail",
                "Create event",
                "{}",
                "turn-1",
                CancellationToken.None);
            approveId = a1.Id;
            rejectId = a2.Id;
        }

        using var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _factory.Token);

        var list = await client.GetFromJsonAsync<ExternalActionListResponse>("/api/v1/actions?status=pending");
        Assert.NotNull(list);
        Assert.Contains(list.Items, i => i.Id == approveId);
        Assert.Contains(list.Items, i => i.Id == rejectId);

        // Approve a1 (Outlook is not connected in test factory, so execution completes as failed cleanly).
        var approveResp = await client.PostAsync($"/api/v1/actions/{approveId}/approve", null);
        Assert.Equal(HttpStatusCode.OK, approveResp.StatusCode);
        var approved = (await approveResp.Content.ReadFromJsonAsync<ExternalActionResponse>())!;
        Assert.Equal("failed", approved.Status);

        // Second approve returns Conflict because it's no longer pending.
        var secondApprove = await client.PostAsync($"/api/v1/actions/{approveId}/approve", null);
        Assert.Equal(HttpStatusCode.Conflict, secondApprove.StatusCode);

        // Reject a2.
        var rejectResp = await client.PostAsync($"/api/v1/actions/{rejectId}/reject", null);
        Assert.Equal(HttpStatusCode.OK, rejectResp.StatusCode);
        var rejected = (await rejectResp.Content.ReadFromJsonAsync<ExternalActionResponse>())!;
        Assert.Equal("rejected", rejected.Status);

        // Calendar endpoint returns 200.
        var calResp = await client.GetFromJsonAsync<CalendarEventListResponse>("/api/v1/calendar/events");
        Assert.NotNull(calResp);
    }
}
