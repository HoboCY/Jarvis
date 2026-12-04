using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using Jarvis.Application.Email;
using Jarvis.Contracts;
using Jarvis.Infrastructure.Agent;
using Microsoft.Extensions.AI;
using Xunit;

namespace Jarvis.Api.IntegrationTests;

public sealed class TextAgentApiTests
{
    private static readonly string[] GmailPromoIds = ["gmail-promo-1"];
    private static readonly string[] ToggleMarkIds = ["outlook-msg-1"];

    [Fact]
    public async Task TextAgentTurnExecutesEmailTriageToolsThroughMafHarnessWithoutRealtimeSession()
    {
        var scriptedClient = new ScriptedToolChatClient(
        [
            new ChatResponse(new ChatMessage(ChatRole.Assistant,
            [
                new FunctionCallContent("call-1", "list_email_accounts", new Dictionary<string, object?>())
            ])),
            new ChatResponse(new ChatMessage(ChatRole.Assistant,
            [
                new FunctionCallContent("call-2", "list_emails", new Dictionary<string, object?>
                {
                    ["provider"] = null,
                    ["unreadOnly"] = true,
                    ["maxResults"] = 10
                })
            ])),
            new ChatResponse(new ChatMessage(ChatRole.Assistant,
            [
                new FunctionCallContent("call-3", "propose_email_action", new Dictionary<string, object?>
                {
                    ["provider"] = "gmail",
                    ["actionType"] = "archive",
                    ["messageIds"] = GmailPromoIds,
                    ["reason"] = "营销推广邮件，建议归档"
                })
            ])),
            new ChatResponse(new ChatMessage(
                ChatRole.Assistant,
                "已为你整理 Outlook 与 Gmail 未读邮件：1 封紧急待办（项目上线确认），1 封推广邮件已生成归档建议等待确认。"))
        ]);

        using var factory = new TestApplicationFactory(
            databasePath: null,
            deleteDatabaseOnDispose: true,
            outboxPublisher: null,
            textAgentChatClientFactory: new StaticChatClientFactory(scriptedClient),
            emailProviders:
            [
                new FakeEmailProvider(
                    EmailProviderKind.Outlook,
                    "work@contoso.com",
                    [
                        new EmailMessageSummary(
                            EmailProviderKind.Outlook,
                            "outlook-urgent-1",
                            "thread-1",
                            "请今天 18:00 前确认上线清单",
                            "PM <pm@contoso.com>",
                            "2026-12-02T01:00:00Z",
                            false,
                            ["Important"],
                            "请确认版本发布窗口与回滚预案。")
                    ]),
                new FakeEmailProvider(
                    EmailProviderKind.Gmail,
                    "me@gmail.com",
                    [
                        new EmailMessageSummary(
                            EmailProviderKind.Gmail,
                            "gmail-promo-1",
                            "thread-2",
                            "年末折扣周最后一天",
                            "Promo <news@shop.example>",
                            "2026-12-02T00:30:00Z",
                            false,
                            ["UNREAD", "CATEGORY_PROMOTIONS"],
                            "全场满减优惠。")
                    ])
            ]);
        using var client = CreateAuthorizedClient(factory);
        var conversation = await CreateConversationAsync(client, "邮件整理测试");

        var request = new TextAgentTurnRequest(
            ClientRequestId: "turn-client-1",
            Text: "帮我整理一下今天 Outlook 和 Gmail 的未读邮件");
        using var message = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/conversations/{conversation.Id}/turns/text")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Add("Idempotency-Key", "text-turn-email-1");

        using var response = await client.SendAsync(message);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var turn = await response.Content.ReadFromJsonAsync<TextAgentTurnResponse>();
        Assert.NotNull(turn);
        Assert.Equal(conversation.Id, turn.ConversationId);
        Assert.Equal(1, turn.UserMessageSequence);
        Assert.Equal(2, turn.AssistantMessageSequence);
        Assert.Contains("Outlook 与 Gmail", turn.AssistantText);
        Assert.Equal(3, turn.Actions.Count);
        Assert.Equal("list_email_accounts", turn.Actions[0].Type);
        Assert.Equal("list_emails", turn.Actions[1].Type);
        Assert.Equal("propose_email_action", turn.Actions[2].Type);
        Assert.All(turn.Actions, action => Assert.True(action.Succeeded));
        Assert.Equal(4, scriptedClient.CallCount);

        // Idempotency replay returns the exact persisted response without calling the model again.
        using var replayMessage = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/conversations/{conversation.Id}/turns/text")
        {
            Content = JsonContent.Create(request)
        };
        replayMessage.Headers.Add("Idempotency-Key", "text-turn-email-1");
        using var replayResponse = await client.SendAsync(replayMessage);
        Assert.Equal(HttpStatusCode.OK, replayResponse.StatusCode);
        var replayed = await replayResponse.Content.ReadFromJsonAsync<TextAgentTurnResponse>();
        Assert.Equal(turn.AssistantMessageId, replayed!.AssistantMessageId);
        Assert.Equal(4, scriptedClient.CallCount);

        // Same key with a different payload returns 409 Conflict.
        using var conflictMessage = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/conversations/{conversation.Id}/turns/text")
        {
            Content = JsonContent.Create(request with { Text = "换一个不同的内容" })
        };
        conflictMessage.Headers.Add("Idempotency-Key", "text-turn-email-1");
        using var conflictResponse = await client.SendAsync(conflictMessage);
        Assert.Equal(HttpStatusCode.Conflict, conflictResponse.StatusCode);

        // Messages persist cleanly without any RealtimeSessionId.
        var reloaded = await client.GetFromJsonAsync<ConversationResponse>($"/api/v1/conversations/{conversation.Id}");
        Assert.NotNull(reloaded);
        Assert.Equal(2, reloaded.MessageCount);
        Assert.All(reloaded.Messages, item => Assert.Null(item.RealtimeSessionId));
    }

