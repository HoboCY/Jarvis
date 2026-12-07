using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Jarvis.Application.Email;
using Jarvis.Contracts;
using Jarvis.Infrastructure.Agent;
using Jarvis.Domain.Conversations;
using Jarvis.Infrastructure.Data;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.AI;
using Xunit;

namespace Jarvis.Api.IntegrationTests;

public sealed class TextAgentApiTests
{
    private static readonly string[] GmailPromoIds = ["gmail-promo-1"];
    private static readonly string[] ToggleMarkIds = ["outlook-msg-1"];

    [Fact]
    public async Task VoiceAcceptsBeforeEmailFinishesAndConcurrentReplaysExecuteOnlyOnce()
    {
        const string final = "没有新的未读邮件。";
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gmail = new FakeEmailProvider(EmailProviderKind.Gmail, "test@example.com", [], release.Task);
        var chat = new ScriptedToolChatClient([
            new ChatResponse(new ChatMessage(ChatRole.Assistant, [
                new FunctionCallContent("mail-1", "list_emails", new Dictionary<string, object?>())])),
            new ChatResponse(new ChatMessage(ChatRole.Assistant, final))
        ]);
        using var factory = new TestApplicationFactory(null, true, null,
            textAgentChatClientFactory: new StaticChatClientFactory(chat), emailProviders: [gmail]);
        using var client = CreateAuthorizedClient(factory);
        var conversation = await CreateConversationAsync(client, "语音查邮件");
        var sessionId = await CreateVoiceSessionAsync(factory, conversation.Id);
        var path = $"/api/v1/conversations/{conversation.Id}/turns/voice";
        var request = new VoiceAgentTurnRequest(sessionId, new("audio-item", "帮我看下有没有新邮件"));
        try
        {
            using var foreign = await client.PostAsJsonAsync(path, request with { RealtimeSessionId = Guid.NewGuid() });
            Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
            var attempts = await Task.WhenAll(client.PostAsJsonAsync(path, request), client.PostAsJsonAsync(path, request));
            using var first = attempts[0];
            using var second = attempts[1];
            Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
            Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
            var accepted = (await first.Content.ReadFromJsonAsync<VoiceAgentTurnResponse>())!;
            var duplicate = (await second.Content.ReadFromJsonAsync<VoiceAgentTurnResponse>())!;
            Assert.Equal(accepted.TurnId, duplicate.TurnId);
            Assert.Equal("accepted", accepted.Status);
            Assert.Equal("accepted", duplicate.Status);
            Assert.True(accepted.Acknowledgement is null or "好的，我帮你查一下邮件。");
            Assert.Null(accepted.AssistantText);
            Assert.Null(accepted.SpokenText);

            await gmail.ListEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            VoiceAgentTurnResponse? pending = null;
            using (var ackTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
            {
                do
                {
                    pending = await client.GetFromJsonAsync<VoiceAgentTurnResponse>(first.Headers.Location, ackTimeout.Token);
                    if (pending!.Acknowledgement is not null) break;
                    await Task.Delay(20, ackTimeout.Token);
                } while (true);
            }
            Assert.Equal("accepted", pending.Status);
            Assert.Equal("好的，我帮你查一下邮件。", pending.Acknowledgement);
            using var conflicting = await client.PostAsJsonAsync(path, request with { Turn = request.Turn with { Text = "另一条指令" } });
            Assert.Equal(HttpStatusCode.Conflict, conflicting.StatusCode);
            release.TrySetResult();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            VoiceAgentTurnResponse? result;
            do
            {
                await Task.Delay(20, timeout.Token);
                result = await client.GetFromJsonAsync<VoiceAgentTurnResponse>(first.Headers.Location, timeout.Token);
            } while (result!.Status == "accepted");
            Assert.Equal("completed", result.Status);
            Assert.Equal(final, result.AssistantText);
            Assert.Equal("任务已完成，结果已发到当前对话。", result.SpokenText);
            Assert.Equal("好的，我帮你查一下邮件。", result.Acknowledgement);
            using var replay = await client.PostAsJsonAsync(path, request);
            Assert.Equal(result, await replay.Content.ReadFromJsonAsync<VoiceAgentTurnResponse>());
            Assert.Equal(1, gmail.ListCalls);
            var saved = (await client.GetFromJsonAsync<ConversationResponse>($"/api/v1/conversations/{conversation.Id}"))!;
            Assert.Collection(saved.Messages,
                user => { Assert.Equal(MessageInputModalityValue.Voice, user.InputModality); Assert.Equal(request.Turn.Text, user.Text); },
                reply =>
                {
                    Assert.Equal(final, reply.Text);
                    Assert.Equal(MessageStatusValue.Completed, reply.Status);
                    Assert.Equal("好的，我帮你查一下邮件。", reply.VoiceAcknowledgement);
                });
        }
        finally
        {
            release.TrySetResult();
        }
    }

    [Fact]
    public async Task TypedFollowUpSeesThePersistedVoiceQuestionAndAnswer()
    {
        const string question = "帮我看看新邮件";
        const string answer = "有一封关于周五交付的邮件。";
        const string followUp = "刚才那封邮件说了什么？";
        var history = new List<ChatMessage>();
        var chat = new InspectingToolChatClient([
            new ChatResponse(new ChatMessage(ChatRole.Assistant, "TASK_RESULT\n" + answer)),
            new ChatResponse(new ChatMessage(ChatRole.Assistant, "关于周五交付。"))
        ], messages =>
        {
            if (messages.LastOrDefault()?.Text == followUp) history.AddRange(messages);
        });
        using var factory = new TestApplicationFactory(null, true, null, textAgentChatClientFactory: new StaticChatClientFactory(chat));
        using var client = CreateAuthorizedClient(factory);
        var conversation = await CreateConversationAsync(client, "语音后用键盘追问");
        var session = await CreateVoiceSessionAsync(factory, conversation.Id);
        var path = $"/api/v1/conversations/{conversation.Id}/turns";
        using var accepted = await client.PostAsJsonAsync($"{path}/voice", new VoiceAgentTurnRequest(session, new("voice", question)));
        var completed = await WaitForVoiceStatusAsync(client, accepted.Headers.Location!, "completed");

        using var next = new HttpRequestMessage(HttpMethod.Post, $"{path}/text")
        {
            Content = JsonContent.Create(new TextAgentTurnRequest("keyboard", followUp))
        };
        next.Headers.Add("Idempotency-Key", "follow-up");
        using var response = await client.SendAsync(next);
        response.EnsureSuccessStatusCode();
        Assert.Collection(history.Where(m => m.Role == ChatRole.User || m.Role == ChatRole.Assistant),
            previous => Assert.Equal(question, previous.Text),
            reply => Assert.Equal(answer, reply.Text),
            current => Assert.Equal(followUp, current.Text));
        Assert.DoesNotContain(history, m => m.Text == completed.Acknowledgement);
        Assert.DoesNotContain(history, m => m.Text == completed.SpokenText);
    }

    [Theory]
    [InlineData("TASK_RESULT", "请帮我拟一段邀请函", "诚邀各位同事周五参会。", "completed", "任务已完成，结果已发到当前对话。")]
    [InlineData("DIALOGUE", "你好", "你好，有什么可以帮你的？", "completed", "你好，有什么可以帮你的？")]
    [InlineData("NEEDS_INPUT", "帮我处理那份文件", "你指的是哪份文件？", "completed", "你指的是哪份文件？")]
    [InlineData("INCOMPLETE", "打开我的文件", "暂时无法打开该文件。", "failed", "任务未能完成，详情已发到当前对话。")]
    public async Task VoiceSeparatesWrittenDeliverablesFromConversation(string kind, string input, string answer, string status, string speech)
    {
        var chat = new ScriptedToolChatClient([new ChatResponse(new ChatMessage(ChatRole.Assistant, kind + "\n" + answer))]);
        using var factory = new TestApplicationFactory(null, true, null, textAgentChatClientFactory: new StaticChatClientFactory(chat));
        using var client = CreateAuthorizedClient(factory);
        var conversation = await CreateConversationAsync(client, "语音答复");
        var session = await CreateVoiceSessionAsync(factory, conversation.Id);
        using var accepted = await client.PostAsJsonAsync($"/api/v1/conversations/{conversation.Id}/turns/voice",
            new VoiceAgentTurnRequest(session, new("voice", input)));
        var receipt = await WaitForVoiceStatusAsync(client, accepted.Headers.Location!, status);
        Assert.Null(receipt.Acknowledgement);
        Assert.Equal(answer, receipt.AssistantText);
        Assert.Equal(speech, receipt.SpokenText);
    }

    [Fact]
    public async Task VoiceTaskResultUsesSpokenSummaryWithoutLeakingHeadersIntoConversation()
    {
        const string spokenSummary = "有两件要处理：DMIT 账单 10 号到期，招行账单 20 号还款。";
        const string writtenBody = "### 🔴 最紧急\n- DMIT 账单 10 号到期";
        var chat = new ScriptedToolChatClient([
            new ChatResponse(new ChatMessage(ChatRole.Assistant, $"TASK_RESULT\nSPOKEN: {spokenSummary}\n{writtenBody}"))
        ]);
        using var factory = new TestApplicationFactory(null, true, null, textAgentChatClientFactory: new StaticChatClientFactory(chat));
        using var client = CreateAuthorizedClient(factory);
        var conversation = await CreateConversationAsync(client, "语音邮件摘要");
        var session = await CreateVoiceSessionAsync(factory, conversation.Id);

        using var accepted = await client.PostAsJsonAsync($"/api/v1/conversations/{conversation.Id}/turns/voice",
            new VoiceAgentTurnRequest(session, new("voice-summary", "帮我看下邮件要处理什么")));
        var receipt = await WaitForVoiceStatusAsync(client, accepted.Headers.Location!, "completed");

        Assert.Equal(writtenBody, receipt.AssistantText);
        Assert.Equal(spokenSummary, receipt.SpokenText);

        var saved = (await client.GetFromJsonAsync<ConversationResponse>($"/api/v1/conversations/{conversation.Id}"))!;
        Assert.Equal(writtenBody, saved.Messages[^1].Text);
        Assert.DoesNotContain("TASK_RESULT", saved.Messages[^1].Text!, StringComparison.Ordinal);
        Assert.DoesNotContain("SPOKEN:", saved.Messages[^1].Text!, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("succeeded", "completed", "本周已完成三项任务。", "任务已完成，结果已发到当前对话。")]
    [InlineData("failed", "failed", "后台任务执行失败。文件无法打开。", "任务未能完成，详情已发到当前对话。")]
    [InlineData("cancelled", "failed", "后台任务已取消。", "任务已取消，详情已发到当前对话。")]
    public async Task DelegatedVoiceTurnReportsActualTerminalTaskResult(string outcome, string status, string detail, string speech)
    {
        using var factory = new TestApplicationFactory(null, true, null,
            textAgentChatClientFactory: new StaticChatClientFactory(new ScriptedToolChatClient([])));
        using var client = CreateAuthorizedClient(factory);
        var conversation = await CreateConversationAsync(client, "语音委派");
        var sessionId = await CreateVoiceSessionAsync(factory, conversation.Id);
        var request = new VoiceAgentTurnRequest(sessionId, new("voice-task", "/task 汇总本周任务"));
        using var accepted = await client.PostAsJsonAsync($"/api/v1/conversations/{conversation.Id}/turns/voice", request);
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        var location = accepted.Headers.Location!;
        var delegated = await WaitForVoiceStatusAsync(client, location, "delegated");
        Assert.Equal("好的，我帮你安排后台任务。", delegated.Acknowledgement);
        Assert.Contains("已为你创建后台任务", delegated.AssistantText, StringComparison.Ordinal);
        Assert.Null(delegated.SpokenText);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<JarvisDbContext>();
            var task = await db.Tasks.SingleAsync(t => t.ConversationId == conversation.Id);
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            task.Assign("test-worker", now + 60_000, now);
            task.Start(now);
            switch (outcome)
            {
                case "succeeded": task.MarkSucceeded("本周已完成三项任务。", now); break;
                case "failed": task.MarkFailed("file_unavailable", "文件无法打开。", now); break;
                case "cancelled": task.RequestCancellation(now); task.ConfirmCancellation(now); break;
            }
            await db.SaveChangesAsync();
        }
        var completed = await WaitForVoiceStatusAsync(client, location, status);
        Assert.Equal(detail, completed.AssistantText);
        Assert.Equal(speech, completed.SpokenText);
        var saved = (await client.GetFromJsonAsync<ConversationResponse>($"/api/v1/conversations/{conversation.Id}"))!;
        Assert.Equal(completed.AssistantText, saved.Messages[^1].Text);
        Assert.Equal(completed.Acknowledgement, saved.Messages[^1].VoiceAcknowledgement);
    }

    private static async Task<VoiceAgentTurnResponse> WaitForVoiceStatusAsync(HttpClient client, Uri location, string status)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (true)
        {
            var result = (await client.GetFromJsonAsync<VoiceAgentTurnResponse>(location, timeout.Token))!;
            if (result.Status == status) return result;
            await Task.Delay(50, timeout.Token);
        }
    }

