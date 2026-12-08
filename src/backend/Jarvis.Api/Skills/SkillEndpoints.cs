using System.Security.Claims;
using Jarvis.Application.Skills;
using Jarvis.Contracts;

namespace Jarvis.Api.Skills;

public static class SkillEndpoints
{
    public static IEndpointRouteBuilder MapSkillEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var skills = endpoints.MapGroup("/api/v1/skills").RequireAuthorization();

        skills.MapGet("", ListSkillsAsync)
            .WithName("ListSkills")
            .WithSummary("List reusable agent skills for the authenticated user.")
            .Produces<SkillListResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        skills.MapPost("", CreateSkillAsync)
            .WithName("CreateSkill")
            .WithSummary("Create a reusable agent skill.")
            .Produces<SkillResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status409Conflict);

        skills.MapPut("/{skillId:guid}", UpdateSkillAsync)
            .WithName("UpdateSkill")
            .WithSummary("Update an existing agent skill.")
            .Produces<SkillResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        skills.MapDelete("/{skillId:guid}", DeleteSkillAsync)
            .WithName("DeleteSkill")
            .WithSummary("Delete an agent skill.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);

        skills.MapPost("/{skillId:guid}/run", RunSkillAsync)
            .WithName("RunSkill")
            .WithSummary("Execute an agent skill script directly.")
            .Produces<RunSkillResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);

        var secrets = endpoints.MapGroup("/api/v1/secrets").RequireAuthorization();

        secrets.MapGet("", ListSecretsAsync)
            .WithName("ListUserSecrets")
            .WithSummary("List secret names stored in the user's encrypted Secret Vault.")
            .Produces<UserSecretListResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        secrets.MapPut("/{name}", UpsertSecretAsync)
            .WithName("UpsertUserSecret")
            .WithSummary("Create or update an encrypted user secret for skill script injection.")
            .Produces<UserSecretResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        secrets.MapDelete("/{name}", DeleteSecretAsync)
            .WithName("DeleteUserSecret")
            .WithSummary("Delete an encrypted user secret.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return endpoints;
    }

    private static async Task<IResult> ListSkillsAsync(
        HttpContext httpContext,
        SkillService service,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        return TypedResults.Ok(await service.ListAsync(userId, cancellationToken));
    }

    private static async Task<IResult> CreateSkillAsync(
        HttpContext httpContext,
        SkillService service,
        UpsertSkillRequest? request,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        var result = await service.CreateAsync(userId, request, cancellationToken);
        return result.Status switch
        {
            SkillOperationStatus.Succeeded when result.Value is not null =>
                TypedResults.Created($"/api/v1/skills/{result.Value.Id}", result.Value),
            SkillOperationStatus.Invalid => Problem(StatusCodes.Status400BadRequest, "Invalid skill", result.Detail),
            SkillOperationStatus.Conflict => Problem(StatusCodes.Status409Conflict, "Skill conflict", result.Detail),
            _ => Problem(StatusCodes.Status500InternalServerError, "Unexpected result", "The skill could not be created.")
        };
    }

    private static async Task<IResult> UpdateSkillAsync(
        Guid skillId,
        HttpContext httpContext,
        SkillService service,
        UpsertSkillRequest? request,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        var result = await service.UpdateAsync(userId, skillId, request, cancellationToken);
        return result.Status switch
        {
            SkillOperationStatus.Succeeded when result.Value is not null => TypedResults.Ok(result.Value),
            SkillOperationStatus.NotFound => Problem(StatusCodes.Status404NotFound, "Skill not found", result.Detail),
            SkillOperationStatus.Invalid => Problem(StatusCodes.Status400BadRequest, "Invalid skill", result.Detail),
            SkillOperationStatus.Conflict => Problem(StatusCodes.Status409Conflict, "Skill conflict", result.Detail),
            _ => Problem(StatusCodes.Status500InternalServerError, "Unexpected result", "The skill could not be updated.")
        };
    }

    private static async Task<IResult> DeleteSkillAsync(
        Guid skillId,
        HttpContext httpContext,
        SkillService service,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        var deleted = await service.DeleteAsync(userId, skillId, cancellationToken);
        return deleted
            ? TypedResults.NoContent()
            : Problem(StatusCodes.Status404NotFound, "Skill not found", "Skill was not found.");
    }

    private static async Task<IResult> RunSkillAsync(
        Guid skillId,
        HttpContext httpContext,
        SkillService service,
        RunSkillRequest? request,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        var result = await service.RunDirectAsync(userId, skillId, request, cancellationToken);
        return result.Status switch
        {
            SkillOperationStatus.Succeeded when result.Value is not null => TypedResults.Ok(result.Value),
            SkillOperationStatus.NotFound => Problem(StatusCodes.Status404NotFound, "Skill not found", result.Detail),
            SkillOperationStatus.Invalid => Problem(StatusCodes.Status400BadRequest, "Invalid skill execution", result.Detail),
            _ => Problem(StatusCodes.Status500InternalServerError, "Unexpected result", "The skill could not be executed.")
        };
    }

    private static async Task<IResult> ListSecretsAsync(
        HttpContext httpContext,
        SecretVaultService service,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        return TypedResults.Ok(await service.ListAsync(userId, cancellationToken));
    }

    private static async Task<IResult> UpsertSecretAsync(
        string name,
        HttpContext httpContext,
        SecretVaultService service,
        UpsertUserSecretRequest? request,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        var result = await service.UpsertAsync(userId, name, request, cancellationToken);
        return result.Status switch
        {
            SecretOperationStatus.Succeeded when result.Value is not null => TypedResults.Ok(result.Value),
            SecretOperationStatus.Invalid => Problem(StatusCodes.Status400BadRequest, "Invalid secret", result.Detail),
            _ => Problem(StatusCodes.Status500InternalServerError, "Unexpected result", "The secret could not be saved.")
        };
    }

    private static async Task<IResult> DeleteSecretAsync(
        string name,
        HttpContext httpContext,
        SecretVaultService service,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        var deleted = await service.DeleteAsync(userId, name, cancellationToken);
        return deleted
            ? TypedResults.NoContent()
            : Problem(StatusCodes.Status404NotFound, "Secret not found", "Secret was not found.");
    }

    private static bool TryGetUserId(HttpContext httpContext, out Guid userId)
    {
        var claim = httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? httpContext.User.FindFirstValue("sub");
        return Guid.TryParse(claim, out userId);
    }

    private static Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult Problem(int statusCode, string title, string? detail) =>
        TypedResults.Problem(statusCode: statusCode, title: title, detail: detail);
}
