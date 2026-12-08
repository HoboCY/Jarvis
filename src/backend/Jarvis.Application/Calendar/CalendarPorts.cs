using Jarvis.Application.Email;

namespace Jarvis.Application.Calendar;

public sealed record CalendarEventItem(
    EmailProviderKind Provider,
    string EventId,
    string Title,
    DateTimeOffset StartUtc,
    DateTimeOffset EndUtc,
    bool IsAllDay,
    string? Location,
    string? Organizer,
    string? WebLink,
    string? BodyPreview);

public sealed record CreateCalendarEventRequest(
    EmailProviderKind Provider,
    string Title,
    DateTimeOffset StartUtc,
    DateTimeOffset EndUtc,
    string? Location = null,
    string? Description = null,
    IReadOnlyList<string>? Attendees = null,
    string? TimeZone = null);

public sealed record CalendarCreateResult(
    bool Succeeded,
    string? EventId,
    string? WebLink,
    string Summary,
    string? Warning = null);

public sealed record CalendarFreeSlot(
    DateTimeOffset Start,
    DateTimeOffset End,
    int DurationMinutes);

public interface ICalendarProviderClient
{
    EmailProviderKind Provider { get; }

    Task<(IReadOnlyList<CalendarEventItem> Events, string? Warning)> ListEventsAsync(
        Guid userId,
        DateTimeOffset startUtc,
        DateTimeOffset endUtc,
        int maxResults,
        CancellationToken cancellationToken);

    Task<CalendarCreateResult> CreateEventAsync(
        Guid userId,
        CreateCalendarEventRequest request,
        CancellationToken cancellationToken);
}
