using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using Jarvis.Contracts;
using Jarvis.Infrastructure.Agent;
using Jarvis.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jarvis.Api.IntegrationTests;

public sealed class ReminderApiTests
{
    [Fact]
    public async Task ReminderLifecycleEmitsCadenceNotificationsAndStopsOnComplete()
    {
        var start = new DateTimeOffset(2030, 1, 5, 9, 0, 0, TimeSpan.FromHours(8));
        var clock = new MutableTimeProvider(start);
        using var factory = new TestApplicationFactory(
            databasePath: null,
            deleteDatabaseOnDispose: true,
            outboxPublisher: null,
            timeProvider: clock);
        using var client = CreateAuthorizedClient(factory);

        // 5 days ahead: quiet initially.
        var upsertResponse = await client.PostAsJsonAsync("/api/v1/reminders", new UpsertReminderRequest(
            Title: "DMIT 续费 $11.90",
            Detail: "账单 #12677694",
            DueAt: "2030-01-10",
            SourceKind: "email",
            SourceRef: "dmit:12677694"));
        Assert.Equal(HttpStatusCode.OK, upsertResponse.StatusCode);
        var upserted = (await upsertResponse.Content.ReadFromJsonAsync<UpsertReminderResponse>())!;
        Assert.True(upserted.Created);
        var reminderId = upserted.Reminder.Id;

        var day5Run = await RunDueAsync(client);
        Assert.Equal(0, day5Run.NotificationsCreated);

        // Advance to 2.5 days before due -> ThreeDaysBefore notification fires once.
        clock.Set(new DateTimeOffset(2030, 1, 7, 21, 0, 0, TimeSpan.FromHours(8)));
        var day3Run = await RunDueAsync(client);
        Assert.Equal(1, day3Run.NotificationsCreated);
        Assert.Equal(0, (await RunDueAsync(client)).NotificationsCreated);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<JarvisDbContext>();
            var notification = await db.Notifications.SingleAsync(n => n.Type == "reminder.due");
            Assert.Contains("3天内到期", notification.Title, StringComparison.Ordinal);
            Assert.Contains("acknowledge", notification.ActionsJson, StringComparison.Ordinal);
            Assert.Contains(
                await db.OutboxMessages.ToListAsync(),
                o => o.EventType == "notification.created"
                     && o.PayloadJson.Contains(notification.Id.ToString("D"), StringComparison.OrdinalIgnoreCase));
        }

        // Advance to 12h before due -> OneDayBefore notification fires once.
        clock.Set(new DateTimeOffset(2030, 1, 9, 21, 0, 0, TimeSpan.FromHours(8)));
        var day1Run = await RunDueAsync(client);
        Assert.Equal(1, day1Run.NotificationsCreated);

        // User completes the reminder -> DueDay must not fire and re-upsert must not resurrect.
        var completeResponse = await client.PostAsync($"/api/v1/reminders/{reminderId}/complete", null);
        Assert.Equal(HttpStatusCode.OK, completeResponse.StatusCode);
        var completed = (await completeResponse.Content.ReadFromJsonAsync<ReminderItemResponse>())!;
        Assert.Equal("completed", completed.Status);

        clock.Set(new DateTimeOffset(2030, 1, 10, 9, 0, 0, TimeSpan.FromHours(8)));
        Assert.Equal(0, (await RunDueAsync(client)).NotificationsCreated);

        var reUpsert = await (await client.PostAsJsonAsync("/api/v1/reminders", new UpsertReminderRequest(
            Title: "DMIT 续费 $11.90",
            DueAt: "2030-01-10",
            SourceKind: "email",
            SourceRef: "dmit:12677694"))).Content.ReadFromJsonAsync<UpsertReminderResponse>();
        Assert.False(reUpsert!.Created);
        Assert.True(reUpsert.AlreadyResolved);
        Assert.Equal("completed", reUpsert.Reminder.Status);