    private static async Task<Guid> CreateVoiceSessionAsync(TestApplicationFactory factory, Guid conversationId)
    {
        var sessionId = Guid.CreateVersion7();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<JarvisDbContext>();
        var device = await db.Devices.FirstAsync();
        var session = RealtimeSession.Create(sessionId, conversationId, device.Id, "test", "test", 0, 1);
        session.MarkConnected("voice-" + sessionId, 1);
        db.RealtimeSessions.Add(session);
        await db.SaveChangesAsync();
        return sessionId;
    }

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

    [Fact]
    public async Task FailedTextTurnLeavesAFailedReplyAndIsNeverRerun()
    {
        var chat = new ThrowingChatClient();
        using var factory = new TestApplicationFactory(null, true, null, textAgentChatClientFactory: new StaticChatClientFactory(chat));
        using var client = CreateAuthorizedClient(factory);
        var conversation = await CreateConversationAsync(client, "文字失败");

        using var first = await PostTextTurnAsync(client, conversation.Id, "failing-key", new("failing-1", "帮我查邮件"));
        Assert.Equal(HttpStatusCode.BadGateway, first.StatusCode);
        var callsAfterFirst = chat.CallCount;
        Assert.True(callsAfterFirst > 0);

        using var retry = await PostTextTurnAsync(client, conversation.Id, "failing-key", new("failing-1", "帮我查邮件"));
        Assert.Equal(HttpStatusCode.BadGateway, retry.StatusCode);
        Assert.Equal(callsAfterFirst, chat.CallCount);

        var saved = (await client.GetFromJsonAsync<ConversationResponse>($"/api/v1/conversations/{conversation.Id}"))!;
        Assert.Collection(saved.Messages,
            user => Assert.Equal("帮我查邮件", user.Text),
            reply => Assert.Equal(MessageStatusValue.Failed, reply.Status));
    }

