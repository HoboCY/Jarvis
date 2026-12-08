using System.Security.Claims;
using Jarvis.Application.Attachments;
using Jarvis.Contracts;

namespace Jarvis.Api.Attachments;

public static class AttachmentEndpoints
{
    public static IEndpointRouteBuilder MapAttachmentEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/attachments").RequireAuthorization();

        group.MapGet("", ListAsync)
            .WithName("ListAttachments")
            .WithSummary("List uploaded attachments for the authenticated user.")
            .Produces<AttachmentListResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapPost("", UploadAsync)
            .WithName("UploadAttachment")
            .WithSummary("Upload an image or document attachment for multimodal analysis or task delegation.")
            .Produces<AttachmentResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapDelete("/{attachmentId:guid}", DeleteAsync)
            .WithName("DeleteAttachment")
            .WithSummary("Delete an uploaded attachment.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return endpoints;
    }

    private static async Task<IResult> ListAsync(
        HttpContext httpContext,
        AttachmentService service,
        Guid? conversationId = null,
        int limit = 50,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        return TypedResults.Ok(await service.ListAsync(userId, conversationId, limit, cancellationToken));
    }

    private static async Task<IResult> UploadAsync(
        HttpContext httpContext,
        AttachmentService service,
        UploadAttachmentRequest? request,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        var result = await service.UploadAsync(userId, request, cancellationToken);
        return result.Status switch
        {
            AttachmentOperationStatus.Succeeded when result.Value is not null =>
                TypedResults.Created($"/api/v1/attachments/{result.Value.Id}", result.Value),
            AttachmentOperationStatus.Invalid => Problem(StatusCodes.Status400BadRequest, "Invalid attachment", result.Detail),
            _ => Problem(StatusCodes.Status500InternalServerError, "Unexpected result", "The attachment could not be saved.")
        };
    }

    private static async Task<IResult> DeleteAsync(
        Guid attachmentId,
        HttpContext httpContext,
        AttachmentService service,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        var deleted = await service.DeleteAsync(userId, attachmentId, cancellationToken);
        return deleted
            ? TypedResults.NoContent()
            : Problem(StatusCodes.Status404NotFound, "Attachment not found", "Attachment was not found.");
    }

    private static bool TryGetUserId(HttpContext context, out Guid userId) =>
        Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out userId);

    private static IResult Problem(int statusCode, string title, string? detail) => Results.Problem(
        statusCode: statusCode,
        title: title,
        detail: detail,
        type: $"https://httpstatuses.com/{statusCode}");
}
