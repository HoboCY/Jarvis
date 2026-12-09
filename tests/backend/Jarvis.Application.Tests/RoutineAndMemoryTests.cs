using Jarvis.Application.Actions;
using Jarvis.Application.Calendar;
using Jarvis.Application.Email;
using Jarvis.Application.Memory;
using Jarvis.Application.Reminders;
using Jarvis.Application.Routines;
using Jarvis.Contracts;
using Jarvis.Domain.Actions;
using Jarvis.Domain.Notifications;
using Jarvis.Domain.Reminders;
using Jarvis.Domain.Routines;
using Xunit;

namespace Jarvis.Application.Tests;

public sealed class RoutineAndMemoryTests
{
    [Fact]
    public async Task RoutineServiceDailyBriefingAggregatesAllSourcesWithoutMarkingEmailsRead()
    {
        var userId = Guid.CreateVersion7();
        var now = new DateTimeOffset(2030, 1, 10, 9, 0, 0, TimeSpan.FromHours(8));
        var clock = new FixedTimeProvider(now);

        var routineStore = new InMemoryRoutineStore();
        var calClient = new StubCalendarClient(new CalendarEventItem(
            EmailProviderKind.Outlook, "e1", "Morning Standup",
            now.AddHours(1).ToUniversalTime(), now.AddHours(2).ToUniversalTime(),
            false, null, null, null, null));
        var reminderStore = new InMemoryReminderStore();
        await reminderStore.SaveAsync(Reminder.Create(
            Guid.CreateVersion7(), userId, "DMIT 续费", null, now.AddDays(1).ToUnixTimeMilliseconds(), "email", "dmit:1", now.ToUnixTimeMilliseconds()),
            isNew: true, CancellationToken.None);
        var emailClient = new StubEmailClient();
        var actionStore = new InMemoryActionStore();

        var service = new RoutineService(
            routineStore,
            new CalendarToolService([calClient], clock),
            new ReminderService(reminderStore, clock),
            new EmailToolService([emailClient]),
            new ExternalActionService(actionStore, [], clock),
            new StubPromptExecutor(),
            clock);

        var created = await service.CreateAsync(userId, new UpsertScheduledRoutineRequest(
            Name: "晨间简报",
            ActionKind: "dailyBriefing",
            ScheduleKind: "daily",
            HourOfDay: 9,
            MinuteOfHour: 0), CancellationToken.None);
        Assert.Equal(RoutineOperationStatus.Succeeded, created.Status);

        var run = await service.RunNowAsync(userId, created.Value!.Id, CancellationToken.None);
        Assert.Equal(RoutineOperationStatus.Succeeded, run.Status);
        Assert.True(run.Value!.Succeeded);
        Assert.Contains("Morning Standup", run.Value.Summary);
        Assert.Contains("DMIT 续费", run.Value.Summary);
        Assert.Contains("Invoice Due", run.Value.Summary);
        Assert.Equal(0, emailClient.MarkReadCalls);
        Assert.Single(routineStore.Notifications);
    }

