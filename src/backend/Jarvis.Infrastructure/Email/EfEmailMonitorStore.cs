using System.Text.Json;
using Jarvis.Application.Email;
using Jarvis.Contracts;
using Jarvis.Domain.Email;
using Jarvis.Domain.Notifications;
using Jarvis.Domain.Outbox;
using Jarvis.Infrastructure.Data;
using Jarvis.Infrastructure.Observability;
using Microsoft.EntityFrameworkCore;

namespace Jarvis.Infrastructure.Email;

public sealed class EfEmailMonitorStore(
    JarvisDbContext db,
    TimeProvider timeProvider) : IEmailMonitorStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<EmailMonitorConfig> GetOrCreateAsync(
        Guid userId,
        int defaultIntervalMinutes,
        CancellationToken cancellationToken)
    {
        var existing = await db.EmailMonitorSettings
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.UserId == userId, cancellationToken);
        if (existing is not null)
        {
            return ToConfig(existing);
        }

        var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        var created = EmailMonitorSetting.CreateDefault(userId, nowMs, defaultIntervalMinutes);
        db.EmailMonitorSettings.Add(created);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return ToConfig(created);
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            var concurrent = await db.EmailMonitorSettings
                .AsNoTracking()
                .SingleAsync(item => item.UserId == userId, cancellationToken);
            return ToConfig(concurrent);
        }
    }

    public async Task<EmailMonitorConfig> UpdateAsync(
        Guid userId,
        UpdateEmailMonitorRequest request,
        int defaultIntervalMinutes,
        CancellationToken cancellationToken)
    {
        var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        var setting = await db.EmailMonitorSettings
            .SingleOrDefaultAsync(item => item.UserId == userId, cancellationToken);
        if (setting is null)
        {
            setting = EmailMonitorSetting.CreateDefault(userId, nowMs, defaultIntervalMinutes);
            db.EmailMonitorSettings.Add(setting);
        }

        setting.UpdatePreferences(
            request.Enabled,
            request.IntervalMinutes,
            request.MaxEmailsPerCheck,
            request.UseAiClassification,
            JsonSerializer.Serialize(request.VipSenders ?? Array.Empty<string>(), JsonOptions),
            JsonSerializer.Serialize(request.ImportantKeywords ?? Array.Empty<string>(), JsonOptions),
            nowMs,
            request.AutoMarkReadOnList);

        await db.SaveChangesAsync(cancellationToken);
        return ToConfig(setting);
    }

    public async Task<IReadOnlyList<Guid>> ListDueUserIdsAsync(
        long nowMs,
        int defaultIntervalMinutes,
        CancellationToken cancellationToken)
    {
        var activeUserIds = await db.EmailConnections
            .AsNoTracking()
            .Where(connection => connection.Status == EmailConnectionStatus.Connected)
            .Select(connection => connection.UserId)
            .Distinct()
            .ToListAsync(cancellationToken);
        if (activeUserIds.Count == 0)
        {
            return Array.Empty<Guid>();
        }

        var settingsByUser = await db.EmailMonitorSettings
            .AsNoTracking()
            .Where(setting => activeUserIds.Contains(setting.UserId))
            .ToDictionaryAsync(setting => setting.UserId, cancellationToken);

        var dueUsers = new List<Guid>(activeUserIds.Count);
        foreach (var userId in activeUserIds)
        {
            if (!settingsByUser.TryGetValue(userId, out var setting))
            {
                dueUsers.Add(userId);
                continue;
            }

            if (!setting.Enabled)
            {
                continue;
            }

            var intervalMs = Math.Clamp(setting.IntervalMinutes, 1, 1440) * 60_000L;
            if (setting.LastCheckedAtMs is null || checked(nowMs - setting.LastCheckedAtMs.Value) >= intervalMs)
            {
                dueUsers.Add(userId);
            }
        }

        return dueUsers;
    }

    public async Task<HashSet<string>> GetSeenMessageKeysAsync(
        Guid userId,
        EmailProviderKind provider,
        IReadOnlyList<string> externalMessageIds,
        CancellationToken cancellationToken)
    {
        if (externalMessageIds.Count == 0)
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }

        var domainProvider = ToDomainProvider(provider);
        var normalized = externalMessageIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (normalized.Length == 0)
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }

        var seen = await db.EmailMonitorSeenMessages
            .AsNoTracking()
            .Where(item => item.UserId == userId
                && item.Provider == domainProvider
                && normalized.Contains(item.ExternalMessageId))
            .Select(item => item.ExternalMessageId)
            .ToListAsync(cancellationToken);
        return seen.ToHashSet(StringComparer.Ordinal);
    }

    public async Task<IReadOnlyDictionary<string, Guid>> PersistScanOutcomeAsync(
        Guid userId,
        long checkedAtMs,
        string summary,
        string? errorMessage,
        IReadOnlyList<EmailMonitorSeenRecord> seenRecords,
        IReadOnlyList<EmailMonitorAlertRecord> alerts,
        CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var setting = await db.EmailMonitorSettings
            .SingleOrDefaultAsync(item => item.UserId == userId, cancellationToken);
        if (setting is null)
        {
            setting = EmailMonitorSetting.CreateDefault(userId, checkedAtMs);
            db.EmailMonitorSettings.Add(setting);
        }

        if (string.IsNullOrWhiteSpace(errorMessage))
        {
            setting.RecordCheckSucceeded(checkedAtMs, summary);
        }
        else
        {
            setting.RecordCheckFailed(checkedAtMs, errorMessage);
        }

        foreach (var group in seenRecords.GroupBy(record => record.Provider))
        {
            var domainProvider = ToDomainProvider(group.Key);
            var ids = group.Select(item => item.MessageId).Distinct(StringComparer.Ordinal).ToArray();
            var existingIds = await db.EmailMonitorSeenMessages
                .AsNoTracking()
                .Where(item => item.UserId == userId
                    && item.Provider == domainProvider
                    && ids.Contains(item.ExternalMessageId))
                .Select(item => item.ExternalMessageId)
                .ToListAsync(cancellationToken);
            var existingSet = existingIds.ToHashSet(StringComparer.Ordinal);

            foreach (var record in group)
            {
                if (!existingSet.Add(record.MessageId))
                {
                    continue;
                }

                db.EmailMonitorSeenMessages.Add(EmailMonitorSeenMessage.Create(
                    Guid.CreateVersion7(),
                    userId,
                    domainProvider,
                    record.MessageId,
                    record.Level.ToString().ToLowerInvariant(),
                    record.Notified,
                    record.Reason,
                    checkedAtMs));
            }
        }

        var createdNotificationIds = new Dictionary<string, Guid>(StringComparer.Ordinal);
        if (alerts.Count > 0)
        {
            var dedupKeys = alerts.Select(alert => alert.DedupKey).Distinct(StringComparer.Ordinal).ToArray();
            var existingDedupKeys = await db.Notifications
                .AsNoTracking()
                .Where(item => item.UserId == userId && dedupKeys.Contains(item.DedupKey))
                .Select(item => item.DedupKey)
                .ToListAsync(cancellationToken);
            var existingDedupSet = existingDedupKeys.ToHashSet(StringComparer.Ordinal);

            foreach (var alert in alerts)
            {
                if (!existingDedupSet.Add(alert.DedupKey))
                {
                    continue;
                }

                var severity = alert.Level == EmailImportanceLevel.Urgent
                    ? NotificationSeverity.Warning
                    : NotificationSeverity.Info;
                var notificationId = Guid.CreateVersion7();
                var notification = Notification.Create(
                    notificationId,
                    userId,
                    conversationId: null,
                    taskId: null,
                    type: "email.important",
                    severity: severity,
                    title: alert.Title,
                    body: alert.Body,
                    dedupKey: alert.DedupKey,
                    nowMs: checkedAtMs);
                db.Notifications.Add(notification);

                var eventId = Guid.CreateVersion7();
                var outboxPayload = JsonSerializer.Serialize(new
                {
                    eventId,
                    occurredAt = checkedAtMs,
                    type = "notification.created",
                    payload = new
                    {
                        userId,
                        notificationId = notification.Id,
                        taskId = (Guid?)null,
                        conversationId = (Guid?)null,
                        type = notification.Type,
                        severity = JsonNamingPolicy.CamelCase.ConvertName(notification.Severity.ToString()),
                        title = notification.Title,
                        body = notification.Body,
                        status = "pending",
                        actionsJson = notification.ActionsJson,
                        dedupKey = notification.DedupKey,
                        entityVersion = notification.Version
                    }
                }, JsonOptions);
                db.OutboxMessages.Add(OutboxMessage.Create(eventId, "notification.created", outboxPayload, checkedAtMs));
                JarvisTelemetry.RecordOutboxEnqueued("notification.created");
                createdNotificationIds[alert.DedupKey] = notificationId;
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return createdNotificationIds;
    }

    private static EmailMonitorConfig ToConfig(EmailMonitorSetting setting) =>
        new(
            setting.UserId,
            setting.Enabled,
            setting.IntervalMinutes,
            setting.MaxEmailsPerCheck,
            setting.UseAiClassification,
            DeserializeList(setting.VipSendersJson),
            DeserializeList(setting.ImportantKeywordsJson),
            setting.LastCheckedAtMs,
            setting.LastSummary,
            setting.LastError,
            setting.AutoMarkReadOnList);

    private static string[] DeserializeList(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Array.Empty<string>();
        }

        try
        {
            return JsonSerializer.Deserialize<string[]>(json, JsonOptions) ?? Array.Empty<string>();
        }
        catch (JsonException)
        {
            return Array.Empty<string>();
        }
    }

    private static EmailProvider ToDomainProvider(EmailProviderKind provider) =>
        provider == EmailProviderKind.Outlook ? EmailProvider.Outlook : EmailProvider.Gmail;
}
