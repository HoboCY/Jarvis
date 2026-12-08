using System.Security.Claims;
using Jarvis.Application.Routines;
using Jarvis.Contracts;

namespace Jarvis.Api.Routines;

public static class RoutineEndpoints
{
    public static IEndpointRouteBuilder MapRoutineEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/routines").RequireAuthorization();

        group.MapGet("", ListAsync)
            .WithName("ListRoutines")
            .WithSummary("List configured scheduled routines and daily briefings for the authenticated user.")
            .Produces<ScheduledRoutineListResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapPost("", CreateAsync)
            .WithName("CreateRoutine")
            .WithSummary("Create a new scheduled routine or daily briefing.")
            .Produces<ScheduledRoutineResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPut("/{routineId:guid}", UpdateAsync)
            .WithName("UpdateRoutine")
            .WithSummary("Update an existing scheduled routine.")
            .Produces<ScheduledRoutineResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapDelete("/{routineId:guid}", DeleteAsync)
            .WithName("DeleteRoutine")
            .WithSummary("Delete a scheduled routine.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/{routineId:guid}/run-now", RunNowAsync)
            .WithName("RunRoutineNow")
            .WithSummary("Execute a scheduled routine immediately and emit its notification.")
            .Produces<RunRoutineResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/run-due", RunDueAsync)
            .WithName("RunDueRoutines")
            .WithSummary("Evaluate and run all due scheduled routines.")
            .Produces<RunDueRoutinesResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        return endpoints;
    }

    private static async Task<IResult> ListAsync(
        HttpContext httpContext,
        RoutineService service,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        return TypedResults.Ok(await service.ListAsync(userId, cancellationToken));
    }

    private static async Task<IResult> CreateAsync(
        HttpContext httpContext,
        RoutineService service,
        UpsertScheduledRoutineRequest? request,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        var result = await service.CreateAsync(userId, request, cancellationToken);
        return result.Status switch
        {
            RoutineOperationStatus.Succeeded when result.Value is not null => TypedResults.Created($"/api/v1/routines/{result.Value.Id}", result.Value),
            RoutineOperationStatus.Invalid => Problem(StatusCodes.Status400BadRequest, "Invalid routine", result.Detail),
            RoutineOperationStatus.Conflict => Problem(StatusCodes.Status409Conflict, "Routine conflict", result.Detail),
            _ => Problem(StatusCodes.Status500InternalServerError, "Unexpected result", "The routine could not be created.")
        };
    }

    private static async Task<IResult> UpdateAsync(
        Guid routineId,
        HttpContext httpContext,
        RoutineService service,
        UpsertScheduledRoutineRequest? request,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        var result = await service.UpdateAsync(userId, routineId, request, cancellationToken);
        return result.Status switch
        {
            RoutineOperationStatus.Succeeded => TypedResults.Ok(result.Value),
            RoutineOperationStatus.Invalid => Problem(StatusCodes.Status400BadRequest, "Invalid routine", result.Detail),
            RoutineOperationStatus.NotFound => Problem(StatusCodes.Status404NotFound, "Routine not found", result.Detail),
            RoutineOperationStatus.Conflict => Problem(StatusCodes.Status409Conflict, "Routine conflict", result.Detail),
            _ => Problem(StatusCodes.Status500InternalServerError, "Unexpected result", "The routine could not be updated.")
        };
    }

    private static async Task<IResult> DeleteAsync(
        Guid routineId,
        HttpContext httpContext,
        RoutineService service,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        var deleted = await service.DeleteAsync(userId, routineId, cancellationToken);
        return deleted
            ? TypedResults.NoContent()
            : Problem(StatusCodes.Status404NotFound, "Routine not found", "Routine was not found.");
    }

    private static async Task<IResult> RunNowAsync(
        Guid routineId,
        HttpContext httpContext,
        RoutineService service,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        var result = await service.RunNowAsync(userId, routineId, cancellationToken);
        return result.Status switch
        {
            RoutineOperationStatus.Succeeded => TypedResults.Ok(result.Value),
            RoutineOperationStatus.NotFound => Problem(StatusCodes.Status404NotFound, "Routine not found", result.Detail),
            _ => Problem(StatusCodes.Status500InternalServerError, "Unexpected result", "The routine could not be executed.")
        };
    }

    private static async Task<IResult> RunDueAsync(
        HttpContext httpContext,
        RoutineService service,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out _))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        return TypedResults.Ok(await service.ProcessDueRoutinesAsync(cancellationToken));
    }

    private static bool TryGetUserId(HttpContext context, out Guid userId) =>
        Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out userId);

    private static IResult Problem(int statusCode, string title, string? detail) => Results.Problem(
        statusCode: statusCode,
        title: title,
        detail: detail,
        type: $"https://httpstatuses.com/{statusCode}");
}
