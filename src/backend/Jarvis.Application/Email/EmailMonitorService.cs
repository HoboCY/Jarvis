using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Jarvis.Contracts;

namespace Jarvis.Application.Email;

public sealed class EmailMonitorService(
    IEmailMonitorStore store,
    EmailToolService emailTools,
    IEmailImportanceClassifier classifier,
    TimeProvider timeProvider,
    EmailMonitorRuntimeOptions runtimeOptions)
{
    private static readonly string[] HighPrioritySignals =
    [
        "urgent",
        "action required",
        "deadline",
        "due today",
        "asap",
        "invoice",
        "payment due",
        "security alert",
        "interview",
        "offer",
        "紧急",
        "重要",
        "截止",
        "催办",
        "待办",
        "付款",
        "账单",
        "面试",
        "安全警告"
    ];

    private static readonly string[] LowPrioritySignals =
    [
        "unsubscribe",
        "newsletter",
        "digest",
        "promotion",
        "marketing",
        "no-reply",
        "noreply",
        "verification code",
        "one-time password",
        "otp",
        "退订",
        "促销",
        "营销",
        "验证码",
        "动态密码"
    ];

    public async Task<EmailMonitorSettingsResponse> GetStatusAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(userId, Guid.Empty);
        var config = await store.GetOrCreateAsync(
            userId,
            Math.Clamp(runtimeOptions.DefaultIntervalMinutes, 1, 1440),
            cancellationToken);
        var accounts = await emailTools.ListAccountsAsync(userId, cancellationToken);
        var connectedCount = accounts.Count(account => account.Configured);
        return ToResponse(config, connectedCount);
    }

    public async Task<EmailMonitorSettingsResponse> UpdateSettingsAsync(
        Guid userId,
        UpdateEmailMonitorRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(userId, Guid.Empty);
        ArgumentNullException.ThrowIfNull(request);

        var normalizedRequest = new UpdateEmailMonitorRequest(
            request.Enabled,
            Math.Clamp(request.IntervalMinutes, 1, 1440),
            Math.Clamp(request.MaxEmailsPerCheck, 1, 25),
            request.UseAiClassification,
            NormalizeRuleList(request.VipSenders),
            NormalizeRuleList(request.ImportantKeywords),
            request.AutoMarkReadOnList);

        var updated = await store.UpdateAsync(
            userId,
            normalizedRequest,
            Math.Clamp(runtimeOptions.DefaultIntervalMinutes, 1, 1440),
            cancellationToken);
        var accounts = await emailTools.ListAccountsAsync(userId, cancellationToken);
        var connectedCount = accounts.Count(account => account.Configured);
        return ToResponse(updated, connectedCount);
    }

    public async Task<int> RunDueMonitorsAsync(CancellationToken cancellationToken)
    {
        var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        var dueUserIds = await store.ListDueUserIdsAsync(
            nowMs,
            Math.Clamp(runtimeOptions.DefaultIntervalMinutes, 1, 1440),
            cancellationToken);

        var processed = 0;
        foreach (var userId in dueUserIds)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            try
            {
                await RunForUserAsync(userId, manualTrigger: false, cancellationToken);
                processed++;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                // Individual user cycle errors are recorded in EmailMonitorSettings; continue other users.
            }
        }

        return processed;
    }

    public async Task<RunEmailMonitorResponse> RunForUserAsync(
        Guid userId,
        bool manualTrigger,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(userId, Guid.Empty);

        var now = timeProvider.GetUtcNow();
        var checkedAtMs = now.ToUnixTimeMilliseconds();
        var config = await store.GetOrCreateAsync(
            userId,
            Math.Clamp(runtimeOptions.DefaultIntervalMinutes, 1, 1440),
            cancellationToken);
        var accounts = await emailTools.ListAccountsAsync(userId, cancellationToken);
        var connectedProviders = accounts
            .Where(account => account.Configured)
            .Select(account => account.Provider)
            .Distinct()
            .ToArray();

        if (connectedProviders.Length == 0)
        {
            const string noMailboxSummary = "尚未连接任何邮箱，跳过本次巡检。";
            await store.PersistScanOutcomeAsync(
                userId,
                checkedAtMs,
                noMailboxSummary,
                errorMessage: null,
                Array.Empty<EmailMonitorSeenRecord>(),
                Array.Empty<EmailMonitorAlertRecord>(),
                cancellationToken);
            return new RunEmailMonitorResponse(
                0,
                0,
                0,
                0,
                0,
                checkedAtMs,
                noMailboxSummary,
                Array.Empty<string>(),
                Array.Empty<ImportantEmailAlertItem>());
        }

        var lookbackCutoff = now - TimeSpan.FromHours(Math.Clamp(runtimeOptions.LookbackHours, 1, 168));
        var warnings = new List<string>();
        var fetchWarnings = new List<string>();
        var unseenCandidates = new List<EmailImportanceCandidate>();
        var scannedCount = 0;

        foreach (var provider in connectedProviders)
        {
            var listResult = await emailTools.ListEmailsAsync(
                userId,
                new EmailSearchQuery(
                    Provider: provider,
                    Query: null,
                    Folder: null,
                    UnreadOnly: true,
                    MaxResults: Math.Clamp(config.MaxEmailsPerCheck, 1, 25)),
                cancellationToken);
            warnings.AddRange(listResult.Warnings);
            fetchWarnings.AddRange(listResult.Warnings);

            var recentMessages = listResult.Messages
                .Where(message => IsWithinLookback(message.ReceivedAtUtc, lookbackCutoff))
                .ToArray();
            scannedCount += recentMessages.Length;

            if (recentMessages.Length == 0)
            {
                continue;
            }

            var messageIds = recentMessages.Select(message => message.MessageId).ToArray();
            var seenIds = await store.GetSeenMessageKeysAsync(userId, provider, messageIds, cancellationToken);

            foreach (var message in recentMessages)
            {
                if (seenIds.Contains(message.MessageId))
                {
                    continue;
                }

                unseenCandidates.Add(new EmailImportanceCandidate(
                    provider,
                    message.MessageId,
                    message.Subject,
                    message.From,
                    message.ReceivedAtUtc,
                    message.Snippet,
                    message.Labels));
            }
        }

        if (unseenCandidates.Count == 0)
        {
            var cleanSummary = fetchWarnings.Count > 0 && scannedCount == 0
                ? $"已检查 {connectedProviders.Length} 个邮箱，拉取时有异常提示。"
                : $"已巡检 {connectedProviders.Length} 个邮箱（{scannedCount} 封近期未读），暂无新增重要邮件。";
            var errorText = fetchWarnings.Count > 0 ? Truncate(string.Join(" | ", fetchWarnings), 500) : null;
            await store.PersistScanOutcomeAsync(
                userId,
                checkedAtMs,
                cleanSummary,
                errorText,
                Array.Empty<EmailMonitorSeenRecord>(),
                Array.Empty<EmailMonitorAlertRecord>(),
                cancellationToken);
            return new RunEmailMonitorResponse(
                connectedProviders.Length,
                scannedCount,
                0,
                0,
                0,
                checkedAtMs,
                cleanSummary,
                warnings,
                Array.Empty<ImportantEmailAlertItem>());
        }

        var heuristicDecisions = new Dictionary<(EmailProviderKind Provider, string MessageId), EmailImportanceDecision>();
        var aiCandidates = new List<EmailImportanceCandidate>();

        foreach (var candidate in unseenCandidates)
        {
            var heuristic = EvaluateHeuristic(candidate, config.VipSenders, config.ImportantKeywords);
            heuristicDecisions[(candidate.Provider, candidate.MessageId)] = heuristic;
            if (heuristic.Level != EmailImportanceLevel.Urgent)
            {
                aiCandidates.Add(candidate);
            }
        }

        var aiDecisions = new Dictionary<(EmailProviderKind Provider, string MessageId), EmailImportanceDecision>();
        if (config.UseAiClassification && aiCandidates.Count > 0)
        {
            try
            {
                var classified = await classifier.ClassifyAsync(
                    aiCandidates,
                    config.VipSenders,
                    config.ImportantKeywords,
                    cancellationToken);
                foreach (var decision in classified)
                {
                    aiDecisions[(decision.Provider, decision.MessageId)] = decision;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                warnings.Add("AI 重要性识别暂时不可用，本次已自动回退为规则引擎判断。");
            }
        }

        var resolved = new List<(EmailImportanceCandidate Candidate, EmailImportanceDecision Decision)>(unseenCandidates.Count);
        foreach (var candidate in unseenCandidates)
        {
            var key = (candidate.Provider, candidate.MessageId);
            var heuristic = heuristicDecisions[key];
            var finalDecision = aiDecisions.TryGetValue(key, out var aiDecision)
                ? MergeDecisions(heuristic, aiDecision)
                : heuristic;
            resolved.Add((candidate, finalDecision));
        }

        var maxPerCycle = Math.Clamp(runtimeOptions.MaxNotificationsPerCycle, 1, 25);
        var importantOrdered = resolved
            .Where(item => item.Decision.Level >= EmailImportanceLevel.High)
            .OrderByDescending(item => item.Decision.Level)
            .ThenByDescending(item => item.Candidate.ReceivedAtUtc ?? string.Empty, StringComparer.Ordinal)
            .Take(maxPerCycle)
            .ToArray();

        var notifiedKeys = importantOrdered
            .Select(item => (item.Candidate.Provider, item.Candidate.MessageId))
            .ToHashSet();

        var seenRecords = resolved
            .Select(item => new EmailMonitorSeenRecord(
                item.Candidate.Provider,
                item.Candidate.MessageId,
                item.Decision.Level,
                notifiedKeys.Contains((item.Candidate.Provider, item.Candidate.MessageId)),
                item.Decision.Reason))
            .ToArray();

        var alerts = importantOrdered
            .Select(item => BuildAlertRecord(item.Candidate, item.Decision))
            .ToArray();

        var summary = alerts.Length > 0
            ? $"已巡检 {connectedProviders.Length} 个邮箱（{unseenCandidates.Count} 封新未读），发现 {alerts.Length} 封重要邮件。"
            : $"已巡检 {connectedProviders.Length} 个邮箱（{unseenCandidates.Count} 封新未读），暂无需要立即打扰的重要邮件。";
        var persistError = fetchWarnings.Count > 0 ? Truncate(string.Join(" | ", fetchWarnings), 500) : null;

        var createdNotificationIds = await store.PersistScanOutcomeAsync(
            userId,
            checkedAtMs,
            summary,
            persistError,
            seenRecords,
            alerts,
            cancellationToken);

        var alertItems = alerts
            .Select(alert => new ImportantEmailAlertItem(
                ToProviderValue(alert.Provider),
                alert.MessageId,
                alert.Subject,
                alert.From,
                alert.ReceivedAtUtc,
                alert.Level.ToString().ToLowerInvariant(),
                alert.Reason,
                createdNotificationIds.TryGetValue(alert.DedupKey, out var notificationId)
                    ? notificationId
                    : null))
            .ToArray();

        return new RunEmailMonitorResponse(
            connectedProviders.Length,
            scannedCount,
            unseenCandidates.Count,
            alerts.Length,
            createdNotificationIds.Count,
            checkedAtMs,
            summary,
            warnings,
            alertItems);
    }

    internal static EmailImportanceDecision EvaluateHeuristic(
        EmailImportanceCandidate candidate,
        IReadOnlyList<string> vipSenders,
        IReadOnlyList<string> importantKeywords)
    {
        var fromLower = (candidate.From ?? string.Empty).ToLowerInvariant();
        var subjectAndSnippetLower = $"{candidate.Subject} {candidate.Snippet}".ToLowerInvariant();

        foreach (var vip in vipSenders)
        {
            if (fromLower.Contains(vip.ToLowerInvariant(), StringComparison.Ordinal))
            {
                return new EmailImportanceDecision(
                    candidate.Provider,
                    candidate.MessageId,
                    EmailImportanceLevel.Urgent,
                    $"命中 VIP 发件人规则（{vip}）");
            }
        }

        foreach (var keyword in importantKeywords)
        {
            if (subjectAndSnippetLower.Contains(keyword.ToLowerInvariant(), StringComparison.Ordinal))
            {
                return new EmailImportanceDecision(
                    candidate.Provider,
                    candidate.MessageId,
                    EmailImportanceLevel.High,
                    $"命中关键词规则（{keyword}）");
            }
        }

        if (LowPrioritySignals.Any(signal =>
                subjectAndSnippetLower.Contains(signal, StringComparison.Ordinal)
                || fromLower.Contains(signal, StringComparison.Ordinal)))
        {
            return new EmailImportanceDecision(
                candidate.Provider,
                candidate.MessageId,
                EmailImportanceLevel.Low,
                "疑似自动化通知或营销/退订邮件");
        }

        var matchedSignal = HighPrioritySignals.FirstOrDefault(signal =>
            subjectAndSnippetLower.Contains(signal, StringComparison.Ordinal));
        if (matchedSignal is not null)
        {
            return new EmailImportanceDecision(
                candidate.Provider,
                candidate.MessageId,
                EmailImportanceLevel.High,
                $"包含重要关键词（{matchedSignal}）");
        }

        return new EmailImportanceDecision(
            candidate.Provider,
            candidate.MessageId,
            EmailImportanceLevel.Normal,
            "常规未读邮件");
    }

    private static EmailImportanceDecision MergeDecisions(
        EmailImportanceDecision heuristic,
        EmailImportanceDecision ai)
    {
        if (heuristic.Level == EmailImportanceLevel.Urgent)
        {
            return heuristic;
        }

        // Custom keyword matches stay at least High unless AI elevates to Urgent.
        if (heuristic.Level == EmailImportanceLevel.High
            && heuristic.Reason.StartsWith("命中关键词规则", StringComparison.Ordinal)
            && ai.Level < EmailImportanceLevel.High)
        {
            return heuristic;
        }

        return ai;
    }

    private static EmailMonitorAlertRecord BuildAlertRecord(
        EmailImportanceCandidate candidate,
        EmailImportanceDecision decision)
    {
        var providerLabel = candidate.Provider == EmailProviderKind.Outlook ? "Outlook" : "Gmail";
        var levelTag = decision.Level == EmailImportanceLevel.Urgent ? "紧急邮件" : "重要邮件";
        var subject = string.IsNullOrWhiteSpace(candidate.Subject) ? "(无主题)" : candidate.Subject;
        var title = $"[{levelTag}] {providerLabel}：{Truncate(subject, 80)}";

        var bodyParts = new List<string>
        {
            $"发件人：{candidate.From}",
            $"判断：{decision.Reason}"
        };
        if (!string.IsNullOrWhiteSpace(candidate.Snippet))
        {
            bodyParts.Add($"摘要：{Truncate(candidate.Snippet, 180)}");
        }

        var providerSlug = candidate.Provider == EmailProviderKind.Outlook ? "outlook" : "gmail";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(candidate.MessageId)));
        var dedupKey = $"email-important:{providerSlug}:{hash[..24]}";

        return new EmailMonitorAlertRecord(
            candidate.Provider,
            candidate.MessageId,
            subject,
            candidate.From,
            candidate.ReceivedAtUtc,
            decision.Level,
            decision.Reason,
            title,
            string.Join("\n", bodyParts),
            dedupKey);
    }

    private static bool IsWithinLookback(string? receivedAtUtc, DateTimeOffset cutoff)
    {
        if (string.IsNullOrWhiteSpace(receivedAtUtc))
        {
            return true;
        }

        return !DateTimeOffset.TryParse(
                   receivedAtUtc,
                   CultureInfo.InvariantCulture,
                   DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                   out var parsed)
               || parsed >= cutoff;
    }

    private static string[] NormalizeRuleList(IReadOnlyList<string>? values)
    {
        if (values is null || values.Count == 0)
        {
            return Array.Empty<string>();
        }

        return values
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .Select(item => Truncate(item.Trim(), 120))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(50)
            .ToArray();
    }

    private static EmailMonitorSettingsResponse ToResponse(EmailMonitorConfig config, int connectedAccountCount) =>
        new(
            config.Enabled,
            config.IntervalMinutes,
            config.MaxEmailsPerCheck,
            config.UseAiClassification,
            config.VipSenders,
            config.ImportantKeywords,
            config.LastCheckedAtMs,
            config.LastSummary,
            config.LastError,
            connectedAccountCount,
            config.AutoMarkReadOnList);

    private static EmailProviderValue ToProviderValue(EmailProviderKind provider) =>
        provider == EmailProviderKind.Outlook ? EmailProviderValue.Outlook : EmailProviderValue.Gmail;

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : $"{value[..(maxLength - 1)]}…";
}
