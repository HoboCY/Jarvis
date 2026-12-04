using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Jarvis.Application.Email;
using Jarvis.Infrastructure.Email;
using Microsoft.Extensions.Options;
using Xunit;

namespace Jarvis.Infrastructure.Tests;

public sealed class EmailConnectorTests
{
    [Fact]
    public async Task OutlookGraphClientListsAndReadsSanitizedMessagesWithCachedOAuthToken()
    {
        var tokenRequests = 0;
        var handler = new StubHttpHandler(request =>
        {
            if (request.RequestUri!.AbsoluteUri.Contains("/oauth2/v2.0/token", StringComparison.Ordinal))
            {
                tokenRequests++;
                return JsonResponse("""{"access_token":"outlook-access-1","expires_in":3600}""");
            }

            if (request.RequestUri.AbsoluteUri.Contains("/me/messages/msg-1", StringComparison.Ordinal))
            {
                return JsonResponse("""
                {
                  "id": "msg-1",
                  "conversationId": "conv-1",
                  "subject": "合同审批请求",
                  "from": { "emailAddress": { "name": "Alice", "address": "alice@contoso.com" } },
                  "toRecipients": [{ "emailAddress": { "address": "me@contoso.com" } }],
                  "receivedDateTime": "2026-12-02T01:00:00Z",
                  "isRead": false,
                  "categories": ["Urgent"],
                  "body": { "contentType": "html", "content": "<p>请审阅<script>alert(1)</script> <b>附件合同</b></p>" }
                }
                """);
            }

            return JsonResponse("""
            {
              "value": [
                {
                  "id": "msg-1",
                  "conversationId": "conv-1",
                  "subject": "合同审批请求",
                  "from": { "emailAddress": { "name": "Alice", "address": "alice@contoso.com" } },
                  "receivedDateTime": "2026-12-02T01:00:00Z",
                  "isRead": false,
                  "categories": ["Urgent"],
                  "bodyPreview": "请审阅附件合同"
                }
              ]
            }
            """);
        });

        var options = Options.Create(new EmailOptions
        {
            Outlook = new OutlookEmailOptions
            {
                Enabled = true,
                DisplayAddress = "me@contoso.com",
                ClientId = "outlook-client-id",
                RefreshToken = "outlook-refresh-token"
            }
        });
        var httpFactory = new SingleHandlerHttpClientFactory(handler);
        var tokenCache = new OAuthAccessTokenCache(httpFactory, TimeProvider.System);
        var connectionStore = new EmptyEmailConnectionStore();
        var protector = new PassThroughTokenProtector();
        var outlookClient = new OutlookGraphEmailClient(httpFactory, tokenCache, connectionStore, protector, options);
        var service = new EmailToolService([outlookClient]);
        var userId = Guid.CreateVersion7();

        var list = await service.ListEmailsAsync(userId, new EmailSearchQuery(EmailProviderKind.Outlook, UnreadOnly: true), CancellationToken.None);
        Assert.Single(list.Messages);
        Assert.Equal("合同审批请求", list.Messages[0].Subject);
        Assert.Equal("Alice <alice@contoso.com>", list.Messages[0].From);

        var detail = await service.ReadEmailAsync(userId, EmailProviderKind.Outlook, "msg-1", CancellationToken.None);
        Assert.NotNull(detail);
        Assert.Equal("请审阅 附件合同", detail.BodyText);
        Assert.DoesNotContain("script", detail.BodyText, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, tokenRequests);
    }

