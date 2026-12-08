using System.Globalization;
using System.Security.Claims;
using Jarvis.Application.Calendar;
using Jarvis.Application.Email;
using Jarvis.Contracts;

namespace Jarvis.Api.Calendar;

public static class CalendarEndpoints
{
    public static IEndpointRouteBuilder MapCalendarEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/calendar").RequireAuthorization();

        group.MapGet("/events", ListEventsAsync)
            .WithName("ListCalendarEvents")
            .WithSummary("List upcoming calendar events across connected Outlook and Google calendars.")
            .Produces<CalendarEventListResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        return endpoints;
    }

    private static async Task<IResult> ListEventsAsync(
        HttpContext httpContext,
        CalendarToolService service,
        string? provider = null,
        string? start = null,
        string? end = null,
        int maxResults = 25,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        EmailProviderKind? parsedProvider = null;
        if (!string.IsNullOrWhiteSpace(provider) && !string.Equals(provider.Trim(), "all", StringComparison.OrdinalIgnoreCase))
        {
            if (string.Equals(provider.Trim(), "outlook", StringComparison.OrdinalIgnoreCase))
            {
                parsedProvider = EmailProviderKind.Outlook;
            }
            else if (string.Equals(provider.Trim(), "gmail", StringComparison.OrdinalIgnoreCase))
            {
                parsedProvider = EmailProviderKind.Gmail;
            }
            else
            {
                return Problem(StatusCodes.Status400BadRequest, "Invalid provider", "provider must be 'outlook', 'gmail', or omitted.");
            }
        }

        var result = await service.ListEventsAsync(userId, parsedProvider, start, end, maxResults, cancellationToken);
        return TypedResults.Ok(new CalendarEventListResponse(
            result.Events.Select(e => new CalendarEventResponse(
                e.Provider.ToString().ToLowerInvariant(),
                e.EventId,
                e.Title,
                e.StartUtc.ToString("O", CultureInfo.InvariantCulture),
                e.EndUtc.ToString("O", CultureInfo.InvariantCulture),
                e.IsAllDay,
                e.Location,
                e.Organizer,
                e.WebLink,
                e.BodyPreview)).ToArray(),
            result.Warnings));
    }

    private static bool TryGetUserId(HttpContext context, out Guid userId) =>
        Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out userId);

    private static IResult Problem(int statusCode, string title, string? detail) => Results.Problem(
        statusCode: statusCode,
        title: title,
        detail: detail,
        type: $"https://httpstatuses.com/{statusCode}");
}
