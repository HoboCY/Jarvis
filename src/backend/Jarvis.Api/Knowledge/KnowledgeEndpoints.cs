using System.Security.Claims;
using Jarvis.Application.Knowledge;
using Jarvis.Contracts;
using Microsoft.AspNetCore.Mvc;

namespace Jarvis.Api.Knowledge;

public static class KnowledgeEndpoints
{
    public static IEndpointRouteBuilder MapKnowledgeEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/knowledge").RequireAuthorization();

        group.MapGet("/status", GetStatusAsync)
            .WithName("GetKnowledgeStatus")
            .WithSummary("Get knowledge base and embedding status for the authenticated user.")
            .Produces<KnowledgeStatusResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapPost("/reindex", ReindexAsync)
            .WithName("ReindexKnowledgeEmbeddings")
            .WithSummary("Generate missing embeddings for indexed knowledge chunks and active memory facts.")
            .Produces<KnowledgeReindexResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapPost("/search", SearchAsync)
            .WithName("SearchKnowledge")
            .WithSummary("Hybrid-search (FTS5 + vector similarity) personal knowledge base chunks.")
            .Produces<KnowledgeSearchResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapGet("/documents", ListDocumentsAsync)
            .WithName("ListKnowledgeDocuments")
            .WithSummary("List knowledge base documents for the authenticated user.")
            .Produces<KnowledgeDocumentListResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapGet("/documents/{documentId:guid}", GetDocumentAsync)
            .WithName("GetKnowledgeDocument")
            .WithSummary("Get full content and metadata of a knowledge base document.")
            .Produces<KnowledgeDocumentDetailResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapDelete("/documents/{documentId:guid}", DeleteDocumentAsync)
            .WithName("DeleteKnowledgeDocument")
            .WithSummary("Delete a knowledge base document and its indexed chunks.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/notes", CreateNoteAsync)
            .WithName("CreateKnowledgeNote")
            .WithSummary("Create a manual Markdown note in the personal knowledge base.")
            .Produces<KnowledgeDocumentDetailResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapPut("/notes/{documentId:guid}", UpdateNoteAsync)
            .WithName("UpdateKnowledgeNote")
            .WithSummary("Update an existing manual Markdown note.")
            .Produces<KnowledgeDocumentDetailResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/documents/upload", UploadDocumentAsync)
            .WithName("UploadKnowledgeDocument")
            .WithSummary("Upload and index a Markdown, text, code, or PDF document.")
            .Produces<KnowledgeDocumentDetailResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapPost("/attachments/{attachmentId:guid}/ingest", IngestAttachmentAsync)
            .WithName("IngestAttachmentToKnowledge")
            .WithSummary("Ingest an uploaded attachment into the personal knowledge base.")
            .Produces<KnowledgeDocumentDetailResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/folders", ListFoldersAsync)
            .WithName("ListKnowledgeFolderSources")
            .WithSummary("List configured local knowledge folder sync sources.")
            .Produces<KnowledgeFolderSourceListResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapPost("/folders", CreateFolderAsync)
            .WithName("CreateKnowledgeFolderSource")
            .WithSummary("Create a local folder sync source (e.g., an Obsidian vault).")
            .Produces<KnowledgeFolderSourceResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPut("/folders/{sourceId:guid}", UpdateFolderAsync)
            .WithName("UpdateKnowledgeFolderSource")
            .WithSummary("Update a local folder sync source.")
            .Produces<KnowledgeFolderSourceResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapDelete("/folders/{sourceId:guid}", DeleteFolderAsync)
            .WithName("DeleteKnowledgeFolderSource")
            .WithSummary("Delete a local folder sync source and its synced documents.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/folders/{sourceId:guid}/sync", SyncFolderAsync)
            .WithName("SyncKnowledgeFolderSource")
            .WithSummary("Trigger an immediate incremental sync for a local folder source.")
            .Produces<KnowledgeFolderSyncResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return endpoints;
    }

    private static async Task<IResult> GetStatusAsync(
        HttpContext httpContext,
        KnowledgeService service,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        return TypedResults.Ok(await service.GetStatusAsync(userId, cancellationToken));
    }

    private static async Task<IResult> ReindexAsync(
        HttpContext httpContext,
        KnowledgeService service,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        return TypedResults.Ok(await service.ReindexPendingEmbeddingsAsync(userId, cancellationToken));
    }

    private static async Task<IResult> SearchAsync(
        HttpContext httpContext,
        KnowledgeService service,
        KnowledgeSearchRequest? request,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        var result = await service.SearchAsync(userId, request, cancellationToken);
        return result.Status switch
        {
            KnowledgeOperationStatus.Succeeded when result.Value is not null => TypedResults.Ok(result.Value),
            KnowledgeOperationStatus.Invalid => Problem(StatusCodes.Status400BadRequest, "Invalid search request", result.Detail),
            _ => Problem(StatusCodes.Status500InternalServerError, "Unexpected result", "Knowledge search failed.")
        };
    }

    private static async Task<IResult> ListDocumentsAsync(
        HttpContext httpContext,
        KnowledgeService service,
        [FromQuery] string? sourceKind,
        [FromQuery] string? tag,
        [FromQuery] int? limit,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        return TypedResults.Ok(await service.ListDocumentsAsync(
            userId,
            sourceKind,
            tag,
            limit ?? 100,
            cancellationToken));
    }

    private static async Task<IResult> GetDocumentAsync(
        Guid documentId,
        HttpContext httpContext,
        KnowledgeService service,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        var result = await service.GetDocumentAsync(userId, documentId, cancellationToken);
        return result.Status switch
        {
            KnowledgeOperationStatus.Succeeded when result.Value is not null => TypedResults.Ok(result.Value),
            KnowledgeOperationStatus.NotFound => Problem(StatusCodes.Status404NotFound, "Document not found", result.Detail),
            KnowledgeOperationStatus.Invalid => Problem(StatusCodes.Status400BadRequest, "Invalid document request", result.Detail),
            _ => Problem(StatusCodes.Status500InternalServerError, "Unexpected result", "Could not retrieve document.")
        };
    }

    private static async Task<IResult> DeleteDocumentAsync(
        Guid documentId,
        HttpContext httpContext,
        KnowledgeService service,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        var deleted = await service.DeleteDocumentAsync(userId, documentId, cancellationToken);
        return deleted
            ? TypedResults.NoContent()
            : Problem(StatusCodes.Status404NotFound, "Document not found", "Knowledge document was not found.");
    }

    private static async Task<IResult> CreateNoteAsync(
        HttpContext httpContext,
        KnowledgeService service,
        UpsertKnowledgeNoteRequest? request,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        var result = await service.CreateNoteAsync(userId, request, cancellationToken);
        return result.Status switch
        {
            KnowledgeOperationStatus.Succeeded when result.Value is not null =>
                TypedResults.Created($"/api/v1/knowledge/documents/{result.Value.Id}", result.Value),
            KnowledgeOperationStatus.Invalid => Problem(StatusCodes.Status400BadRequest, "Invalid knowledge note", result.Detail),
            _ => Problem(StatusCodes.Status500InternalServerError, "Unexpected result", "Could not create note.")
        };
    }

    private static async Task<IResult> UpdateNoteAsync(
        Guid documentId,
        HttpContext httpContext,
        KnowledgeService service,
        UpsertKnowledgeNoteRequest? request,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        var result = await service.UpdateNoteAsync(userId, documentId, request, cancellationToken);
        return result.Status switch
        {
            KnowledgeOperationStatus.Succeeded when result.Value is not null => TypedResults.Ok(result.Value),
            KnowledgeOperationStatus.NotFound => Problem(StatusCodes.Status404NotFound, "Document not found", result.Detail),
            KnowledgeOperationStatus.Invalid => Problem(StatusCodes.Status400BadRequest, "Invalid knowledge note", result.Detail),
            _ => Problem(StatusCodes.Status500InternalServerError, "Unexpected result", "Could not update note.")
        };
    }

    private static async Task<IResult> UploadDocumentAsync(
        HttpContext httpContext,
        KnowledgeService service,
        UploadKnowledgeDocumentRequest? request,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        var result = await service.UploadDocumentAsync(userId, request, cancellationToken);
        return result.Status switch
        {
            KnowledgeOperationStatus.Succeeded when result.Value is not null =>
                TypedResults.Created($"/api/v1/knowledge/documents/{result.Value.Id}", result.Value),
            KnowledgeOperationStatus.Invalid => Problem(StatusCodes.Status400BadRequest, "Invalid document upload", result.Detail),
            _ => Problem(StatusCodes.Status500InternalServerError, "Unexpected result", "Could not upload document.")
        };
    }

    private static async Task<IResult> IngestAttachmentAsync(
        Guid attachmentId,
        HttpContext httpContext,
        KnowledgeService service,
        IngestAttachmentKnowledgeRequest? request,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        var result = await service.IngestAttachmentAsync(userId, attachmentId, request, cancellationToken);
        return result.Status switch
        {
            KnowledgeOperationStatus.Succeeded when result.Value is not null =>
                TypedResults.Created($"/api/v1/knowledge/documents/{result.Value.Id}", result.Value),
            KnowledgeOperationStatus.NotFound => Problem(StatusCodes.Status404NotFound, "Attachment not found", result.Detail),
            KnowledgeOperationStatus.Invalid => Problem(StatusCodes.Status400BadRequest, "Invalid attachment ingest", result.Detail),
            _ => Problem(StatusCodes.Status500InternalServerError, "Unexpected result", "Could not ingest attachment.")
        };
    }

    private static async Task<IResult> ListFoldersAsync(
        HttpContext httpContext,
        KnowledgeService service,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        return TypedResults.Ok(await service.ListFolderSourcesAsync(userId, cancellationToken));
    }

    private static async Task<IResult> CreateFolderAsync(
        HttpContext httpContext,
        KnowledgeService service,
        UpsertKnowledgeFolderSourceRequest? request,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        var result = await service.CreateFolderSourceAsync(userId, request, cancellationToken);
        return result.Status switch
        {
            KnowledgeOperationStatus.Succeeded when result.Value is not null =>
                TypedResults.Created($"/api/v1/knowledge/folders/{result.Value.Id}", result.Value),
            KnowledgeOperationStatus.Invalid => Problem(StatusCodes.Status400BadRequest, "Invalid folder source", result.Detail),
            KnowledgeOperationStatus.Conflict => Problem(StatusCodes.Status409Conflict, "Folder source conflict", result.Detail),
            _ => Problem(StatusCodes.Status500InternalServerError, "Unexpected result", "Could not create folder source.")
        };
    }

    private static async Task<IResult> UpdateFolderAsync(
        Guid sourceId,
        HttpContext httpContext,
        KnowledgeService service,
        UpsertKnowledgeFolderSourceRequest? request,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        var result = await service.UpdateFolderSourceAsync(userId, sourceId, request, cancellationToken);
        return result.Status switch
        {
            KnowledgeOperationStatus.Succeeded when result.Value is not null => TypedResults.Ok(result.Value),
            KnowledgeOperationStatus.NotFound => Problem(StatusCodes.Status404NotFound, "Folder source not found", result.Detail),
            KnowledgeOperationStatus.Invalid => Problem(StatusCodes.Status400BadRequest, "Invalid folder source", result.Detail),
            KnowledgeOperationStatus.Conflict => Problem(StatusCodes.Status409Conflict, "Folder source conflict", result.Detail),
            _ => Problem(StatusCodes.Status500InternalServerError, "Unexpected result", "Could not update folder source.")
        };
    }

    private static async Task<IResult> DeleteFolderAsync(
        Guid sourceId,
        HttpContext httpContext,
        KnowledgeService service,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        var deleted = await service.DeleteFolderSourceAsync(userId, sourceId, cancellationToken);
        return deleted
            ? TypedResults.NoContent()
            : Problem(StatusCodes.Status404NotFound, "Folder source not found", "Folder source was not found.");
    }

    private static async Task<IResult> SyncFolderAsync(
        Guid sourceId,
        HttpContext httpContext,
        KnowledgeService service,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        var result = await service.SyncFolderSourceAsync(userId, sourceId, cancellationToken);
        return result.Status switch
        {
            KnowledgeOperationStatus.Succeeded when result.Value is not null => TypedResults.Ok(result.Value),
            KnowledgeOperationStatus.NotFound => Problem(StatusCodes.Status404NotFound, "Folder source not found", result.Detail),
            KnowledgeOperationStatus.Invalid => Problem(StatusCodes.Status400BadRequest, "Folder sync failed", result.Detail),
            _ => Problem(StatusCodes.Status500InternalServerError, "Unexpected result", "Folder sync failed.")
        };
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
