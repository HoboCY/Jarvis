using Jarvis.Application.Reminders;
using Jarvis.Contracts;
using Jarvis.Domain.Notifications;
using Jarvis.Domain.Reminders;
using Xunit;

namespace Jarvis.Application.Tests;

public sealed class ReminderServiceTests
{
    [Fact]
    public void ResolveCurrentStageFollowsDeadlineWindowsAndGracePeriod()
    {
        var dueAt = new DateTimeOffset(2030, 1, 10, 9, 0, 0, TimeSpan.FromHours(8)).ToUnixTimeMilliseconds();

        Assert.Equal(
            ReminderStage.None,
            ReminderSchedule.ResolveCurrentStage(dueAt, dueAt - ReminderSchedule.ThreeDaysMs - 1));
        Assert.Equal(
            ReminderStage.ThreeDaysBefore,
            ReminderSchedule.ResolveCurrentStage(dueAt, dueAt - ReminderSchedule.ThreeDaysMs));
        Assert.Equal(
            ReminderStage.ThreeDaysBefore,
            ReminderSchedule.ResolveCurrentStage(dueAt, dueAt - ReminderSchedule.OneDayMs - 1));
        Assert.Equal(
            ReminderStage.OneDayBefore,
            ReminderSchedule.ResolveCurrentStage(dueAt, dueAt - ReminderSchedule.OneDayMs));
        Assert.Equal(
            ReminderStage.OneDayBefore,
            ReminderSchedule.ResolveCurrentStage(dueAt, dueAt - 1));
        Assert.Equal(
            ReminderStage.DueDay,
            ReminderSchedule.ResolveCurrentStage(dueAt, dueAt));
        Assert.Equal(
            ReminderStage.DueDay,
            ReminderSchedule.ResolveCurrentStage(dueAt, dueAt + ReminderSchedule.OverdueGraceMs));
        Assert.Equal(
            ReminderStage.None,
            ReminderSchedule.ResolveCurrentStage(dueAt, dueAt + ReminderSchedule.OverdueGraceMs + 1));
        Assert.Equal(
            ReminderStage.None,
            ReminderSchedule.ResolveCurrentStage(null, dueAt));
    }

    [Fact]
    public void SuppressCurrentStageSkipsImmediatePushButKeepsFutureStages()
    {
        var dueAt = new DateTimeOffset(2030, 1, 10, 9, 0, 0, TimeSpan.FromHours(8)).ToUnixTimeMilliseconds();
        var createdAt = dueAt - TimeSpan.FromHours(60).Milliseconds - (60L * 60 * 60 * 1000);
        createdAt = dueAt - (60L * 60 * 60 * 1000); // 60h before due (inside ThreeDaysBefore)

        var reminder = Reminder.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "DMIT 续费 $11.90",
            "账单 #12677694",
            dueAt,
            "email",
            "dmit:12677694",
            createdAt,
            suppressCurrentStage: true);