        var activeList = await client.GetFromJsonAsync<ReminderListResponse>("/api/v1/reminders");
        Assert.Empty(activeList!.Items);
        var allList = await client.GetFromJsonAsync<ReminderListResponse>("/api/v1/reminders?includeCompleted=true");
        Assert.Single(allList!.Items);
    }

    [Fact]
    public async Task AgentTurnCanCreateListAndCompleteReminderViaPluginTools()
    {
        var chat = new ScriptedChatClient([
            new ChatResponse(new ChatMessage(ChatRole.Assistant, [
                new FunctionCallContent("r-1", "upsert_reminder", new Dictionary<string, object?>
                {
                    ["title"] = "招行信用卡还款",
                    ["dueAt"] = "2030-01-20",
                    ["sourceKind"] = "email",
                    ["sourceRef"] = "cmb:2030-01"
                })])),
            new ChatResponse(new ChatMessage(ChatRole.Assistant, "已帮你记下 1 月 20 日招行还款提醒。")),
            new ChatResponse(new ChatMessage(ChatRole.Assistant, [
                new FunctionCallContent("r-2", "list_reminders", new Dictionary<string, object?>())])),
            new ChatResponse(new ChatMessage(ChatRole.Assistant, "当前有 1 条待办：招行信用卡还款。"))
        ]);

        using var factory = new TestApplicationFactory(
            databasePath: null,
            deleteDatabaseOnDispose: true,
            outboxPublisher: null,
            textAgentChatClientFactory: new StaticChatClientFactory(chat));
        using var client = CreateAuthorizedClient(factory);

        using var convReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/conversations")
        {
            Content = JsonContent.Create(new CreateConversationRequest("待办测试"))
        };
        convReq.Headers.Add("Idempotency-Key", "idem-conv-r");
        var convResponse = await client.SendAsync(convReq);
        convResponse.EnsureSuccessStatusCode();
        var conv = (await convResponse.Content.ReadFromJsonAsync<ConversationResponse>())!;

        using var req1 = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/conversations/{conv.Id}/turns/text")
        {
            Content = JsonContent.Create(new TextAgentTurnRequest("req-r1", "帮我记一下20号招行还款"))
        };
        req1.Headers.Add("Idempotency-Key", "idem-r1");
        var turn1 = await (await client.SendAsync(req1)).Content.ReadFromJsonAsync<TextAgentTurnResponse>();
        Assert.Contains(turn1!.Actions, a => a is { Type: "upsert_reminder", Succeeded: true });

        using var req2 = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/conversations/{conv.Id}/turns/text")
        {
            Content = JsonContent.Create(new TextAgentTurnRequest("req-r2", "我还有什么提醒"))
        };
        req2.Headers.Add("Idempotency-Key", "idem-r2");
        var turn2 = await (await client.SendAsync(req2)).Content.ReadFromJsonAsync<TextAgentTurnResponse>();
        Assert.Contains(turn2!.Actions, a => a is { Type: "list_reminders", Succeeded: true });

        var list = await client.GetFromJsonAsync<ReminderListResponse>("/api/v1/reminders");
        Assert.Single(list!.Items);
        Assert.Equal("招行信用卡还款", list.Items[0].Title);
    }

    private static HttpClient CreateAuthorizedClient(TestApplicationFactory factory)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", factory.Token);
        return client;
    }

    private static async Task<RunDueRemindersResponse> RunDueAsync(HttpClient client)
    {
        var response = await client.PostAsync("/api/v1/reminders/run-due", null);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<RunDueRemindersResponse>())!;
    }

    private sealed class MutableTimeProvider(DateTimeOffset initial) : TimeProvider
    {
        private DateTimeOffset _now = initial;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Set(DateTimeOffset value) => _now = value;
    }

    private sealed class StaticChatClientFactory(IChatClient chatClient) : ITextAgentChatClientFactory
    {
        public IChatClient CreateChatClient() => chatClient;
    }

    private sealed class ScriptedChatClient(IEnumerable<ChatResponse> responses) : IChatClient
    {
        private readonly Queue<ChatResponse> _queue = new(responses);

        public static ChatClientMetadata Metadata => new("test");

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            if (_queue.Count == 0)
            {
                throw new InvalidOperationException("No scripted chat responses remaining.");
            }

            return Task.FromResult(_queue.Dequeue());
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var response = await GetResponseAsync(messages, options, cancellationToken);
            foreach (var message in response.Messages)
            {
                yield return new ChatResponseUpdate(message.Role, message.Contents);
            }
        }
    }
}