    [Fact]
    public async Task DelegatedTextTurnWritesTheTaskResultBackIntoTheConversation()
    {
        var chat = new ScriptedToolChatClient([new ChatResponse(new ChatMessage(ChatRole.Assistant, "好的。"))]);
        using var factory = new TestApplicationFactory(null, true, null, textAgentChatClientFactory: new StaticChatClientFactory(chat));
        using var client = CreateAuthorizedClient(factory);
        var conversation = await CreateConversationAsync(client, "文字委派");

        using var delegated = await PostTextTurnAsync(client, conversation.Id, "delegate-key", new("delegate-1", "/task 汇总本周任务"));
        var turn = (await delegated.Content.ReadFromJsonAsync<TextAgentTurnResponse>())!;
        Assert.Contains("已为你创建后台任务", turn.AssistantText, StringComparison.Ordinal);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<JarvisDbContext>();
            var task = await db.Tasks.SingleAsync(t => t.ConversationId == conversation.Id);
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            task.Assign("test-worker", now + 60_000, now);
            task.Start(now);
            task.MarkSucceeded("本周已完成三项任务。", now);
            await db.SaveChangesAsync();
        }

        // The next turn wakes the worker, which settles finished delegations before it runs anything new.
        using var next = await PostTextTurnAsync(client, conversation.Id, "next-key", new("next-1", "谢谢"));
        next.EnsureSuccessStatusCode();

