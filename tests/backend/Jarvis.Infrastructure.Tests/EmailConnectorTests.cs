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
        var tokenPayloads = new List<Dictionary<string, string>>();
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

        var gmailPayload = tokenPayloads[0];
        Assert.Equal("gmail-client-id", gmailPayload["client_id"]);
        Assert.Equal("gmail-client-secret", gmailPayload["client_secret"]);
        Assert.Equal("gmail-refresh-token", gmailPayload["refresh_token"]);

        var outlookPayload = tokenPayloads[1];
        Assert.Equal("outlook-client-id", outlookPayload["client_id"]);
        Assert.Equal("outlook-client-secret", outlookPayload["client_secret"]);
        Assert.Equal("outlook-refresh-token", outlookPayload["refresh_token"]);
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
    }
}
