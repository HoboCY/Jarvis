using Jarvis.Application.Actions;
using Jarvis.Application.Calendar;
using Jarvis.Application.Email;
using Jarvis.Domain.Actions;
using Jarvis.Domain.Notifications;
using Xunit;

namespace Jarvis.Application.Tests;

public sealed class CalendarAndActionsTests
{
    [Fact]
    public async Task FindFreeSlotsMergesOverlappingBusyEventsAndFiltersByDuration()
    {
        var userId = Guid.CreateVersion7();
        var offset = TimeSpan.FromHours(8);
        var provider = new StubCalendarProvider(EmailProviderKind.Outlook, [
            new CalendarEventItem(
                EmailProviderKind.Outlook,
                "e1",
                "Standup",
                new DateTimeOffset(2030, 1, 10, 9, 30, 0, offset).ToUniversalTime(),
                new DateTimeOffset(2030, 1, 10, 10, 30, 0, offset).ToUniversalTime(),
                IsAllDay: false,
                null, null, null, null),
            new CalendarEventItem(
                EmailProviderKind.Outlook,
                "e2",
                "Sync",
                new DateTimeOffset(2030, 1, 10, 10, 15, 0, offset).ToUniversalTime(),
                new DateTimeOffset(2030, 1, 10, 11, 30, 0, offset).ToUniversalTime(),
                IsAllDay: false,
                null, null, null, null),
            new CalendarEventItem(
                EmailProviderKind.Outlook,
                "e3",
                "All Day Holiday",
                new DateTimeOffset(2030, 1, 10, 0, 0, 0, offset).ToUniversalTime(),
                new DateTimeOffset(2030, 1, 11, 0, 0, 0, offset).ToUniversalTime(),
                IsAllDay: true,
                null, null, null, null)
        ]);

        var service = new CalendarToolService([provider], TimeProvider.System);
        var result = await service.FindFreeSlotsAsync(userId, "2030-01-10", durationMinutes: 60, workStartHour: 9, workEndHour: 18, CancellationToken.None);

        // 09:00-09:30 is only 30m (< 60m) so filtered out; 11:30-18:00 (390m) remains.
        var slot = Assert.Single(result.Slots);
        Assert.Equal(new DateTimeOffset(2030, 1, 10, 11, 30, 0, offset), slot.Start);
        Assert.Equal(new DateTimeOffset(2030, 1, 10, 18, 0, 0, offset), slot.End);
        Assert.Equal(390, slot.DurationMinutes);
    }

    [Fact]
    public async Task ExternalActionServiceEnforcesCrossTurnGuardAndExecutesOnNextTurn()
    {
        var userId = Guid.CreateVersion7();
        var store = new InMemoryActionStore();
        var executor = new StubActionExecutor();
        var service = new ExternalActionService(store, [executor], TimeProvider.System);

        var created = await service.CreateProposalAsync(
            userId,
            Guid.CreateVersion7(),
            "email.archive",
            "outlook",
            "Archive 1 email",
            "{}",
            "turn-same",
            CancellationToken.None);

        Assert.Equal("pending", created.Status);
        Assert.Single(store.Notifications);

        // Same turn approval is blocked.
        var sameTurn = await service.ApproveAndExecuteAsync(userId, created.Id, "turn-same", CancellationToken.None);
        Assert.Equal(ExternalActionOperationStatus.Invalid, sameTurn.Status);
        Assert.Equal(0, executor.Calls);

        // Follow-up turn (or UI approval with null turn key) executes.
        var nextTurn = await service.ApproveAndExecuteAsync(userId, created.Id, "turn-next", CancellationToken.None);
        Assert.Equal(ExternalActionOperationStatus.Succeeded, nextTurn.Status);
        Assert.Equal("succeeded", nextTurn.Value!.Status);
        Assert.Equal(1, executor.Calls);
    }

    private sealed class StubCalendarProvider(EmailProviderKind provider, IReadOnlyList<CalendarEventItem> events) : ICalendarProviderClient
    {
        public EmailProviderKind Provider => provider;

        public Task<(IReadOnlyList<CalendarEventItem> Events, string? Warning)> ListEventsAsync(
            Guid userId, DateTimeOffset startUtc, DateTimeOffset endUtc, int maxResults, CancellationToken cancellationToken) =>
            Task.FromResult<(IReadOnlyList<CalendarEventItem>, string?)>((events, null));

        public Task<CalendarCreateResult> CreateEventAsync(
            Guid userId, CreateCalendarEventRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(new CalendarCreateResult(true, "evt-1", null, "Created"));
    }

    private sealed class InMemoryActionStore : IExternalActionStore
    {
        public List<ExternalActionProposal> Proposals { get; } = [];
        public List<Notification> Notifications { get; } = [];

        public Task<IReadOnlyList<ExternalActionProposal>> ListAsync(Guid userId, ExternalActionStatus? status, int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ExternalActionProposal>>(
                Proposals.Where(p => p.UserId == userId && (status is null || p.Status == status.Value)).Take(limit).ToArray());

        public Task<ExternalActionProposal?> GetAsync(Guid userId, Guid actionId, CancellationToken cancellationToken) =>
            Task.FromResult(Proposals.SingleOrDefault(p => p.UserId == userId && p.Id == actionId));

        public Task AddWithNotificationAsync(ExternalActionProposal proposal, Notification notification, CancellationToken cancellationToken)
        {
            Proposals.Add(proposal);
            Notifications.Add(notification);
            return Task.CompletedTask;
        }

        public Task UpdateAsync(ExternalActionProposal proposal, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class StubActionExecutor : IExternalActionExecutor
    {
        public int Calls { get; private set; }
        public bool CanExecute(string actionKind) => actionKind == "email.archive";
        public Task<ExternalActionExecutionResult> ExecuteAsync(ExternalActionProposal proposal, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new ExternalActionExecutionResult(true, "Archived"));
        }
    }
}
