using System.Security.Claims;
using Jarvis.Application.Actions;
using Jarvis.Contracts;

namespace Jarvis.Api.Actions;

public static class ActionEndpoints
{
    public static IEndpointRouteBuilder MapActionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/actions").RequireAuthorization();

        group.MapGet("", ListAsync)
            .WithName("ListExternalActions")
            .WithSummary("List proposed external actions (email actions, calendar event creation) for the authenticated user.")
            .Produces<ExternalActionListResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapPost("/{actionId:guid}/approve", ApproveAsync)
            .WithName("ApproveExternalAction")
            .WithSummary("Approve and execute a pending external action proposal.")
            .Produces<ExternalActionResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/{actionId:guid}/reject", RejectAsync)
            .WithName("RejectExternalAction")
            .WithSummary("Reject and cancel a pending external action proposal.")
            .Produces<ExternalActionResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        return endpoints;
    }

    private static async Task<IResult> ListAsync(
        HttpContext httpContext,
        ExternalActionService service,
        string? status = "pending",
        int limit = 50,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        return TypedResults.Ok(await service.ListAsync(userId, status, limit, cancellationToken));
    }

    private static async Task<IResult> ApproveAsync(
        Guid actionId,
        HttpContext httpContext,
        ExternalActionService service,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        var trustSkill = false;
        if (httpContext.Request.ContentLength is > 0
            && httpContext.Request.HasJsonContentType())
        {
            try
            {
                var body = await httpContext.Request.ReadFromJsonAsync<ApproveExternalActionRequest>(cancellationToken);
                trustSkill = body?.TrustSkill ?? false;
            }
            catch (System.Text.Json.JsonException)
            {
                // Ignore empty/malformed optional body.
            }
        }

        var result = await service.ApproveAndExecuteAsync(userId, actionId, currentTurnKey: null, cancellationToken, trustSkill);
        return result.Status switch
        {
            ExternalActionOperationStatus.Succeeded => TypedResults.Ok(result.Value),
            ExternalActionOperationStatus.Invalid => Problem(StatusCodes.Status400BadRequest, "Invalid external action", result.Detail),
            ExternalActionOperationStatus.NotFound => Problem(StatusCodes.Status404NotFound, "External action not found", result.Detail),
            ExternalActionOperationStatus.Conflict => Problem(StatusCodes.Status409Conflict, "External action conflict", result.Detail),
            _ => Problem(StatusCodes.Status500InternalServerError, "External action failed", result.Detail)
        };
    }

    private static async Task<IResult> RejectAsync(
        Guid actionId,
        HttpContext httpContext,
        ExternalActionService service,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        var result = await service.RejectAsync(userId, actionId, cancellationToken);
        return result.Status switch
        {
            ExternalActionOperationStatus.Succeeded => TypedResults.Ok(result.Value),
            ExternalActionOperationStatus.NotFound => Problem(StatusCodes.Status404NotFound, "External action not found", result.Detail),
            ExternalActionOperationStatus.Conflict => Problem(StatusCodes.Status409Conflict, "External action conflict", result.Detail),
            _ => Problem(StatusCodes.Status500InternalServerError, "External action reject failed", result.Detail)
        };
    }

    private static bool TryGetUserId(HttpContext context, out Guid userId) =>
        Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out userId);

    private static IResult Problem(int statusCode, string title, string? detail) => Results.Problem(
        statusCode: statusCode,
        title: title,
        detail: detail,
        type: $"https://httpstatuses.com/{statusCode}");
}