    [Fact]
    public async Task GmailApiClientDecodesBase64UrlBodyAndEnforcesApprovalOnlyProposals()
    {
        var encodedBody = Convert.ToBase64String(Encoding.UTF8.GetBytes("<div>账单金额 &amp; 截止日期：12月5日</div>"))
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');

        var handler = new StubHttpHandler(request =>
        {
            var uri = request.RequestUri!.AbsoluteUri;
            if (uri.Contains("users/me/messages?", StringComparison.Ordinal))
            {
                return JsonResponse("""{"messages":[{"id":"gm-1","threadId":"th-1"}]}""");
            }

            if (uri.Contains("format=metadata", StringComparison.Ordinal))
            {
                return JsonResponse("""
                {
                  "id": "gm-1",
                  "threadId": "th-1",
                  "labelIds": ["UNREAD", "INBOX"],
                  "snippet": "账单金额 截止日期",
                  "internalDate": "1796173200000",
                  "payload": {
                    "headers": [
                      { "name": "Subject", "value": "12月云服务账单" },
                      { "name": "From", "value": "Billing <billing@cloud.example>" }
                    ]
                  }
                }
                """);
            }

            return JsonResponse($$"""
            {
              "id": "gm-1",
              "threadId": "th-1",
              "labelIds": ["UNREAD", "INBOX"],
              "internalDate": "1796173200000",
              "payload": {
                "headers": [
                  { "name": "Subject", "value": "12月云服务账单" },
                  { "name": "From", "value": "Billing <billing@cloud.example>" },
                  { "name": "To", "value": "me@gmail.com" }
                ],
                "parts": [
                  {
                    "mimeType": "text/html",
                    "body": { "data": "{{encodedBody}}" }
                  }
                ]
              }
            }
            """);
        });

        var options = Options.Create(new EmailOptions
        {
            Gmail = new GmailEmailOptions
            {
                Enabled = true,
                DisplayAddress = "me@gmail.com",
                AccessToken = "gmail-static-token"
            }
        });
        var httpFactory = new SingleHandlerHttpClientFactory(handler);
        var tokenCache = new OAuthAccessTokenCache(httpFactory, TimeProvider.System);
        var connectionStore = new EmptyEmailConnectionStore();
        var protector = new PassThroughTokenProtector();
        var gmailClient = new GmailApiEmailClient(httpFactory, tokenCache, connectionStore, protector, options);
        var service = new EmailToolService([gmailClient]);
        var userId = Guid.CreateVersion7();

        var list = await service.ListEmailsAsync(userId, new EmailSearchQuery(EmailProviderKind.Gmail, UnreadOnly: true), CancellationToken.None);
        Assert.Single(list.Messages);
        Assert.Equal("12月云服务账单", list.Messages[0].Subject);

        var detail = await service.ReadEmailAsync(userId, EmailProviderKind.Gmail, "gm-1", CancellationToken.None);
        Assert.NotNull(detail);
        Assert.Equal("账单金额 & 截止日期：12月5日", detail.BodyText);

        var proposal = EmailToolService.ProposeAction(new EmailProposedAction(
            EmailProviderKind.Gmail,
            "apply_label",
            ["gm-1"],
            TargetFolderOrLabel: "Finance"));
        Assert.True(proposal.Accepted);
        Assert.True(proposal.RequiresApproval);
        Assert.Contains("Finance", proposal.Summary);

        var rejected = EmailToolService.ProposeAction(new EmailProposedAction(
            EmailProviderKind.Gmail,
            "delete_permanently",
            ["gm-1"]));
        Assert.False(rejected.Accepted);
    }