    [Fact]
    public async Task ExplicitTaskCommandDelegatesToCloudOrLocalWorkerAndListsConversations()
    {
        var scriptedClient = new ScriptedToolChatClient([]);
        using var factory = new TestApplicationFactory(
            databasePath: null,
            deleteDatabaseOnDispose: true,
            outboxPublisher: null,
            textAgentChatClientFactory: new StaticChatClientFactory(scriptedClient));
        using var client = CreateAuthorizedClient(factory);
        var conversation = await CreateConversationAsync(client, "任务直派");

        // Without AllowedRoots -> cloud Responses task.
        using var cloudRequest = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/conversations/{conversation.Id}/turns/text")
        {
            Content = JsonContent.Create(new TextAgentTurnRequest(
                ClientRequestId: "explicit-cloud-1",
                Text: "/task 汇总本周项目风险邮件"))
        };
        cloudRequest.Headers.Add("Idempotency-Key", "explicit-cloud-key-1");
        using var cloudResponse = await client.SendAsync(cloudRequest);
        Assert.Equal(HttpStatusCode.OK, cloudResponse.StatusCode);
        var cloudTurn = await cloudResponse.Content.ReadFromJsonAsync<TextAgentTurnResponse>();
        Assert.NotNull(cloudTurn);
        Assert.Single(cloudTurn.Actions);
        Assert.True(cloudTurn.Actions[0].Succeeded);
        Assert.NotNull(cloudTurn.Actions[0].TaskId);
        Assert.Equal("worker=Responses", cloudTurn.Actions[0].Detail);
        Assert.Equal(0, scriptedClient.CallCount);

        // With AllowedRoots -> local Codex task with bounded capability envelope.
        var tempWorkspace = Directory.CreateTempSubdirectory("jarvis-text-agent-root-");
        try
        {
            using var localRequest = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/conversations/{conversation.Id}/turns/text")
            {
                Content = JsonContent.Create(new TextAgentTurnRequest(
                    ClientRequestId: "explicit-local-1",
                    Text: "/task 分析目录里导出的邮件并生成分类清单",
                    AllowedRoots: [tempWorkspace.FullName],
                    AllowWriteFiles: false,
                    AllowRunCommands: false))
            };
            localRequest.Headers.Add("Idempotency-Key", "explicit-local-key-1");
            using var localResponse = await client.SendAsync(localRequest);
            Assert.Equal(HttpStatusCode.OK, localResponse.StatusCode);
            var localTurn = await localResponse.Content.ReadFromJsonAsync<TextAgentTurnResponse>();
            Assert.NotNull(localTurn);
            Assert.Single(localTurn.Actions);
            Assert.True(localTurn.Actions[0].Succeeded);
            Assert.Equal("worker=Codex", localTurn.Actions[0].Detail);
        }
        finally
        {
            tempWorkspace.Delete(recursive: true);
        }

        // ListConversations returns the created conversation with accurate message count.
        var list = await client.GetFromJsonAsync<ConversationListResponse>("/api/v1/conversations?limit=10");
        Assert.NotNull(list);
        Assert.Contains(list.Items, item => item.Id == conversation.Id && item.MessageCount == 4);
    }

