using System.Security.Claims;
using Jarvis.Application.Reminders;
using Jarvis.Contracts;

namespace Jarvis.Api.Reminders;

public static class ReminderEndpoints
{
    public static IEndpointRouteBuilder MapReminderEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/reminders").RequireAuthorization();
        group.MapGet("", ListAsync)
            .WithName("ListReminders")
            .WithSummary("List tracked follow-up items and deadline reminders.")
            .Produces<ReminderListResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        group.MapPost("", UpsertAsync)
            .WithName("UpsertReminder")
            .WithSummary("Create or update a tracked follow-up item or deadline reminder.")
            .Produces<UpsertReminderResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        group.MapPost("/{reminderId:guid}/complete", CompleteAsync)
            .WithName("CompleteReminder")
            .WithSummary("Mark a reminder as completed so it stops notifying.")
            .Produces<ReminderItemResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);
        group.MapPost("/{reminderId:guid}/dismiss", DismissAsync)
            .WithName("DismissReminder")
            .WithSummary("Dismiss a reminder permanently so it stops notifying.")
            .Produces<ReminderItemResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);
        group.MapPost("/run-due", RunDueAsync)
            .WithName("RunDueReminders")
            .WithSummary("Evaluate pending reminders and enqueue due notifications.")
            .Produces<RunDueRemindersResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        return endpoints;
    }

    private static async Task<IResult> ListAsync(
        HttpContext httpContext,
        ReminderService service,
        bool includeCompleted = false,
        int limit = 50,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        return TypedResults.Ok(await service.ListAsync(userId, includeCompleted, limit, cancellationToken));
    }

    private static async Task<IResult> UpsertAsync(
        HttpContext httpContext,
        ReminderService service,
        UpsertReminderRequest request,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        var result = await service.UpsertAsync(userId, request, cancellationToken);
        return result.Status switch
        {
            ReminderOperationStatus.Succeeded => TypedResults.Ok(result.Value),
            ReminderOperationStatus.Invalid => Problem(StatusCodes.Status400BadRequest, "Invalid reminder request", result.Detail),
            _ => Problem(StatusCodes.Status500InternalServerError, "Unexpected result", "The reminder could not be saved.")
        };
    }

    private static async Task<IResult> CompleteAsync(
        Guid reminderId,
        HttpContext httpContext,
        ReminderService service,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        var result = await service.CompleteAsync(userId, reminderId, cancellationToken);
        return result.Status switch
        {
            ReminderOperationStatus.Succeeded => TypedResults.Ok(result.Value),
            ReminderOperationStatus.NotFound => Problem(StatusCodes.Status404NotFound, "Reminder not found", result.Detail),
            _ => Problem(StatusCodes.Status500InternalServerError, "Unexpected result", "The reminder could not be completed.")
        };
    }

    private static async Task<IResult> DismissAsync(
        Guid reminderId,
        HttpContext httpContext,
        ReminderService service,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        var result = await service.DismissAsync(userId, reminderId, cancellationToken);
        return result.Status switch
        {
            ReminderOperationStatus.Succeeded => TypedResults.Ok(result.Value),
            ReminderOperationStatus.NotFound => Problem(StatusCodes.Status404NotFound, "Reminder not found", result.Detail),
            _ => Problem(StatusCodes.Status500InternalServerError, "Unexpected result", "The reminder could not be dismissed.")
        };
    }

    private static async Task<IResult> RunDueAsync(
        HttpContext httpContext,
        ReminderService service,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out _))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        return TypedResults.Ok(await service.ProcessDueRemindersAsync(cancellationToken));
    }

    private static bool TryGetUserId(HttpContext context, out Guid userId) =>
        Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out userId);

    private static IResult Problem(int statusCode, string title, string? detail) => Results.Problem(
        statusCode: statusCode,
        title: title,
        detail: detail,
        type: $"https://httpstatuses.com/{statusCode}");
}