    [Fact]
    public async Task EmailClientsTrimWhitespaceInOAuthRefreshCredentials()
    {
        var tokenPayloads = new ConcurrentBag<Dictionary<string, string>>();
        var handler = new StubHttpHandler(async (request, cancellationToken) =>
        {
            var uri = request.RequestUri!.AbsoluteUri;
            if (uri.Contains("oauth2.googleapis.com/token", StringComparison.Ordinal)
                || uri.Contains("/oauth2/v2.0/token", StringComparison.Ordinal))
            {
                var body = await request.Content!.ReadAsStringAsync(cancellationToken);
                var parsed = body
                    .Split('&', StringSplitOptions.RemoveEmptyEntries)
                    .Select(pair => pair.Split('=', 2))
                    .ToDictionary(
                        parts => Uri.UnescapeDataString(parts[0]),
                        parts => parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : string.Empty,
                        StringComparer.Ordinal);
                tokenPayloads.Add(parsed);
                return JsonResponse("""{"access_token":"trimmed-access-token","expires_in":3600}""");
            }

            if (uri.Contains("gmail.googleapis.com", StringComparison.Ordinal))
            {
                return JsonResponse("""{"messages":[]}""");
            }

            return JsonResponse("""{"value":[]}""");
        });

        var options = Options.Create(new EmailOptions
        {
            Gmail = new GmailEmailOptions
            {
                Enabled = true,
                ClientId = " gmail-client-id \n",
                ClientSecret = " gmail-client-secret ",
                RefreshToken = " gmail-refresh-token\t",
                TokenEndpoint = " https://oauth2.googleapis.com/token ",
                ApiBaseUrl = " https://gmail.googleapis.com/gmail/v1/ "
            },
            Outlook = new OutlookEmailOptions
            {
                Enabled = true,
                ClientId = " outlook-client-id ",
                ClientSecret = " outlook-client-secret ",
                RefreshToken = "\toutlook-refresh-token ",
                TokenEndpointBaseUrl = " https://login.microsoftonline.com/ ",
                GraphBaseUrl = " https://graph.microsoft.com/v1.0/ "
            }
        });

        var httpFactory = new SingleHandlerHttpClientFactory(handler);
        var tokenCache = new OAuthAccessTokenCache(httpFactory, TimeProvider.System);
        var connectionStore = new EmptyEmailConnectionStore();
        var protector = new PassThroughTokenProtector();
        var gmailClient = new GmailApiEmailClient(httpFactory, tokenCache, connectionStore, protector, options);
        var outlookClient = new OutlookGraphEmailClient(httpFactory, tokenCache, connectionStore, protector, options);
        var service = new EmailToolService([gmailClient, outlookClient]);

        var list = await service.ListEmailsAsync(Guid.CreateVersion7(), new EmailSearchQuery(), CancellationToken.None);
        Assert.Empty(list.Warnings);
        Assert.Equal(2, tokenPayloads.Count);

        var gmailPayload = Assert.Single(tokenPayloads, payload => payload["client_id"] == "gmail-client-id");
        Assert.Equal("gmail-client-secret", gmailPayload["client_secret"]);
        Assert.Equal("gmail-refresh-token", gmailPayload["refresh_token"]);

        var outlookPayload = Assert.Single(tokenPayloads, payload => payload["client_id"] == "outlook-client-id");
        Assert.Equal("outlook-client-secret", outlookPayload["client_secret"]);
        Assert.Equal("outlook-refresh-token", outlookPayload["refresh_token"]);
    }