    [Fact]
    public async Task MafHarnessEnforcesPerTurnToolBudgetOnRunawayToolCalls()
    {
        var responses = new List<ChatResponse>();
        for (var i = 0; i < JarvisAgentHarness.MaxToolCallsPerTurn + 2; i++)
        {
            responses.Add(new ChatResponse(new ChatMessage(ChatRole.Assistant,
            [
                new FunctionCallContent($"loop-{i}", "list_email_accounts", new Dictionary<string, object?>())
            ])));
        }
        responses.Add(new ChatResponse(new ChatMessage(ChatRole.Assistant, "已达到工具调用上限，现总结结果。")));

        var scriptedClient = new ScriptedToolChatClient(responses);
        using var factory = new TestApplicationFactory(
            databasePath: null,
            deleteDatabaseOnDispose: true,
            outboxPublisher: null,
            textAgentChatClientFactory: new StaticChatClientFactory(scriptedClient));
        using var client = CreateAuthorizedClient(factory);
        var conversation = await CreateConversationAsync(client, "预算防护");

        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/conversations/{conversation.Id}/turns/text")
        {
            Content = JsonContent.Create(new TextAgentTurnRequest("budget-1", "反复检查邮箱"))
        };
        request.Headers.Add("Idempotency-Key", "budget-key-1");
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var turn = await response.Content.ReadFromJsonAsync<TextAgentTurnResponse>();
        Assert.NotNull(turn);
        Assert.Contains(turn.Actions, action => !action.Succeeded && (action.Detail?.Contains("Tool budget exceeded", StringComparison.Ordinal) ?? false));
    }

    [Fact]
    public async Task ListEmailsToolReturnsAccountsAndFiltersPromotionsByDefault()
    {
        string? capturedToolPayload = null;
        var scriptedClient = new InspectingToolChatClient(
            [
                new ChatResponse(new ChatMessage(ChatRole.Assistant,
                [
                    new FunctionCallContent("call-list", "list_emails", new Dictionary<string, object?>
                    {
                        ["provider"] = null,
                        ["unreadOnly"] = true,
                        ["maxResults"] = 10
                    })
                ])),
                new ChatResponse(new ChatMessage(
                    ChatRole.Assistant,
                    "### 🔴 最紧急（需立即处理）\n- **上线确认** · Outlook · 今天 18:00 截止"))
            ],
            messages =>
            {
                foreach (var message in messages)
                {
                    foreach (var content in message.Contents.OfType<FunctionResultContent>())
                    {
                        capturedToolPayload = content.Result?.ToString();
                    }
                }
            });

        var outlookProvider = new FakeEmailProvider(
            EmailProviderKind.Outlook,
            "work@contoso.com",
            [
                new EmailMessageSummary(
                    EmailProviderKind.Outlook,
                    "outlook-urgent-1",
                    "thread-1",
                    "上线确认",
                    "PM <pm@contoso.com>",
                    "2026-12-03T01:00:00Z",
                    false,
                    ["Important"],
                    "请今天 18:00 前确认")
            ]);
        var gmailProvider = new FakeEmailProvider(
            EmailProviderKind.Gmail,
            "me@gmail.com",
            [
                new EmailMessageSummary(
                    EmailProviderKind.Gmail,
                    "gmail-promo-1",
                    "thread-2",
                    "年末大促",
                    "Shop <promo@shop.example>",
                    "2026-12-03T00:30:00Z",
                    false,
                    ["UNREAD", "CATEGORY_PROMOTIONS"],
                    "全场五折")
            ]);

        using var factory = new TestApplicationFactory(
            databasePath: null,
            deleteDatabaseOnDispose: true,
            outboxPublisher: null,
            textAgentChatClientFactory: new StaticChatClientFactory(scriptedClient),
            emailProviders: [outlookProvider, gmailProvider]);
        using var client = CreateAuthorizedClient(factory);
        var conversation = await CreateConversationAsync(client, "默认过滤促销");

        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/conversations/{conversation.Id}/turns/text")
        {
            Content = JsonContent.Create(new TextAgentTurnRequest("promo-filter-1", "帮我整理未读邮件"))
        };
        request.Headers.Add("Idempotency-Key", "promo-filter-key-1");

        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var turn = await response.Content.ReadFromJsonAsync<TextAgentTurnResponse>();
        Assert.NotNull(turn);
        Assert.Single(turn.Actions);
        Assert.Equal("list_emails", turn.Actions[0].Type);
        Assert.Contains("filteredPromos=1", turn.Actions[0].Detail, StringComparison.Ordinal);

        Assert.NotNull(capturedToolPayload);
        Assert.Contains("\"accounts\":", capturedToolPayload, StringComparison.Ordinal);
        Assert.Contains("work@contoso.com", capturedToolPayload, StringComparison.Ordinal);
        Assert.Contains("me@gmail.com", capturedToolPayload, StringComparison.Ordinal);
        Assert.Contains("\"filteredPromotionsCount\":1", capturedToolPayload, StringComparison.Ordinal);
        Assert.Contains("\"markedReadCount\":1", capturedToolPayload, StringComparison.Ordinal);
        Assert.DoesNotContain("gmail-promo-1", capturedToolPayload, StringComparison.Ordinal);
        Assert.Equal(["outlook-urgent-1"], outlookProvider.MarkedReadIds.ToArray());
        Assert.Empty(gmailProvider.MarkedReadIds);
    }

