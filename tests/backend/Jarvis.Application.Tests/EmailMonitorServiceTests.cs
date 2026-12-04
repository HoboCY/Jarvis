using Jarvis.Application.Email;
using Jarvis.Contracts;
using Xunit;

namespace Jarvis.Application.Tests;

public sealed class EmailMonitorServiceTests
{
    [Fact]
    public async Task RunForUserAsyncAppliesVipKeywordsAiAndLookbackAndSuppressesDuplicates()
    {
        var userId = Guid.NewGuid();
        var now = new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
        var timeProvider = new FixedTimeProvider(now);
        var store = new InMemoryEmailMonitorStore(new EmailMonitorConfig(
            userId,
            Enabled: true,
            IntervalMinutes: 10,
            MaxEmailsPerCheck: 15,
            UseAiClassification: true,
            VipSenders: ["boss@company.com"],
            ImportantKeywords: ["合同"],
            LastCheckedAtMs: null,
            LastSummary: null,
            LastError: null));

        var provider = new FakeEmailProviderClient(
            EmailProviderKind.Outlook,
            [
                new EmailMessageSummary(
                    EmailProviderKind.Outlook,
                    "msg-vip",
                    null,
                    "请确认 Q4 预算",
                    "Boss <boss@company.com>",
                    now.AddMinutes(-5).ToString("O"),
                    false,
                    [],
                    "请今天下班前确认。"),
                new EmailMessageSummary(
                    EmailProviderKind.Outlook,
                    "msg-keyword",
                    null,
                    "新版合作合同终稿",
                    "legal@partner.com",
                    now.AddMinutes(-15).ToString("O"),
                    false,
                    [],
                    "请查收附件。"),
                new EmailMessageSummary(
                    EmailProviderKind.Outlook,
                    "msg-ai",
                    null,
                    "账号异地登录提示",
                    "alert@bank.example",
                    now.AddMinutes(-20).ToString("O"),
                    false,
                    [],
                    "检测到新设备登录"),
                new EmailMessageSummary(
                    EmailProviderKind.Outlook,
                    "msg-promo",
                    null,
                    "Weekly Newsletter",
                    "news@shop.example",
                    now.AddMinutes(-30).ToString("O"),
                    false,
                    [],
                    "Click unsubscribe anytime."),
                new EmailMessageSummary(
                    EmailProviderKind.Outlook,
                    "msg-old",
                    null,
                    "去年的紧急邮件",
                    "boss@company.com",
                    now.AddHours(-48).ToString("O"),
                    false,
                    [],
                    "过期邮件")
            ]);

        var classifier = new StubClassifier(
        [
            new EmailImportanceDecision(EmailProviderKind.Outlook, "msg-ai", EmailImportanceLevel.Urgent, "涉及账户安全告警"),
            new EmailImportanceDecision(EmailProviderKind.Outlook, "msg-promo", EmailImportanceLevel.Low, "营销简报")
        ]);

        var service = new EmailMonitorService(
            store,
            new EmailToolService([provider]),
            classifier,
            timeProvider,
            new EmailMonitorRuntimeOptions(DefaultIntervalMinutes: 10, LookbackHours: 24, MaxNotificationsPerCycle: 5));

        var first = await service.RunForUserAsync(userId, manualTrigger: true, CancellationToken.None);

        Assert.Equal(1, first.CheckedAccounts);
        Assert.Equal(4, first.ScannedCount); // old 48h message filtered out
        Assert.Equal(4, first.UnseenCount);
        Assert.Equal(3, first.ImportantCount);
        Assert.Equal(3, first.NotificationsCreated);
        Assert.Equal(3, first.Alerts.Count);
        Assert.DoesNotContain(first.Alerts, alert => alert.MessageId == "msg-promo");
        Assert.DoesNotContain(first.Alerts, alert => alert.MessageId == "msg-old");
        Assert.Empty(provider.MarkedReadIds);

        // Second run must skip all already-seen messages cleanly.
        var second = await service.RunForUserAsync(userId, manualTrigger: true, CancellationToken.None);
        Assert.Equal(0, second.UnseenCount);
        Assert.Equal(0, second.NotificationsCreated);
    }