    [Fact]
    public async Task GmailApiClientFetchesMetadataInParallelPreservingOrderAndExcludesPromotionsWhenRequested()
    {
        var seenListQueries = new ConcurrentQueue<string>();
        var activeMetadataRequests = 0;
        var maxConcurrentMetadataRequests = 0;

        var handler = new StubHttpHandler(async (request, cancellationToken) =>
        {
            var uri = request.RequestUri!.AbsoluteUri;
            if (uri.Contains("users/me/messages?", StringComparison.Ordinal))
            {
                seenListQueries.Enqueue(request.RequestUri.Query);
                return JsonResponse("""{"messages":[{"id":"m1"},{"id":"m2"},{"id":"m3"},{"id":"m4"},{"id":"m5"},{"id":"m6"},{"id":"m7"},{"id":"m8"}]}""");
            }

            if (uri.Contains("format=metadata", StringComparison.Ordinal))
            {
                var current = Interlocked.Increment(ref activeMetadataRequests);
                while (true)
                {
                    var observed = Volatile.Read(ref maxConcurrentMetadataRequests);
                    if (current <= observed || Interlocked.CompareExchange(ref maxConcurrentMetadataRequests, current, observed) == observed)
                    {
                        break;
                    }
                }

                try
                {
                    var id = request.RequestUri.AbsolutePath.Split('/')[^1];
                    var delayMs = id == "m1" ? 40 : 10;
                    await Task.Delay(delayMs, cancellationToken);
                    return JsonResponse($$"""
                    {
                      "id": "{{id}}",
                      "threadId": "th-{{id}}",
                      "labelIds": ["UNREAD", "INBOX"],
                      "snippet": "snippet-{{id}}",
                      "internalDate": "1796173200000",
                      "payload": {
                        "headers": [
                          { "name": "Subject", "value": "Subject {{id}}" },
                          { "name": "From", "value": "Sender <sender@example.com>" }
                        ]
                      }
                    }
                    """);
                }
                finally
                {
                    Interlocked.Decrement(ref activeMetadataRequests);
                }
            }

            throw new InvalidOperationException($"Unexpected URI: {uri}");
        });

        var options = Options.Create(new EmailOptions
        {
            Gmail = new GmailEmailOptions
            {
                Enabled = true,
                DisplayAddress = "me@gmail.com",
                AccessToken = "gmail-static-token"
            }
        });
        var httpFactory = new SingleHandlerHttpClientFactory(handler);
        var tokenCache = new OAuthAccessTokenCache(httpFactory, TimeProvider.System);
        var gmailClient = new GmailApiEmailClient(httpFactory, tokenCache, new EmptyEmailConnectionStore(), new PassThroughTokenProtector(), options);
        var service = new EmailToolService([gmailClient]);

        var filtered = await service.ListEmailsAsync(
            Guid.CreateVersion7(),
            new EmailSearchQuery(EmailProviderKind.Gmail, UnreadOnly: true, MaxResults: 8, ExcludePromotions: true),
            CancellationToken.None);

        Assert.Equal(["m1", "m2", "m3", "m4", "m5", "m6", "m7", "m8"], filtered.Messages.Select(item => item.MessageId).ToArray());
        Assert.True(maxConcurrentMetadataRequests > 1, $"Expected parallel Gmail metadata fetches, got max concurrency {maxConcurrentMetadataRequests}.");
        Assert.True(seenListQueries.TryDequeue(out var firstQuery));
        var decodedFirst = Uri.UnescapeDataString(firstQuery);
        Assert.Contains("-category:promotions", decodedFirst, StringComparison.Ordinal);
        Assert.Contains("-category:social", decodedFirst, StringComparison.Ordinal);

        await service.ListEmailsAsync(
            Guid.CreateVersion7(),
            new EmailSearchQuery(EmailProviderKind.Gmail, UnreadOnly: true, MaxResults: 8, ExcludePromotions: false),
            CancellationToken.None);

        Assert.True(seenListQueries.TryDequeue(out var secondQuery));
        var decodedSecond = Uri.UnescapeDataString(secondQuery);
        Assert.DoesNotContain("-category:promotions", decodedSecond, StringComparison.Ordinal);
        Assert.DoesNotContain("-category:social", decodedSecond, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EmailToolServiceQueriesProvidersInParallelAndReturnsAccountsWithFilteredPromoCount()
    {
        var activeProviders = 0;
        var maxConcurrentProviders = 0;

        async Task TrackConcurrencyAsync()
        {
            var current = Interlocked.Increment(ref activeProviders);
            while (true)
            {
                var observed = Volatile.Read(ref maxConcurrentProviders);
                if (current <= observed || Interlocked.CompareExchange(ref maxConcurrentProviders, current, observed) == observed)
                {
                    break;
                }
            }

            await Task.Delay(30);
            Interlocked.Decrement(ref activeProviders);
        }

        var gmail = new StubEmailProvider(
            EmailProviderKind.Gmail,
            "me@gmail.com",
            async () =>
            {
                await TrackConcurrencyAsync();
                return
                [
                    new EmailMessageSummary(EmailProviderKind.Gmail, "g-urgent", "t1", "账单逾期提醒", "Billing <b@example.com>", "2026-12-03T01:00:00Z", false, ["UNREAD", "INBOX"], "请今日支付"),
                    new EmailMessageSummary(EmailProviderKind.Gmail, "g-promo", "t2", "限时五折促销", "Shop <shop@example.com>", "2026-12-03T02:00:00Z", false, ["UNREAD", "CATEGORY_PROMOTIONS"], "立即抢购")
                ];
            });

        var outlook = new StubEmailProvider(
            EmailProviderKind.Outlook,
            "me@outlook.com",
            async () =>
            {
                await TrackConcurrencyAsync();
                return
                [
                    new EmailMessageSummary(EmailProviderKind.Outlook, "o-1", "t3", "项目评审会议", "PM <pm@contoso.com>", "2026-12-03T03:00:00Z", false, ["Important"], "请确认时间")
                ];
            });

        var service = new EmailToolService([outlook, gmail]);
        var result = await service.ListEmailsAsync(
            Guid.CreateVersion7(),
            new EmailSearchQuery(UnreadOnly: true, ExcludePromotions: true),
            CancellationToken.None);

        Assert.True(maxConcurrentProviders >= 2, $"Expected providers to be queried in parallel, got {maxConcurrentProviders}.");
        Assert.NotNull(result.Accounts);
        Assert.Equal(2, result.Accounts.Count);
        Assert.Equal(1, result.FilteredLowPriorityCount);
        Assert.Equal(["o-1", "g-urgent"], result.Messages.Select(item => item.MessageId).ToArray());
    }

    [Fact]
    public async Task ClientsReportUnconfiguredAndFailWithWarningWhenStoredTokenCannotBeDecrypted()
    {
        var userId = Guid.CreateVersion7();
        var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var connections = new InMemoryStoredConnectionStore(
        [
            new StoredEmailConnection(Guid.CreateVersion7(), userId, EmailProviderKind.Outlook, "me@outlook.com", "corrupt-cipher", "Mail.Read", nowMs),
            new StoredEmailConnection(Guid.CreateVersion7(), userId, EmailProviderKind.Gmail, "me@gmail.com", "corrupt-cipher", "gmail.readonly", nowMs)
        ]);
        var failingProtector = new FailingTokenProtector();
        var options = Options.Create(new EmailOptions
        {
            Outlook = new OutlookEmailOptions { ClientId = "outlook-client-id" },
            Gmail = new GmailEmailOptions { ClientId = "gmail-client-id", ClientSecret = "gmail-secret" }
        });
        var httpFactory = new SingleHandlerHttpClientFactory(new StubHttpHandler(_ =>
            throw new InvalidOperationException("HTTP call should not be made when token cannot be decrypted.")));
        var tokenCache = new OAuthAccessTokenCache(httpFactory, TimeProvider.System);

        var outlookClient = new OutlookGraphEmailClient(httpFactory, tokenCache, connections, failingProtector, options);
        var gmailClient = new GmailApiEmailClient(httpFactory, tokenCache, connections, failingProtector, options);
        var service = new EmailToolService([outlookClient, gmailClient]);

        var statuses = await service.ListAccountsAsync(userId, CancellationToken.None);
        Assert.All(statuses, status =>
        {
            Assert.False(status.Configured);
            Assert.Contains("cannot be decrypted", status.Detail, StringComparison.OrdinalIgnoreCase);
        });

        var listResult = await service.ListEmailsAsync(userId, new EmailSearchQuery(), CancellationToken.None);
        Assert.Empty(listResult.Messages);
        Assert.Equal(2, listResult.Warnings.Count);
    }

    [Fact]
    public async Task OutlookAndGmailClientsMarkMessagesReadUsingPatchAndBatchModify()
    {
        var outlookPatchedIds = new ConcurrentBag<string>();
        var outlookPayloads = new ConcurrentBag<string>();
        string? gmailBatchBody = null;

        var handler = new StubHttpHandler(async (request, cancellationToken) =>
        {
            var uri = request.RequestUri!.AbsoluteUri;
            if (request.Method == HttpMethod.Patch && uri.Contains("/me/messages/", StringComparison.Ordinal))
            {
                outlookPatchedIds.Add(request.RequestUri.AbsolutePath.Split('/')[^1]);
                outlookPayloads.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"isRead":true}""", Encoding.UTF8, "application/json")
                };
            }

            if (request.Method == HttpMethod.Post && uri.Contains("users/me/messages/batchModify", StringComparison.Ordinal))
            {
                gmailBatchBody = await request.Content!.ReadAsStringAsync(cancellationToken);
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            throw new InvalidOperationException($"Unexpected {request.Method} {uri}");
        });

        var userId = Guid.CreateVersion7();
        var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var connections = new InMemoryStoredConnectionStore(
        [
            new StoredEmailConnection(
                Guid.CreateVersion7(),
                userId,
                EmailProviderKind.Outlook,
                "me@outlook.com",
                "outlook-refresh",
                "https://graph.microsoft.com/Mail.ReadWrite offline_access",
                nowMs),
            new StoredEmailConnection(
                Guid.CreateVersion7(),
                userId,
                EmailProviderKind.Gmail,
                "me@gmail.com",
                "gmail-refresh",
                "https://www.googleapis.com/auth/gmail.modify",
                nowMs)
        ]);

        var options = Options.Create(new EmailOptions
        {
            Outlook = new OutlookEmailOptions { ClientId = "outlook-client-id" },
            Gmail = new GmailEmailOptions { ClientId = "gmail-client-id", ClientSecret = "gmail-secret" }
        });
        var httpFactory = new SingleHandlerHttpClientFactory(handler);
        var tokenCache = new OAuthAccessTokenCache(httpFactory, TimeProvider.System);
        tokenCache.SeedToken($"email:outlook:{userId:D}", "outlook-token", 3600);
        tokenCache.SeedToken($"email:gmail:{userId:D}", "gmail-token", 3600);

        var service = new EmailToolService(
        [
            new OutlookGraphEmailClient(httpFactory, tokenCache, connections, new PassThroughTokenProtector(), options),
            new GmailApiEmailClient(httpFactory, tokenCache, connections, new PassThroughTokenProtector(), options)
        ]);

        var batchResult = await service.MarkMessagesReadAcrossProvidersAsync(
            userId,
            [
                new EmailMessageSummary(EmailProviderKind.Outlook, "o-unread-1", null, "S1", "a@b.com", null, false, [], "body"),
                new EmailMessageSummary(EmailProviderKind.Outlook, "o-read-already", null, "S2", "a@b.com", null, true, [], "body"),
                new EmailMessageSummary(EmailProviderKind.Gmail, "g-unread-1", null, "S3", "c@d.com", null, false, ["UNREAD"], "body"),
                new EmailMessageSummary(EmailProviderKind.Gmail, "g-unread-2", null, "S4", "c@d.com", null, false, ["UNREAD"], "body")
            ],
            CancellationToken.None);

        Assert.Equal(3, batchResult.RequestedCount);
        Assert.Equal(3, batchResult.MarkedCount);
        Assert.Empty(batchResult.Warnings);
        Assert.Equal(["o-unread-1"], outlookPatchedIds.ToArray());
        Assert.Equal(["""{"isRead":true}"""], outlookPayloads.ToArray());
        Assert.NotNull(gmailBatchBody);
        Assert.Contains("g-unread-1", gmailBatchBody, StringComparison.Ordinal);
        Assert.Contains("g-unread-2", gmailBatchBody, StringComparison.Ordinal);
        Assert.Contains("\"removeLabelIds\":[\"UNREAD\"]", gmailBatchBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReadOnlyStoredScopesStillRefreshAndReadButWarnOnMarkRead()
    {
        var tokenRefreshScopes = new ConcurrentBag<string>();
        var handler = new StubHttpHandler(async (request, cancellationToken) =>
        {
            var uri = request.RequestUri!.AbsoluteUri;
            if (uri.Contains("/oauth2/v2.0/token", StringComparison.Ordinal))
            {
                var body = await request.Content!.ReadAsStringAsync(cancellationToken);
                var parsed = body
                    .Split('&', StringSplitOptions.RemoveEmptyEntries)
                    .Select(pair => pair.Split('=', 2))
                    .ToDictionary(
                        parts => Uri.UnescapeDataString(parts[0]),
                        parts => parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : string.Empty,
                        StringComparer.Ordinal);
                tokenRefreshScopes.Add(parsed["scope"]);
                return JsonResponse("""{"access_token":"readonly-access","expires_in":3600}""");
            }

            if (uri.Contains("/me/messages?", StringComparison.Ordinal))
            {
                return JsonResponse("""{"value":[{"id":"o-1","subject":"Hello","from":{"emailAddress":{"address":"a@b.com"}},"isRead":false}]}""");
            }

            throw new InvalidOperationException($"Unexpected {request.Method} {uri}");
        });

        var userId = Guid.CreateVersion7();
        var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var connections = new InMemoryStoredConnectionStore(
        [
            new StoredEmailConnection(
                Guid.CreateVersion7(),
                userId,
                EmailProviderKind.Outlook,
                "me@outlook.com",
                "outlook-readonly-refresh",
                "https://graph.microsoft.com/Mail.Read offline_access",
                nowMs),
            new StoredEmailConnection(
                Guid.CreateVersion7(),
                userId,
                EmailProviderKind.Gmail,
                "me@gmail.com",
                "gmail-readonly-refresh",
                "https://www.googleapis.com/auth/gmail.readonly email",
                nowMs)
        ]);
        var options = Options.Create(new EmailOptions
        {
            Outlook = new OutlookEmailOptions { ClientId = "outlook-client-id" },
            Gmail = new GmailEmailOptions { ClientId = "gmail-client-id", ClientSecret = "gmail-secret" }
        });
        var httpFactory = new SingleHandlerHttpClientFactory(handler);
        var tokenCache = new OAuthAccessTokenCache(httpFactory, TimeProvider.System);
        var service = new EmailToolService(
        [
            new OutlookGraphEmailClient(httpFactory, tokenCache, connections, new PassThroughTokenProtector(), options),
            new GmailApiEmailClient(httpFactory, tokenCache, connections, new PassThroughTokenProtector(), options)
        ]);

        var listed = await service.ListEmailsAsync(userId, new EmailSearchQuery(Provider: EmailProviderKind.Outlook), CancellationToken.None);
        Assert.Single(listed.Messages);
        var usedScope = Assert.Single(tokenRefreshScopes);
        Assert.Contains("Mail.Read", usedScope, StringComparison.Ordinal);
        Assert.DoesNotContain("Mail.ReadWrite", usedScope, StringComparison.Ordinal);

        var outlookMark = await service.MarkEmailsReadAsync(userId, EmailProviderKind.Outlook, ["o-1"], CancellationToken.None);
        Assert.Equal(0, outlookMark.MarkedCount);
        Assert.Contains("Mail.ReadWrite", outlookMark.Warning, StringComparison.Ordinal);

        var gmailMark = await service.MarkEmailsReadAsync(userId, EmailProviderKind.Gmail, ["g-1"], CancellationToken.None);
        Assert.Equal(0, gmailMark.MarkedCount);
        Assert.Contains("gmail.modify", gmailMark.Warning, StringComparison.Ordinal);
    }

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

    private sealed class StubHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder;

        public StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            this.responder = (request, _) => Task.FromResult(responder(request));
        }

        public StubHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
        {
            this.responder = responder;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            responder(request, cancellationToken);
    }

    private sealed class SingleHandlerHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class EmptyEmailConnectionStore : IEmailConnectionStore
    {
        public Task<StoredEmailConnection?> GetActiveAsync(Guid userId, EmailProviderKind provider, CancellationToken cancellationToken) =>
            Task.FromResult<StoredEmailConnection?>(null);

        public Task<IReadOnlyList<StoredEmailConnection>> ListActiveAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<StoredEmailConnection>>(Array.Empty<StoredEmailConnection>());

        public Task<StoredEmailConnection> UpsertAsync(Guid userId, EmailProviderKind provider, string displayAddress, string protectedRefreshToken, string scopes, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<bool> DisconnectAsync(Guid userId, EmailProviderKind provider, CancellationToken cancellationToken) =>
            Task.FromResult(false);
    }

    private sealed class PassThroughTokenProtector : IEmailTokenProtector
    {
        public string Protect(string plaintext) => plaintext;

        public string Unprotect(string ciphertext) => ciphertext;

        public bool TryUnprotect(string ciphertext, out string plaintext)
        {
            plaintext = ciphertext;
            return !string.IsNullOrWhiteSpace(ciphertext);
        }
    }

    private sealed class FailingTokenProtector : IEmailTokenProtector
    {
        public string Protect(string plaintext) => plaintext;

        public string Unprotect(string ciphertext) => throw new System.Security.Cryptography.CryptographicException("Invalid payload.");

        public bool TryUnprotect(string ciphertext, out string plaintext)
        {
            plaintext = string.Empty;
            return false;
        }
    }

    private sealed class InMemoryStoredConnectionStore(IReadOnlyList<StoredEmailConnection> items) : IEmailConnectionStore
    {
        public Task<StoredEmailConnection?> GetActiveAsync(Guid userId, EmailProviderKind provider, CancellationToken cancellationToken) =>
            Task.FromResult(items.FirstOrDefault(item => item.UserId == userId && item.Provider == provider));

        public Task<IReadOnlyList<StoredEmailConnection>> ListActiveAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<StoredEmailConnection>>(items.Where(item => item.UserId == userId).ToArray());

        public Task<StoredEmailConnection> UpsertAsync(Guid userId, EmailProviderKind provider, string displayAddress, string protectedRefreshToken, string scopes, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<bool> DisconnectAsync(Guid userId, EmailProviderKind provider, CancellationToken cancellationToken) =>
            Task.FromResult(false);
    }

    private sealed class StubEmailProvider(
        EmailProviderKind provider,
        string address,
        Func<Task<IReadOnlyList<EmailMessageSummary>>> listFunc) : IEmailProviderClient
    {
        public EmailProviderKind Provider => provider;

        public Task<EmailAccountStatus> GetStatusAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult(new EmailAccountStatus(provider, $"{provider}-stub", Configured: true, DisplayAddress: address));

        public Task<IReadOnlyList<EmailMessageSummary>> ListMessagesAsync(
            Guid userId,
            EmailSearchQuery query,
            CancellationToken cancellationToken) => listFunc();

        public Task<EmailMessageDetail?> GetMessageAsync(Guid userId, string messageId, CancellationToken cancellationToken) =>
            Task.FromResult<EmailMessageDetail?>(null);

        public Task<EmailMarkReadResult> MarkMessagesReadAsync(
            Guid userId,
            IReadOnlyList<string> messageIds,
            CancellationToken cancellationToken) =>
            Task.FromResult(new EmailMarkReadResult(provider, messageIds.Count, messageIds.Count, Array.Empty<string>()));
    }
}