    [Fact]
    public async Task MemoryServiceListActiveFiltersByQuery()
    {
        var userId = Guid.CreateVersion7();
        var store = new StubMemoryStore([
            new MemoryFactContextItem("email.vip_senders", "boss@company.com", false, 1, Guid.NewGuid()),
            new MemoryFactContextItem("coffee.preference", "oat latte", false, 1, Guid.NewGuid())
        ]);
        var service = new MemoryService(store);

        var all = await service.ListActiveAsync(userId, null, 50, CancellationToken.None);
        Assert.Equal(2, all.Items.Count);

        var filtered = await service.ListActiveAsync(userId, "vip", 50, CancellationToken.None);
        var item = Assert.Single(filtered.Items);
        Assert.Equal("email.vip_senders", item.Key);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class InMemoryRoutineStore : IRoutineStore
    {
        public List<ScheduledRoutine> Items { get; } = [];
        public List<Notification> Notifications { get; } = [];

        public Task<IReadOnlyList<ScheduledRoutine>> ListAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ScheduledRoutine>>(Items.Where(r => r.UserId == userId).ToArray());

        public Task<ScheduledRoutine?> GetAsync(Guid userId, Guid routineId, CancellationToken cancellationToken) =>
            Task.FromResult(Items.SingleOrDefault(r => r.UserId == userId && r.Id == routineId));

        public Task<ScheduledRoutine?> FindByNameAsync(Guid userId, string name, CancellationToken cancellationToken) =>
            Task.FromResult(Items.SingleOrDefault(r => r.UserId == userId && r.Name == name));

        public Task<IReadOnlyList<ScheduledRoutine>> ListDueEnabledAsync(long nowMs, int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ScheduledRoutine>>(Items.Where(r => r.Enabled && r.NextRunAtMs <= nowMs).Take(limit).ToArray());

        public Task AddAsync(ScheduledRoutine routine, CancellationToken cancellationToken)
        {
            Items.Add(routine);
            return Task.CompletedTask;
        }

        public Task UpdateAsync(ScheduledRoutine routine, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<bool> DeleteAsync(Guid userId, Guid routineId, CancellationToken cancellationToken) =>
            Task.FromResult(Items.RemoveAll(r => r.UserId == userId && r.Id == routineId) > 0);

        public Task RecordRunWithNotificationAsync(ScheduledRoutine routine, Notification? notification, CancellationToken cancellationToken)
        {
            if (notification is not null)
            {
                Notifications.Add(notification);
            }
            return Task.CompletedTask;
        }
    }

    private sealed class StubCalendarClient(CalendarEventItem ev) : ICalendarProviderClient
    {
        public EmailProviderKind Provider => EmailProviderKind.Outlook;
        public Task<(IReadOnlyList<CalendarEventItem> Events, string? Warning)> ListEventsAsync(Guid userId, DateTimeOffset startUtc, DateTimeOffset endUtc, int maxResults, CancellationToken cancellationToken) =>
            Task.FromResult<(IReadOnlyList<CalendarEventItem>, string?)>(([ev], null));
        public Task<CalendarCreateResult> CreateEventAsync(Guid userId, CreateCalendarEventRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class InMemoryReminderStore : IReminderStore
    {
        private readonly List<Reminder> items = [];
        public Task<string?> GetUserTimeZoneAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult<string?>("Asia/Shanghai");
        public Task<Reminder?> FindByIdAsync(Guid userId, Guid reminderId, CancellationToken cancellationToken) =>
            Task.FromResult(items.SingleOrDefault(r => r.UserId == userId && r.Id == reminderId));
        public Task<Reminder?> FindBySourceRefAsync(Guid userId, string sourceRef, CancellationToken cancellationToken) =>
            Task.FromResult(items.SingleOrDefault(r => r.UserId == userId && r.SourceRef == sourceRef));
        public Task<IReadOnlyList<Reminder>> ListAsync(Guid userId, bool includeCompleted, int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Reminder>>(items.Where(r => r.UserId == userId && (includeCompleted || r.Status == ReminderStatus.Pending)).Take(limit).ToArray());
        public Task SaveAsync(Reminder reminder, bool isNew, CancellationToken cancellationToken)
        {
            if (isNew) items.Add(reminder);
            return Task.CompletedTask;
        }
        public Task<IReadOnlyList<Reminder>> ListPendingWithDueDateAsync(int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Reminder>>([]);
        public Task<bool> RecordDueNotificationAsync(Guid reminderId, ReminderStage stage, NotificationSeverity severity, string title, string body, string dedupKey, long nowMs, CancellationToken cancellationToken) =>
            Task.FromResult(false);
    }

    private sealed class StubEmailClient : IEmailProviderClient
    {
        public int MarkReadCalls { get; private set; }
        public EmailProviderKind Provider => EmailProviderKind.Gmail;
        public Task<EmailAccountStatus> GetStatusAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult(new EmailAccountStatus(EmailProviderKind.Gmail, "g1", true, "me@gmail.com"));
        public Task<IReadOnlyList<EmailMessageSummary>> ListMessagesAsync(Guid userId, EmailSearchQuery query, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<EmailMessageSummary>>([
                new EmailMessageSummary(EmailProviderKind.Gmail, "m1", null, "Invoice Due", "billing@host.com", "2030-01-10T00:00:00Z", false, [], "Pay now")
            ]);
        public Task<EmailMessageDetail?> GetMessageAsync(Guid userId, string messageId, CancellationToken cancellationToken) =>
            Task.FromResult<EmailMessageDetail?>(null);
        public Task<EmailMarkReadResult> MarkMessagesReadAsync(Guid userId, IReadOnlyList<string> messageIds, CancellationToken cancellationToken)
        {
            MarkReadCalls++;
            return Task.FromResult(new EmailMarkReadResult(EmailProviderKind.Gmail, 0, 0, []));
        }
    }

    private sealed class InMemoryActionStore : IExternalActionStore
    {
        public Task<IReadOnlyList<ExternalActionProposal>> ListAsync(Guid userId, ExternalActionStatus? status, int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ExternalActionProposal>>([]);
        public Task<ExternalActionProposal?> GetAsync(Guid userId, Guid actionId, CancellationToken cancellationToken) =>
            Task.FromResult<ExternalActionProposal?>(null);
        public Task AddWithNotificationAsync(ExternalActionProposal proposal, Notification notification, CancellationToken cancellationToken) =>
            Task.CompletedTask;
        public Task UpdateAsync(ExternalActionProposal proposal, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    private sealed class StubPromptExecutor : IRoutinePromptExecutor
    {
        public Task<(bool Succeeded, string Output, string? Error)> ExecutePromptAsync(Guid userId, Guid? targetConversationId, string prompt, CancellationToken cancellationToken) =>
            Task.FromResult<(bool, string, string?)>((true, "Executed: " + prompt, null));
    }

    private sealed class StubMemoryStore(IReadOnlyList<MemoryFactContextItem> items) : IMemoryStore
    {
        public Task<MemoryOperation<MemoryFactSaveResponse>> SaveAsync(Guid userId, string idempotencyKey, string requestHash, CreateMemoryFactRequest request, bool allowSensitive, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<MemoryOperation<MemoryFactRetractResponse>> RetractAsync(Guid userId, Guid memoryId, string idempotencyKey, string requestHash, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<MemoryFactContextItem>> GetActiveForContextAsync(Guid userId, CancellationToken cancellationToken, int maxItems = 100) =>
            Task.FromResult(items);
        public Task<IReadOnlyList<MemoryFactContextItem>> GetRelevantForContextAsync(Guid userId, string? queryText, ReadOnlyMemory<float>? queryEmbedding, string? embeddingModel, CancellationToken cancellationToken, int maxItems = 100) =>
            Task.FromResult(items);
        public Task<bool> HasEmbeddedActiveFactsAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult(false);
        public Task<IReadOnlyList<(Guid Id, string Key, string Value)>> ListActiveMissingEmbeddingAsync(Guid userId, int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<(Guid Id, string Key, string Value)>>([]);
        public Task UpdateEmbeddingsAsync(IReadOnlyList<(Guid Id, byte[] EmbeddingBytes, string Model, int Dimensions)> updates, CancellationToken cancellationToken) =>
            Task.CompletedTask;
        public Task<(int ActiveCount, int EmbeddedCount)> GetEmbeddingCountsAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult((items.Count, 0));
    }
}