    [Fact]
    public async Task ListEmailsToolRespectsAutoMarkReadToggleAndPerCallOverride()
    {
        var outlookProvider = new FakeEmailProvider(
            EmailProviderKind.Outlook,
            "work@contoso.com",
            [
                new EmailMessageSummary(
                    EmailProviderKind.Outlook,
                    "outlook-msg-1",
                    "thread-1",
                    "周报提醒",
                    "PM <pm@contoso.com>",
                    "2026-12-03T01:00:00Z",
                    false,
                    [],
                    "请查收本周进展")
            ]);

        var scriptedClient = new ScriptedToolChatClient(
        [
            new ChatResponse(new ChatMessage(ChatRole.Assistant,
            [
                new FunctionCallContent("call-list-default", "list_emails", new Dictionary<string, object?>
                {
                    ["provider"] = "outlook",
                    ["unreadOnly"] = true
                })
            ])),
            new ChatResponse(new ChatMessage(ChatRole.Assistant, "已列出未读邮件（未自动标已读）。")),
            new ChatResponse(new ChatMessage(ChatRole.Assistant,
            [
                new FunctionCallContent("call-mark-explicit", "mark_emails_read", new Dictionary<string, object?>
                {
                    ["provider"] = "outlook",
                    ["messageIds"] = ToggleMarkIds
                })
            ])),
            new ChatResponse(new ChatMessage(ChatRole.Assistant, "已手动标为已读。"))
        ]);

        using var factory = new TestApplicationFactory(
            databasePath: null,
            deleteDatabaseOnDispose: true,
            outboxPublisher: null,
            textAgentChatClientFactory: new StaticChatClientFactory(scriptedClient),
            emailProviders: [outlookProvider]);
        using var client = CreateAuthorizedClient(factory);

        // Disable AutoMarkReadOnList via API.
        var updateResponse = await client.PutAsJsonAsync("/api/v1/email/monitor", new UpdateEmailMonitorRequest(
            Enabled: true,
            IntervalMinutes: 10,
            MaxEmailsPerCheck: 15,
            UseAiClassification: true,
            AutoMarkReadOnList: false));
        Assert.Equal(HttpStatusCode.OK, updateResponse.StatusCode);
        var updated = await updateResponse.Content.ReadFromJsonAsync<EmailMonitorSettingsResponse>();
        Assert.False(updated!.AutoMarkReadOnList);

        var conversation = await CreateConversationAsync(client, "自动已读开关测试");

        using var firstTurnRequest = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/conversations/{conversation.Id}/turns/text")
        {
            Content = JsonContent.Create(new TextAgentTurnRequest("toggle-turn-1", "列出未读邮件"))
        };
        firstTurnRequest.Headers.Add("Idempotency-Key", "toggle-turn-key-1");
        using var firstTurnResponse = await client.SendAsync(firstTurnRequest);
        Assert.Equal(HttpStatusCode.OK, firstTurnResponse.StatusCode);
        Assert.Empty(outlookProvider.MarkedReadIds);

        using var secondTurnRequest = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/conversations/{conversation.Id}/turns/text")
        {
            Content = JsonContent.Create(new TextAgentTurnRequest("toggle-turn-2", "把刚才那封标为已读"))
        };
        secondTurnRequest.Headers.Add("Idempotency-Key", "toggle-turn-key-2");
        using var secondTurnResponse = await client.SendAsync(secondTurnRequest);
        Assert.Equal(HttpStatusCode.OK, secondTurnResponse.StatusCode);
        var secondTurn = await secondTurnResponse.Content.ReadFromJsonAsync<TextAgentTurnResponse>();
        Assert.Equal("mark_emails_read", Assert.Single(secondTurn!.Actions).Type);
        Assert.Equal(["outlook-msg-1"], outlookProvider.MarkedReadIds.ToArray());
    }

