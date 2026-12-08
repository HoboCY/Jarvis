using System.Globalization;
using Jarvis.Application.Email;

namespace Jarvis.Application.Calendar;

public sealed record CalendarListResult(
    IReadOnlyList<CalendarEventItem> Events,
    IReadOnlyList<string> Warnings);

public sealed record CalendarFreeSlotsResult(
    DateTimeOffset WindowStart,
    DateTimeOffset WindowEnd,
    IReadOnlyList<CalendarFreeSlot> Slots,
    IReadOnlyList<string> Warnings);

public sealed class CalendarToolService(
    IEnumerable<ICalendarProviderClient> providers,
    TimeProvider timeProvider)
{
    private static readonly TimeSpan DefaultLocalOffset = TimeSpan.FromHours(8);
    private readonly ICalendarProviderClient[] providers = providers.ToArray();

    public async Task<CalendarListResult> ListEventsAsync(
        Guid userId,
        EmailProviderKind? providerFilter,
        string? startIso,
        string? endIso,
        int maxResults,
        CancellationToken cancellationToken)
    {
        var (startUtc, endUtc, parseError) = ResolveWindow(startIso, endIso);
        if (parseError is not null)
        {
            return new CalendarListResult([], [parseError]);
        }

        var boundedMax = Math.Clamp(maxResults <= 0 ? 25 : maxResults, 1, 50);
        var targets = providers
            .Where(p => providerFilter is null || p.Provider == providerFilter.Value)
            .ToArray();

        if (targets.Length == 0)
        {
            return new CalendarListResult([], ["No matching calendar provider is registered."]);
        }

        var results = await Task.WhenAll(targets.Select(async client =>
        {
            try
            {
                return await client.ListEventsAsync(userId, startUtc, endUtc, boundedMax, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                return ((IReadOnlyList<CalendarEventItem> Events, string? Warning))([], $"Failed to query {client.Provider} calendar ({ex.GetType().Name}).");
            }
        }));

        var events = results
            .SelectMany(r => r.Events)
            .OrderBy(e => e.StartUtc)
            .Take(boundedMax)
            .ToArray();

        var warnings = results
            .Select(r => r.Warning)
            .Where(w => !string.IsNullOrWhiteSpace(w))
            .Select(w => w!)
            .ToArray();

        return new CalendarListResult(events, warnings);
    }

    public async Task<CalendarFreeSlotsResult> FindFreeSlotsAsync(
        Guid userId,
        string? dateIso,
        int durationMinutes,
        int workStartHour,
        int workEndHour,
        CancellationToken cancellationToken)
    {
        var boundedDuration = Math.Clamp(durationMinutes <= 0 ? 60 : durationMinutes, 15, 480);
        var startHour = Math.Clamp(workStartHour, 0, 22);
        var endHour = Math.Clamp(workEndHour, startHour + 1, 24);

        var localNow = timeProvider.GetUtcNow().ToOffset(DefaultLocalOffset);
        DateOnly targetDate;
        if (string.IsNullOrWhiteSpace(dateIso))
        {
            targetDate = DateOnly.FromDateTime(localNow.Date);
        }
        else if (DateOnly.TryParseExact(dateIso.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDate))
        {
            targetDate = parsedDate;
        }
        else if (DateTimeOffset.TryParse(dateIso.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsedDto))
        {
            targetDate = DateOnly.FromDateTime(parsedDto.ToOffset(DefaultLocalOffset).Date);
        }
        else
        {
            var fallbackStart = new DateTimeOffset(localNow.Year, localNow.Month, localNow.Day, startHour, 0, 0, DefaultLocalOffset);
            return new CalendarFreeSlotsResult(fallbackStart, fallbackStart, [], [$"Invalid date '{dateIso}'. Use YYYY-MM-DD."]);
        }

        var windowStart = new DateTimeOffset(targetDate.Year, targetDate.Month, targetDate.Day, startHour, 0, 0, DefaultLocalOffset);
        var windowEnd = endHour == 24
            ? new DateTimeOffset(targetDate.Year, targetDate.Month, targetDate.Day, 0, 0, 0, DefaultLocalOffset).AddDays(1)
            : new DateTimeOffset(targetDate.Year, targetDate.Month, targetDate.Day, endHour, 0, 0, DefaultLocalOffset);

        var listResult = await ListEventsAsync(
            userId,
            providerFilter: null,
            startIso: windowStart.ToString("O", CultureInfo.InvariantCulture),
            endIso: windowEnd.ToString("O", CultureInfo.InvariantCulture),
            maxResults: 50,
            cancellationToken);

        var busyIntervals = listResult.Events
            .Where(e => !e.IsAllDay && e.EndUtc > windowStart && e.StartUtc < windowEnd)
            .Select(e => (
                Start: e.StartUtc < windowStart ? windowStart : e.StartUtc.ToOffset(DefaultLocalOffset),
                End: e.EndUtc > windowEnd ? windowEnd : e.EndUtc.ToOffset(DefaultLocalOffset)))
            .OrderBy(interval => interval.Start)
            .ToList();

        var mergedBusy = new List<(DateTimeOffset Start, DateTimeOffset End)>();
        foreach (var interval in busyIntervals)
        {
            if (mergedBusy.Count == 0 || interval.Start > mergedBusy[^1].End)
            {
                mergedBusy.Add(interval);
            }
            else if (interval.End > mergedBusy[^1].End)
            {
                mergedBusy[^1] = (mergedBusy[^1].Start, interval.End);
            }
        }

        var slots = new List<CalendarFreeSlot>();
        var cursor = windowStart;
        foreach (var busy in mergedBusy)
        {
            if (busy.Start > cursor)
            {
                var mins = (int)(busy.Start - cursor).TotalMinutes;
                if (mins >= boundedDuration)
                {
                    slots.Add(new CalendarFreeSlot(cursor, busy.Start, mins));
                }
            }

            if (busy.End > cursor)
            {
                cursor = busy.End;
            }
        }

        if (windowEnd > cursor)
        {
            var mins = (int)(windowEnd - cursor).TotalMinutes;
            if (mins >= boundedDuration)
            {
                slots.Add(new CalendarFreeSlot(cursor, windowEnd, mins));
            }
        }

        return new CalendarFreeSlotsResult(windowStart, windowEnd, slots, listResult.Warnings);
    }

    public Task<CalendarCreateResult> CreateApprovedEventAsync(
        Guid userId,
        CreateCalendarEventRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var client = providers.FirstOrDefault(p => p.Provider == request.Provider);
        if (client is null)
        {
            return Task.FromResult(new CalendarCreateResult(
                false,
                null,
                null,
                string.Empty,
                $"No calendar provider registered for {request.Provider}."));
        }

        return client.CreateEventAsync(userId, request, cancellationToken);
    }

    private (DateTimeOffset StartUtc, DateTimeOffset EndUtc, string? Error) ResolveWindow(string? startIso, string? endIso)
    {
        var localNow = timeProvider.GetUtcNow().ToOffset(DefaultLocalOffset);
        DateTimeOffset start;
        if (string.IsNullOrWhiteSpace(startIso))
        {
            start = new DateTimeOffset(localNow.Year, localNow.Month, localNow.Day, 0, 0, 0, DefaultLocalOffset);
        }
        else if (!TryParseDateTime(startIso, isEnd: false, out start))
        {
            return (default, default, $"Invalid start time '{startIso}'. Use YYYY-MM-DD or ISO-8601.");
        }

        DateTimeOffset end;
        if (string.IsNullOrWhiteSpace(endIso))
        {
            end = start.AddDays(7);
        }
        else if (!TryParseDateTime(endIso, isEnd: true, out end))
        {
            return (default, default, $"Invalid end time '{endIso}'. Use YYYY-MM-DD or ISO-8601.");
        }

        if (end <= start)
        {
            end = start.AddDays(1);
        }

        return (start.ToUniversalTime(), end.ToUniversalTime(), null);
    }

    private static bool TryParseDateTime(string raw, bool isEnd, out DateTimeOffset result)
    {
        var trimmed = raw.Trim();
        if (DateOnly.TryParseExact(trimmed, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dateOnly))
        {
            var baseDt = new DateTimeOffset(dateOnly.Year, dateOnly.Month, dateOnly.Day, 0, 0, 0, DefaultLocalOffset);
            result = isEnd ? baseDt.AddDays(1) : baseDt;
            return true;
        }

        if (DateTimeOffset.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto))
        {
            result = dto;
            return true;
        }

        if (DateTime.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
        {
            result = new DateTimeOffset(dt, DefaultLocalOffset);
            return true;
        }

        result = default;
        return false;
    }
}