        Assert.Equal(ReminderStage.ThreeDaysBefore, reminder.LastReminderStage);
        Assert.Null(ReminderSchedule.ResolveNextDueStage(dueAt, createdAt + 30_000, reminder.LastReminderStage));
        Assert.Equal(
            ReminderStage.OneDayBefore,
            ReminderSchedule.ResolveNextDueStage(dueAt, dueAt - TimeSpan.FromHours(12).Ticks / TimeSpan.TicksPerMillisecond, reminder.LastReminderStage));
    }

    [Fact]
    public async Task UpsertResolvesDateOnlyInUserTimezoneDedupsAndDoesNotResurrectResolved()
    {
        var clock = new FakeClock(new DateTimeOffset(2030, 1, 1, 10, 0, 0, TimeSpan.FromHours(8)));
        var store = new InMemoryReminderStore("Asia/Shanghai");
        var service = new ReminderService(store, clock);
        var userId = Guid.NewGuid();

        var created = await service.UpsertAsync(userId, new UpsertReminderRequest(
            Title: "招行信用卡还款",
            Detail: "应还 ¥1,730.20",
            DueAt: "2030-01-10",
            SourceKind: "email",
            SourceRef: "cmb:2030-01"), CancellationToken.None);

        Assert.Equal(ReminderOperationStatus.Succeeded, created.Status);
        Assert.True(created.Value!.Created);
        Assert.False(created.Value.AlreadyResolved);
        var expectedDueMs = new DateTimeOffset(2030, 1, 10, 9, 0, 0, TimeSpan.FromHours(8)).ToUnixTimeMilliseconds();
        Assert.Equal(expectedDueMs, created.Value.Reminder.DueAtMs);

        // Second upsert with same sourceRef updates in-place rather than duplicating.
        var updated = await service.UpsertAsync(userId, new UpsertReminderRequest(
            Title: "招行信用卡还款 ¥1,730.20",
            DueAt: "2030-01-10",
            SourceKind: "email",
            SourceRef: "cmb:2030-01"), CancellationToken.None);
        Assert.False(updated.Value!.Created);
        Assert.Equal(created.Value.Reminder.Id, updated.Value.Reminder.Id);

        // Complete it -> stops due notifications and prevents re-opening via same sourceRef.
        var completed = await service.CompleteAsync(userId, created.Value.Reminder.Id, CancellationToken.None);
        Assert.Equal("completed", completed.Value!.Status);

        clock.Set(new DateTimeOffset(2030, 1, 9, 10, 0, 0, TimeSpan.FromHours(8)));
        var dueResult = await service.ProcessDueRemindersAsync(CancellationToken.None);
        Assert.Equal(0, dueResult.NotificationsCreated);

        var reopenedAttempt = await service.UpsertAsync(userId, new UpsertReminderRequest(
            Title: "招行信用卡还款",
            DueAt: "2030-01-10",
            SourceKind: "email",
            SourceRef: "cmb:2030-01"), CancellationToken.None);
        Assert.False(reopenedAttempt.Value!.Created);
        Assert.True(reopenedAttempt.Value.AlreadyResolved);
        Assert.Equal("completed", reopenedAttempt.Value.Reminder.Status);
    }

    private sealed class FakeClock(DateTimeOffset initial) : TimeProvider
    {
        private DateTimeOffset _now = initial;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Set(DateTimeOffset value) => _now = value;
    }

    private sealed class InMemoryReminderStore(string timeZone) : IReminderStore
    {
        private readonly List<Reminder> _items = [];
        private readonly HashSet<string> _dedupKeys = new(StringComparer.Ordinal);

        public Task<string?> GetUserTimeZoneAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult<string?>(timeZone);

        public Task<Reminder?> FindBySourceRefAsync(Guid userId, string sourceRef, CancellationToken cancellationToken) =>
            Task.FromResult(_items.SingleOrDefault(item => item.UserId == userId && item.SourceRef == sourceRef));

        public Task<Reminder?> FindByIdAsync(Guid userId, Guid reminderId, CancellationToken cancellationToken) =>
            Task.FromResult(_items.SingleOrDefault(item => item.UserId == userId && item.Id == reminderId));

        public Task<IReadOnlyList<Reminder>> ListAsync(Guid userId, bool includeCompleted, int limit, CancellationToken cancellationToken)
        {
            IReadOnlyList<Reminder> result = _items
                .Where(item => item.UserId == userId && (includeCompleted || item.Status == ReminderStatus.Pending))
                .Take(limit)
                .ToList();
            return Task.FromResult(result);
        }

        public Task SaveAsync(Reminder reminder, bool isNew, CancellationToken cancellationToken)
        {
            if (isNew)
            {
                _items.Add(reminder);
            }

            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<Reminder>> ListPendingWithDueDateAsync(int limit, CancellationToken cancellationToken)
        {
            IReadOnlyList<Reminder> result = _items
                .Where(item => item.Status == ReminderStatus.Pending && item.DueAtMs.HasValue)
                .Take(limit)
                .ToList();
            return Task.FromResult(result);
        }

        public Task<bool> RecordDueNotificationAsync(
            Guid reminderId,
            ReminderStage stage,
            NotificationSeverity severity,
            string title,
            string body,
            string dedupKey,
            long nowMs,
            CancellationToken cancellationToken)
        {
            var reminder = _items.SingleOrDefault(item => item.Id == reminderId);
            if (reminder is null || !_dedupKeys.Add(dedupKey))
            {
                return Task.FromResult(false);
            }

            return Task.FromResult(reminder.MarkNotified(stage, nowMs));
        }
    }
}