    private static HttpClient CreateAuthorizedClient(TestApplicationFactory factory)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", factory.Token);
        return client;
    }

    private static async Task<ConversationResponse> CreateConversationAsync(HttpClient client, string title)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/conversations")
        {
            Content = JsonContent.Create(new CreateConversationRequest(title))
        };
        request.Headers.Add("Idempotency-Key", $"create-conv-{Guid.NewGuid():N}");
        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ConversationResponse>())!;
    }

    private sealed class StaticChatClientFactory(IChatClient client) : ITextAgentChatClientFactory
    {
        public IChatClient CreateChatClient() => client;
    }

    private sealed class ScriptedToolChatClient(IReadOnlyList<ChatResponse> responses) : IChatClient
    {
        private int index;

        public int CallCount => index;

        public ChatClientMetadata Metadata { get; } = new("scripted-test");

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            var current = Interlocked.Increment(ref index) - 1;
            var reply = current < responses.Count
                ? responses[current]
                : new ChatResponse(new ChatMessage(ChatRole.Assistant, "fallback reply"));
            return Task.FromResult(reply);
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var response = await GetResponseAsync(messages, options, cancellationToken);
            yield return new ChatResponseUpdate(ChatRole.Assistant, response.Text);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) =>
            serviceType == typeof(ChatClientMetadata) ? Metadata : null;

        public void Dispose()
        {
        }
    }

    private sealed class FakeEmailProvider(
        EmailProviderKind provider,
        string address,
        IReadOnlyList<EmailMessageSummary> messages) : IEmailProviderClient
    {
        public List<string> MarkedReadIds { get; } = [];

        public EmailProviderKind Provider => provider;

        public Task<EmailAccountStatus> GetStatusAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult(new EmailAccountStatus(provider, $"{provider}-test", Configured: true, DisplayAddress: address));

        public Task<IReadOnlyList<EmailMessageSummary>> ListMessagesAsync(
            Guid userId,
            EmailSearchQuery query,
            CancellationToken cancellationToken) => Task.FromResult(messages);

        public Task<EmailMessageDetail?> GetMessageAsync(Guid userId, string messageId, CancellationToken cancellationToken) =>
            Task.FromResult<EmailMessageDetail?>(null);

        public Task<EmailMarkReadResult> MarkMessagesReadAsync(
            Guid userId,
            IReadOnlyList<string> messageIds,
            CancellationToken cancellationToken)
        {
            MarkedReadIds.AddRange(messageIds);
            return Task.FromResult(new EmailMarkReadResult(provider, messageIds.Count, messageIds.Count, Array.Empty<string>()));
        }
    }

    private sealed class InspectingToolChatClient(
        IReadOnlyList<ChatResponse> responses,
        Action<IEnumerable<ChatMessage>> inspectMessages) : IChatClient
    {
        private int index;

        public ChatClientMetadata Metadata { get; } = new("inspecting-test");

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            inspectMessages(messages);
            var current = Interlocked.Increment(ref index) - 1;
            var reply = current < responses.Count
                ? responses[current]
                : new ChatResponse(new ChatMessage(ChatRole.Assistant, "fallback reply"));
            return Task.FromResult(reply);
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var response = await GetResponseAsync(messages, options, cancellationToken);
            yield return new ChatResponseUpdate(ChatRole.Assistant, response.Text);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) =>
            serviceType == typeof(ChatClientMetadata) ? Metadata : null;

        public void Dispose()
        {
        }
    }
}
