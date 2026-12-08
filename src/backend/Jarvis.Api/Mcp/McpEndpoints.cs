using System.Security.Claims;
using Jarvis.Application.Mcp;
using Jarvis.Contracts;

namespace Jarvis.Api.Mcp;

public static class McpEndpoints
{
    public static IEndpointRouteBuilder MapMcpEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/mcp/servers").RequireAuthorization();

        group.MapGet("", ListAsync)
            .WithName("ListMcpServers")
            .WithSummary("List configured MCP servers for the authenticated user.")
            .Produces<McpServerListResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapPost("", CreateAsync)
            .WithName("CreateMcpServer")
            .WithSummary("Register a new MCP server configuration.")
            .Produces<McpServerResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPut("/{serverId:guid}", UpdateAsync)
            .WithName("UpdateMcpServer")
            .WithSummary("Update an existing MCP server configuration.")
            .Produces<McpServerResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapDelete("/{serverId:guid}", DeleteAsync)
            .WithName("DeleteMcpServer")
            .WithSummary("Delete an MCP server configuration.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/{serverId:guid}/test", TestAsync)
            .WithName("TestMcpServer")
            .WithSummary("Connect to an MCP server, initialize, and list its available tools.")
            .Produces<TestMcpServerResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return endpoints;
    }

    private static async Task<IResult> ListAsync(
        HttpContext httpContext,
        McpServerService service,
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
        McpServerService service,
        UpsertMcpServerRequest? request,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        var result = await service.CreateAsync(userId, request, cancellationToken);
        return result.Status switch
        {
            McpOperationStatus.Succeeded when result.Value is not null => TypedResults.Created($"/api/v1/mcp/servers/{result.Value.Id}", result.Value),
            McpOperationStatus.Invalid => Problem(StatusCodes.Status400BadRequest, "Invalid MCP server configuration", result.Detail),
            McpOperationStatus.Conflict => Problem(StatusCodes.Status409Conflict, "MCP server conflict", result.Detail),
            _ => Problem(StatusCodes.Status500InternalServerError, "Unexpected result", "The MCP server could not be created.")
        };
    }

    private static async Task<IResult> UpdateAsync(
        Guid serverId,
        HttpContext httpContext,
        McpServerService service,
        UpsertMcpServerRequest? request,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        var result = await service.UpdateAsync(userId, serverId, request, cancellationToken);
        return result.Status switch
        {
            McpOperationStatus.Succeeded => TypedResults.Ok(result.Value),
            McpOperationStatus.Invalid => Problem(StatusCodes.Status400BadRequest, "Invalid MCP server configuration", result.Detail),
            McpOperationStatus.NotFound => Problem(StatusCodes.Status404NotFound, "MCP server not found", result.Detail),
            McpOperationStatus.Conflict => Problem(StatusCodes.Status409Conflict, "MCP server conflict", result.Detail),
            _ => Problem(StatusCodes.Status500InternalServerError, "Unexpected result", "The MCP server could not be updated.")
        };
    }

    private static async Task<IResult> DeleteAsync(
        Guid serverId,
        HttpContext httpContext,
        McpServerService service,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        var deleted = await service.DeleteAsync(userId, serverId, cancellationToken);
        return deleted
            ? TypedResults.NoContent()
            : Problem(StatusCodes.Status404NotFound, "MCP server not found", "MCP server was not found.");
    }

    private static async Task<IResult> TestAsync(
        Guid serverId,
        HttpContext httpContext,
        McpServerService service,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        var result = await service.TestAsync(userId, serverId, cancellationToken);
        return result.Status switch
        {
            McpOperationStatus.Succeeded => TypedResults.Ok(result.Value),
            McpOperationStatus.NotFound => Problem(StatusCodes.Status404NotFound, "MCP server not found", result.Detail),
            _ => Problem(StatusCodes.Status500InternalServerError, "Unexpected result", "The MCP server test failed.")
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
