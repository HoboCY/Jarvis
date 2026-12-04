using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Jarvis.Application.Email;
using Jarvis.Contracts;
using Jarvis.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jarvis.Api.IntegrationTests;

public sealed class EmailMonitorApiTests
{
    [Fact]
    public async Task MonitorEndpointsUpdateSettingsRunNowAndEmitDeduplicatedNotifications()
    {
        var now = DateTimeOffset.UtcNow;
        var provider = new StubEmailProviderClient(
        [
            new EmailMessageSummary(
                EmailProviderKind.Outlook,
                "outlook-urgent-1",
                null,
                "合同签署确认（今日截止）",
                "vip@partner.com",
                now.AddMinutes(-5).ToString("O"),
                false,
                [],
                "请在今天 18:00 前回复确认。")
        ]);

        using var factory = new TestApplicationFactory(
            databasePath: null,
            deleteDatabaseOnDispose: true,
            outboxPublisher: null,
            emailProviders: [provider]);

        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", factory.Token);

        var initialResponse = await client.GetFromJsonAsync<EmailMonitorSettingsResponse>("/api/v1/email/monitor");
        Assert.NotNull(initialResponse);
        Assert.True(initialResponse.Enabled);
        Assert.Equal(1, initialResponse.ConnectedAccountCount);

        var updateResponse = await client.PutAsJsonAsync("/api/v1/email/monitor", new UpdateEmailMonitorRequest(
            Enabled: true,
            IntervalMinutes: 5,
            MaxEmailsPerCheck: 10,
            UseAiClassification: false,
            VipSenders: ["vip@partner.com"],
            ImportantKeywords: ["合同"]));
        Assert.Equal(HttpStatusCode.OK, updateResponse.StatusCode);
        var updated = await updateResponse.Content.ReadFromJsonAsync<EmailMonitorSettingsResponse>();
        Assert.NotNull(updated);
        Assert.Equal(5, updated.IntervalMinutes);
        Assert.Contains("vip@partner.com", updated.VipSenders);

        var firstRunResponse = await client.PostAsync("/api/v1/email/monitor/run-now", null);
        Assert.Equal(HttpStatusCode.OK, firstRunResponse.StatusCode);
        var firstRun = await firstRunResponse.Content.ReadFromJsonAsync<RunEmailMonitorResponse>();
        Assert.NotNull(firstRun);
        Assert.Equal(1, firstRun.ImportantCount);
        Assert.Equal(1, firstRun.NotificationsCreated);
        var notificationId = Assert.Single(firstRun.Alerts).NotificationId;
        Assert.NotNull(notificationId);

        // Verify durable Notification & OutboxMessage were persisted.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<JarvisDbContext>();
            var notification = await db.Notifications.SingleAsync(item => item.Id == notificationId!.Value);
            Assert.Equal("email.important", notification.Type);
            Assert.Contains("acknowledge", notification.ActionsJson, StringComparison.Ordinal);

            var outbox = await db.OutboxMessages
                .Where(item => item.EventType == "notification.created")
                .ToListAsync();
            Assert.Contains(outbox, item => item.PayloadJson.Contains(notificationId.Value.ToString("D"), StringComparison.OrdinalIgnoreCase));
        }

        // Unread notification endpoint returns the alert and acknowledge action succeeds.
        var unread = await client.GetFromJsonAsync<NotificationListResponse>("/api/v1/notifications?status=unread");
        Assert.NotNull(unread);
        Assert.Contains(unread.Items, item => item.Id == notificationId && item.Type == "email.important");

        using var ackRequest = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/notifications/{notificationId}/actions/acknowledge");
        ackRequest.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        var ackResponse = await client.SendAsync(ackRequest);
        Assert.Equal(HttpStatusCode.OK, ackResponse.StatusCode);

        // Second run must deduplicate cleanly.
        var secondRunResponse = await client.PostAsync("/api/v1/email/monitor/run-now", null);
        Assert.Equal(HttpStatusCode.OK, secondRunResponse.StatusCode);
        var secondRun = await secondRunResponse.Content.ReadFromJsonAsync<RunEmailMonitorResponse>();
        Assert.NotNull(secondRun);
        Assert.Equal(0, secondRun.UnseenCount);
        Assert.Equal(0, secondRun.NotificationsCreated);
    }

    private sealed class StubEmailProviderClient(IReadOnlyList<EmailMessageSummary> messages) : IEmailProviderClient
    {
        public EmailProviderKind Provider => EmailProviderKind.Outlook;

        public Task<EmailAccountStatus> GetStatusAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult(new EmailAccountStatus(EmailProviderKind.Outlook, "stub", true, "stub@outlook.com", "connected"));

        public Task<IReadOnlyList<EmailMessageSummary>> ListMessagesAsync(
            Guid userId,
            EmailSearchQuery query,
            CancellationToken cancellationToken) =>
            Task.FromResult(messages);

        public Task<EmailMessageDetail?> GetMessageAsync(Guid userId, string messageId, CancellationToken cancellationToken) =>
            Task.FromResult<EmailMessageDetail?>(null);

        public Task<EmailMarkReadResult> MarkMessagesReadAsync(
            Guid userId,
            IReadOnlyList<string> messageIds,
            CancellationToken cancellationToken) =>
            Task.FromResult(new EmailMarkReadResult(EmailProviderKind.Outlook, messageIds.Count, messageIds.Count, Array.Empty<string>()));
    }
}
