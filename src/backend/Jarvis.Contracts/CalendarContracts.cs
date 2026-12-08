namespace Jarvis.Contracts;

public sealed record CalendarEventResponse(
    string Provider,
    string EventId,
    string Title,
    string StartIso,
    string EndIso,
    bool IsAllDay,
    string? Location,
    string? Organizer,
    string? WebLink,
    string? BodyPreview);

public sealed record CalendarEventListResponse(
    IReadOnlyList<CalendarEventResponse> Events,
    IReadOnlyList<string> Warnings);