        using var replay = await PostTextTurnAsync(client, conversation.Id, "delegate-key", new("delegate-1", "/task 汇总本周任务"));
        var settled = (await replay.Content.ReadFromJsonAsync<TextAgentTurnResponse>())!;
        Assert.Equal(turn.AssistantMessageId, settled.AssistantMessageId);
        Assert.Equal("本周已完成三项任务。", settled.AssistantText);
        var saved = (await client.GetFromJsonAsync<ConversationResponse>($"/api/v1/conversations/{conversation.Id}"))!;
        Assert.Equal(MessageStatusValue.Completed, saved.Messages[1].Status);
        Assert.Equal("本周已完成三项任务。", saved.Messages[1].Text);
    }

    [Fact]
    public async Task ReplyFragmentsReachTheClientWhileATurnRunsAndTheSavedReplyIsUnchanged()
    {
        const string typedReply = "周五上午十点交付。\n\n需要我起草回复吗？";
        const string spokenReply = "诚邀各位同事周五参会。";
        var chat = new ChunkedChatClient([" " + typedReply, "TASK_RESULT\r\n" + spokenReply]);
        using var factory = new TestApplicationFactory(null, true, null, textAgentChatClientFactory: new StaticChatClientFactory(chat));
        using var client = CreateAuthorizedClient(factory);
        var conversation = await CreateConversationAsync(client, "流式回复");
        var received = new ConcurrentQueue<JsonElement>();
        await using var hub = new HubConnectionBuilder()
            .WithUrl(new Uri(factory.Server.BaseAddress, "/hubs/client"), options =>
            {
                options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
                options.AccessTokenProvider = () => Task.FromResult<string?>(factory.Token);
            })
            .Build();
        hub.On<OutboxEventEnvelope>("message.assistant.delta", envelope => received.Enqueue((JsonElement)envelope.Payload));
        await hub.StartAsync();

        using var typed = await PostTextTurnAsync(client, conversation.Id, "stream-key", new("stream-1", "周五的交付是几点？"));
        var turn = (await typed.Content.ReadFromJsonAsync<TextAgentTurnResponse>())!;
        var typedFragments = await WaitForFragmentsAsync(received, turn.AssistantMessageId, typedReply);
        Assert.True(typedFragments.Count > 1);
        Assert.All(typedFragments, fragment =>
        {
            Assert.Equal(conversation.Id, fragment.GetProperty("conversationId").GetGuid());
            Assert.False(fragment.GetProperty("voiceTurn").GetBoolean());
        });
        Assert.Equal(typedReply, turn.AssistantText);

        var session = await CreateVoiceSessionAsync(factory, conversation.Id);
        using var accepted = await client.PostAsJsonAsync($"/api/v1/conversations/{conversation.Id}/turns/voice",
            new VoiceAgentTurnRequest(session, new("voice-stream", "请帮我拟一段邀请函")));
        var receipt = await WaitForVoiceStatusAsync(client, accepted.Headers.Location!, "completed");
        var spokenFragments = await WaitForFragmentsAsync(received, receipt.TurnId, spokenReply);
        Assert.All(spokenFragments, fragment => Assert.True(fragment.GetProperty("voiceTurn").GetBoolean()));
        Assert.DoesNotContain(received, fragment => fragment.GetProperty("text").GetString()!.Contains("TASK_RESULT", StringComparison.Ordinal));
        Assert.Equal(spokenReply, receipt.AssistantText);

        var saved = (await client.GetFromJsonAsync<ConversationResponse>($"/api/v1/conversations/{conversation.Id}"))!;
        Assert.Equal([typedReply, spokenReply],
            saved.Messages.Where(m => m.Id == turn.AssistantMessageId || m.Id == receipt.TurnId).Select(m => m.Text));
        using var scope = factory.Services.CreateScope();
        var events = await scope.ServiceProvider.GetRequiredService<JarvisDbContext>().OutboxMessages
            .Select(m => m.EventType).ToListAsync();
        Assert.Equal(2, events.Count(type => type == "message.assistant.created"));
        Assert.DoesNotContain("message.assistant.delta", events);
    }

    // Fragments travel on the hub connection, so the last ones can arrive after the turn itself has been reported.
    private static async Task<List<JsonElement>> WaitForFragmentsAsync(
        ConcurrentQueue<JsonElement> received, Guid messageId, string expected)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (true)
        {
            var fragments = received.Where(fragment => fragment.GetProperty("messageId").GetGuid() == messageId).ToList();
            if (string.Concat(fragments.Select(fragment => fragment.GetProperty("text").GetString())) == expected) return fragments;
            await Task.Delay(50, timeout.Token);
        }
    }

    /// <summary>Streams each scripted reply three characters at a time, as a provider delivers deltas.</summary>
    private sealed class ChunkedChatClient(IReadOnlyList<string> replies) : IChatClient
    {
        private int index;

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var chunk in replies[Interlocked.Increment(ref index) - 1].Chunk(3))
            {
                await Task.Yield();
                yield return new ChatResponseUpdate(ChatRole.Assistant, new string(chunk));
            }
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    private static async Task<HttpResponseMessage> PostTextTurnAsync(
        HttpClient client, Guid conversationId, string idempotencyKey, TextAgentTurnRequest turn)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/conversations/{conversationId}/turns/text")
        {
            Content = JsonContent.Create(turn)
        };
        request.Headers.Add("Idempotency-Key", idempotencyKey);
        return await client.SendAsync(request);
    }

    private sealed class ThrowingChatClient : IChatClient
    {
        private int calls;

        public int CallCount => calls;

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref calls);
            throw new InvalidOperationException("The model provider is unavailable.");
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref calls);
            throw new InvalidOperationException("The model provider is unavailable.");
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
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
            foreach (var update in response.ToChatResponseUpdates()) yield return update;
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
        IReadOnlyList<EmailMessageSummary> messages, Task? waitForList = null) : IEmailProviderClient
    {
        public List<string> MarkedReadIds { get; } = [];
        public TaskCompletionSource ListEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int ListCalls { get; private set; }

        public EmailProviderKind Provider => provider;

        public Task<EmailAccountStatus> GetStatusAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult(new EmailAccountStatus(provider, $"{provider}-test", Configured: true, DisplayAddress: address));

        public async Task<IReadOnlyList<EmailMessageSummary>> ListMessagesAsync(
            Guid userId,
            EmailSearchQuery query,
            CancellationToken cancellationToken)
        {
            ListCalls++;
            ListEntered.TrySetResult();
            if (waitForList is not null) await waitForList.WaitAsync(cancellationToken);
            return messages;
        }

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
            foreach (var update in response.ToChatResponseUpdates()) yield return update;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) =>
            serviceType == typeof(ChatClientMetadata) ? Metadata : null;

        public void Dispose()
        {
        }
    }
}