    [Fact]
    public async Task RunForUserAsyncFallsBackToHeuristicsWhenAiThrows()
    {
        var userId = Guid.NewGuid();
        var now = new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
        var store = new InMemoryEmailMonitorStore(new EmailMonitorConfig(
            userId,
            Enabled: true,
            IntervalMinutes: 10,
            MaxEmailsPerCheck: 15,
            UseAiClassification: true,
            VipSenders: [],
            ImportantKeywords: [],
            LastCheckedAtMs: null,
            LastSummary: null,
            LastError: null));
        var provider = new FakeEmailProviderClient(
            EmailProviderKind.Gmail,
            [
                new EmailMessageSummary(
                    EmailProviderKind.Gmail,
                    "g-1",
                    null,
                    "Action Required: Invoice due today",
                    "billing@vendor.com",
                    now.AddMinutes(-10).ToString("O"),
                    false,
                    ["INBOX"],
                    "Please pay invoice #123.")
            ]);

        var service = new EmailMonitorService(
            store,
            new EmailToolService([provider]),
            new ThrowingClassifier(),
            new FixedTimeProvider(now),
            new EmailMonitorRuntimeOptions());

        var result = await service.RunForUserAsync(userId, manualTrigger: true, CancellationToken.None);

        Assert.Equal(1, result.ImportantCount);
        Assert.Equal(1, result.NotificationsCreated);
        Assert.Contains(result.Warnings, warning => warning.Contains("回退为规则引擎", StringComparison.Ordinal));
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class StubClassifier(IReadOnlyList<EmailImportanceDecision> decisions) : IEmailImportanceClassifier
    {
        public Task<IReadOnlyList<EmailImportanceDecision>> ClassifyAsync(
            IReadOnlyList<EmailImportanceCandidate> candidates,
            IReadOnlyList<string> vipSenders,
            IReadOnlyList<string> importantKeywords,
            CancellationToken cancellationToken) =>
            Task.FromResult(decisions);
    }

    private sealed class ThrowingClassifier : IEmailImportanceClassifier
    {
        public Task<IReadOnlyList<EmailImportanceDecision>> ClassifyAsync(
            IReadOnlyList<EmailImportanceCandidate> candidates,
            IReadOnlyList<string> vipSenders,
            IReadOnlyList<string> importantKeywords,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Simulated LLM outage.");
    }

    private sealed class FakeEmailProviderClient(
        EmailProviderKind provider,
        IReadOnlyList<EmailMessageSummary> messages) : IEmailProviderClient
    {
        public List<string> MarkedReadIds { get; } = [];

        public EmailProviderKind Provider => provider;

        public Task<EmailAccountStatus> GetStatusAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult(new EmailAccountStatus(provider, "fake", true, "user@example.com", "connected"));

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
            CancellationToken cancellationToken)
        {
            MarkedReadIds.AddRange(messageIds);
            return Task.FromResult(new EmailMarkReadResult(provider, messageIds.Count, messageIds.Count, Array.Empty<string>()));
        }
    }

    private sealed class InMemoryEmailMonitorStore(EmailMonitorConfig initialConfig) : IEmailMonitorStore
    {
        private readonly HashSet<string> seen = new(StringComparer.Ordinal);
        private EmailMonitorConfig config = initialConfig;

        public Task<EmailMonitorConfig> GetOrCreateAsync(Guid userId, int defaultIntervalMinutes, CancellationToken cancellationToken) =>
            Task.FromResult(config);

        public Task<EmailMonitorConfig> UpdateAsync(
            Guid userId,
            UpdateEmailMonitorRequest request,
            int defaultIntervalMinutes,
            CancellationToken cancellationToken)
        {
            config = config with
            {
                Enabled = request.Enabled,
                IntervalMinutes = request.IntervalMinutes,
                MaxEmailsPerCheck = request.MaxEmailsPerCheck,
                UseAiClassification = request.UseAiClassification,
                VipSenders = request.VipSenders ?? Array.Empty<string>(),
                ImportantKeywords = request.ImportantKeywords ?? Array.Empty<string>()
            };
            return Task.FromResult(config);
        }

        public Task<IReadOnlyList<Guid>> ListDueUserIdsAsync(long nowMs, int defaultIntervalMinutes, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Guid>>([config.UserId]);

        public Task<HashSet<string>> GetSeenMessageKeysAsync(
            Guid userId,
            EmailProviderKind provider,
            IReadOnlyList<string> externalMessageIds,
            CancellationToken cancellationToken) =>
            Task.FromResult(externalMessageIds.Where(id => seen.Contains($"{provider}:{id}")).ToHashSet(StringComparer.Ordinal));

        public Task<IReadOnlyDictionary<string, Guid>> PersistScanOutcomeAsync(
            Guid userId,
            long checkedAtMs,
            string summary,
            string? errorMessage,
            IReadOnlyList<EmailMonitorSeenRecord> seenRecords,
            IReadOnlyList<EmailMonitorAlertRecord> alerts,
            CancellationToken cancellationToken)
        {
            foreach (var record in seenRecords)
            {
                seen.Add($"{record.Provider}:{record.MessageId}");
            }

            var created = alerts.ToDictionary(alert => alert.DedupKey, _ => Guid.NewGuid(), StringComparer.Ordinal);
            return Task.FromResult<IReadOnlyDictionary<string, Guid>>(created);
        }
    }
}
