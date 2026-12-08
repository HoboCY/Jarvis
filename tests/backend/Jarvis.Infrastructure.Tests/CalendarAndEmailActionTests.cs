using System.Net;
using System.Text;
using Jarvis.Application.Calendar;
using Jarvis.Application.Email;
using Jarvis.Infrastructure.Calendar;
using Jarvis.Infrastructure.Email;
using Microsoft.Extensions.Options;
using Xunit;

namespace Jarvis.Infrastructure.Tests;

public sealed class CalendarAndEmailActionTests
{
    [Fact]
    public async Task OutlookAndGmailEmailExecuteActionsArchiveAndCreateDraft()
    {
        var requests = new List<string>();
        var handler = new RecordingHandler((req, _) =>
        {
            requests.Add($"{req.Method} {req.RequestUri!.AbsoluteUri}");
            if (req.RequestUri.AbsoluteUri.Contains("/createReply", StringComparison.Ordinal))
            {
                return JsonResp(HttpStatusCode.Created, "{\"id\":\"draft-outlook-1\"}");
            }
            if (req.RequestUri.AbsoluteUri.Contains("format=metadata", StringComparison.Ordinal))
            {
                return JsonResp(HttpStatusCode.OK, "{\"id\":\"gm-1\",\"threadId\":\"th-1\",\"payload\":{\"headers\":[{\"name\":\"From\",\"value\":\"a@b.com\"},{\"name\":\"Subject\",\"value\":\"Hello\"}]}}");
            }
            if (req.RequestUri.AbsoluteUri.Contains("users/me/drafts", StringComparison.Ordinal))
            {
                return JsonResp(HttpStatusCode.OK, "{\"id\":\"draft-gmail-1\"}");
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
        });

        var options = Options.Create(new EmailOptions
        {
            Outlook = new OutlookEmailOptions { Enabled = true, AccessToken = "tok-out", ClientId = "cid" },
            Gmail = new GmailEmailOptions { Enabled = true, AccessToken = "tok-gm", ClientId = "gid" }
        });
        var cache = new OAuthAccessTokenCache(new StubHttpClientFactory(handler), TimeProvider.System);
        var connStore = new EmptyConnectionStore();
        var protector = new NoopEmailProtector();

        var outlook = new OutlookGraphEmailClient(new StubHttpClientFactory(handler), cache, connStore, protector, options);
        var outlookArchive = await outlook.ExecuteActionAsync(Guid.NewGuid(), new EmailProposedAction(EmailProviderKind.Outlook, "archive", ["m1"]), CancellationToken.None);
        Assert.True(outlookArchive.Succeeded, outlookArchive.Warning);
        var outlookDraft = await outlook.ExecuteActionAsync(Guid.NewGuid(), new EmailProposedAction(EmailProviderKind.Outlook, "create_draft_reply", ["m1"], DraftBodyPreview: "Thanks!"), CancellationToken.None);
        Assert.True(outlookDraft.Succeeded, outlookDraft.Warning);
        Assert.Equal("draft-outlook-1", outlookDraft.CreatedDraftId);

        var gmail = new GmailApiEmailClient(new StubHttpClientFactory(handler), cache, connStore, protector, options);
        var gmailArchive = await gmail.ExecuteActionAsync(Guid.NewGuid(), new EmailProposedAction(EmailProviderKind.Gmail, "archive", ["gm-1"]), CancellationToken.None);
        Assert.True(gmailArchive.Succeeded, gmailArchive.Warning);
        var gmailDraft = await gmail.ExecuteActionAsync(Guid.NewGuid(), new EmailProposedAction(EmailProviderKind.Gmail, "create_draft_reply", ["gm-1"], DraftBodyPreview: "Received"), CancellationToken.None);
        Assert.True(gmailDraft.Succeeded, gmailDraft.Warning);
        Assert.Equal("draft-gmail-1", gmailDraft.CreatedDraftId);
    }

    [Fact]
    public async Task OutlookAndGoogleCalendarClientsListAndCreateEvents()
    {
        var handler = new RecordingHandler((req, _) =>
        {
            if (req.RequestUri!.AbsoluteUri.Contains("me/calendarView", StringComparison.Ordinal))
            {
                return JsonResp(HttpStatusCode.OK, "{\"value\":[{\"id\":\"ev-1\",\"subject\":\"1:1 Sync\",\"isAllDay\":false,\"start\":{\"dateTime\":\"2030-01-10T02:00:00\"},\"end\":{\"dateTime\":\"2030-01-10T03:00:00\"}}]}");
            }
            if (req.RequestUri.AbsoluteUri.Contains("me/events", StringComparison.Ordinal))
            {
                return JsonResp(HttpStatusCode.Created, "{\"id\":\"ev-created-1\",\"webLink\":\"https://outlook.live.com/ev1\"}");
            }
            if (req.RequestUri.AbsoluteUri.Contains("calendars/primary/events", StringComparison.Ordinal) && req.Method == HttpMethod.Get)
            {
                return JsonResp(HttpStatusCode.OK, "{\"items\":[{\"id\":\"gev-1\",\"summary\":\"Design Review\",\"start\":{\"dateTime\":\"2030-01-10T05:00:00Z\"},\"end\":{\"dateTime\":\"2030-01-10T06:00:00Z\"}}]}");
            }
            return JsonResp(HttpStatusCode.OK, "{\"id\":\"gev-created-1\",\"htmlLink\":\"https://calendar.google.com/ev1\"}");
        });

        var options = Options.Create(new EmailOptions
        {
            Outlook = new OutlookEmailOptions { Enabled = true, AccessToken = "tok-out", ClientId = "cid" },
            Gmail = new GmailEmailOptions { Enabled = true, AccessToken = "tok-gm", ClientId = "gid" }
        });
        var cache = new OAuthAccessTokenCache(new StubHttpClientFactory(handler), TimeProvider.System);
        var connStore = new EmptyConnectionStore();
        var protector = new NoopEmailProtector();

        var outlookCal = new OutlookGraphCalendarClient(new StubHttpClientFactory(handler), cache, connStore, protector, options);
        var (outEvents, outWarn) = await outlookCal.ListEventsAsync(Guid.NewGuid(), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(1), 10, CancellationToken.None);
        Assert.Null(outWarn);
        Assert.Equal("1:1 Sync", Assert.Single(outEvents).Title);
        var outCreate = await outlookCal.CreateEventAsync(Guid.NewGuid(), new CreateCalendarEventRequest(EmailProviderKind.Outlook, "New Event", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddHours(1)), CancellationToken.None);
        Assert.True(outCreate.Succeeded);
        Assert.Equal("ev-created-1", outCreate.EventId);

        var googleCal = new GoogleCalendarClient(new StubHttpClientFactory(handler), cache, connStore, protector, options);
        var (gEvents, gWarn) = await googleCal.ListEventsAsync(Guid.NewGuid(), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(1), 10, CancellationToken.None);
        Assert.Null(gWarn);
        Assert.Equal("Design Review", Assert.Single(gEvents).Title);
        var gCreate = await googleCal.CreateEventAsync(Guid.NewGuid(), new CreateCalendarEventRequest(EmailProviderKind.Gmail, "Google Event", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddHours(1)), CancellationToken.None);
        Assert.True(gCreate.Succeeded);
        Assert.Equal("gev-created-1", gCreate.EventId);
    }

    private static HttpResponseMessage JsonResp(HttpStatusCode code, string json) =>
        new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class RecordingHandler(Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> fn) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(fn(request, cancellationToken));
    }

    private sealed class EmptyConnectionStore : IEmailConnectionStore
    {
        public Task<IReadOnlyList<StoredEmailConnection>> ListActiveAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<StoredEmailConnection>>([]);
        public Task<StoredEmailConnection?> GetActiveAsync(Guid userId, EmailProviderKind provider, CancellationToken cancellationToken) =>
            Task.FromResult<StoredEmailConnection?>(null);
        public Task<StoredEmailConnection> UpsertAsync(Guid userId, EmailProviderKind provider, string displayAddress, string protectedRefreshToken, string scopes, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<bool> DisconnectAsync(Guid userId, EmailProviderKind provider, CancellationToken cancellationToken) =>
            Task.FromResult(false);
    }

    private sealed class NoopEmailProtector : IEmailTokenProtector
    {
        public string Protect(string plaintext) => plaintext;
        public string Unprotect(string ciphertext) => ciphertext;
        public bool TryUnprotect(string ciphertext, out string plaintext)
        {
            plaintext = ciphertext;
            return true;
        }
    }
}
