using System.Security.Claims;
using Jarvis.Application.Workspaces;
using Jarvis.Contracts;

namespace Jarvis.Api.Workspaces;

public static class ProjectProfileEndpoints
{
    public static IEndpointRouteBuilder MapProjectProfileEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/project-profiles").RequireAuthorization();

        group.MapGet("", ListAsync)
            .WithName("ListProjectProfiles")
            .WithSummary("List saved project workspace presets for the authenticated user.")
            .Produces<ProjectProfileListResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapPost("", CreateAsync)
            .WithName("CreateProjectProfile")
            .WithSummary("Create a saved project workspace preset.")
            .Produces<ProjectProfileResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPut("/{profileId:guid}", UpdateAsync)
            .WithName("UpdateProjectProfile")
            .WithSummary("Update a saved project workspace preset.")
            .Produces<ProjectProfileResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapDelete("/{profileId:guid}", DeleteAsync)
            .WithName("DeleteProjectProfile")
            .WithSummary("Delete a saved project workspace preset.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return endpoints;
    }

    private static async Task<IResult> ListAsync(
        HttpContext httpContext,
        ProjectProfileService service,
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
        ProjectProfileService service,
        UpsertProjectProfileRequest? request,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        var result = await service.CreateAsync(userId, request, cancellationToken);
        return result.Status switch
        {
            ProjectProfileOperationStatus.Succeeded when result.Value is not null =>
                TypedResults.Created($"/api/v1/project-profiles/{result.Value.Id}", result.Value),
            ProjectProfileOperationStatus.Invalid => Problem(StatusCodes.Status400BadRequest, "Invalid project profile", result.Detail),
            ProjectProfileOperationStatus.Conflict => Problem(StatusCodes.Status409Conflict, "Project profile conflict", result.Detail),
            _ => Problem(StatusCodes.Status500InternalServerError, "Unexpected result", "The project profile could not be created.")
        };
    }

    private static async Task<IResult> UpdateAsync(
        Guid profileId,
        HttpContext httpContext,
        ProjectProfileService service,
        UpsertProjectProfileRequest? request,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        var result = await service.UpdateAsync(userId, profileId, request, cancellationToken);
        return result.Status switch
        {
            ProjectProfileOperationStatus.Succeeded => TypedResults.Ok(result.Value),
            ProjectProfileOperationStatus.Invalid => Problem(StatusCodes.Status400BadRequest, "Invalid project profile", result.Detail),
            ProjectProfileOperationStatus.NotFound => Problem(StatusCodes.Status404NotFound, "Project profile not found", result.Detail),
            ProjectProfileOperationStatus.Conflict => Problem(StatusCodes.Status409Conflict, "Project profile conflict", result.Detail),
            _ => Problem(StatusCodes.Status500InternalServerError, "Unexpected result", "The project profile could not be updated.")
        };
    }

    private static async Task<IResult> DeleteAsync(
        Guid profileId,
        HttpContext httpContext,
        ProjectProfileService service,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        var deleted = await service.DeleteAsync(userId, profileId, cancellationToken);
        return deleted
            ? TypedResults.NoContent()
            : Problem(StatusCodes.Status404NotFound, "Project profile not found", "Project profile was not found.");
    }

    private static bool TryGetUserId(HttpContext context, out Guid userId) =>
        Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out userId);

    private static IResult Problem(int statusCode, string title, string? detail) => Results.Problem(
        statusCode: statusCode,
        title: title,
        detail: detail,
        type: $"https://httpstatuses.com/{statusCode}");
}
