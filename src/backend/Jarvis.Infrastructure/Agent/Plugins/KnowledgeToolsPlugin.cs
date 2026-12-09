using System.ComponentModel;
using System.Text.Json;
using Jarvis.Application.Knowledge;
using Jarvis.Contracts;
using Microsoft.Extensions.AI;

namespace Jarvis.Infrastructure.Agent.Plugins;

public sealed class KnowledgeToolsPlugin(KnowledgeService knowledgeService) : IAgentToolPlugin
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public string Name => "knowledge";

    public IReadOnlyList<AITool> CreateTools(JarvisAgentTurnContext context)
    {
        var searchKnowledge = AIFunctionFactory.Create(
            async (
                [Description("Natural language query or keywords to search the user's personal knowledge base.")] string query,
                [Description("Maximum number of chunks to return (1-20, default 6).")] int? topK = null,
                [Description("Optional source filter: note, upload, attachment, or localFolder.")] string? sourceKind = null,
                [Description("Optional tag filter.")] string? tag = null,
                CancellationToken cancellationToken = default) =>
            {
                var result = await knowledgeService.SearchAsync(
                    context.Request.UserId,
                    new KnowledgeSearchRequest(query, topK ?? 6, sourceKind, tag),
                    cancellationToken);

                var succeeded = result.Status == KnowledgeOperationStatus.Succeeded && result.Value is not null;
                context.RecordAction(new TextAgentActionResult(
                    "search_knowledge",
                    succeeded,
                    Detail: succeeded
                        ? $"mode={result.Value!.SearchMode}, hits={result.Value.Hits.Count}"
                        : result.Detail));

                return succeeded
                    ? JsonSerializer.Serialize(result.Value, JsonOptions)
                    : JsonSerializer.Serialize(new { error = result.Detail }, JsonOptions);
            },
            name: "search_knowledge",
            description: "Hybrid-search (FTS5 + vector similarity) the user's personal knowledge base for notes, PDFs, uploaded files, and synced folders.");

        var readDocument = AIFunctionFactory.Create(
            async (
                [Description("Knowledge document UUID returned by search_knowledge or list_knowledge_documents.")] string documentId,
                CancellationToken cancellationToken = default) =>
            {
                if (!Guid.TryParse(documentId, out var parsedId))
                {
                    return JsonSerializer.Serialize(new { found = false, error = "Invalid documentId UUID." }, JsonOptions);
                }

                var result = await knowledgeService.GetDocumentAsync(context.Request.UserId, parsedId, cancellationToken);
                var found = result.Status == KnowledgeOperationStatus.Succeeded && result.Value is not null;
                context.RecordAction(new TextAgentActionResult(
                    "read_knowledge_document",
                    found,
                    Detail: found ? $"id={parsedId:D}" : result.Detail));

                return found
                    ? JsonSerializer.Serialize(new { found = true, document = result.Value }, JsonOptions)
                    : JsonSerializer.Serialize(new { found = false, error = result.Detail }, JsonOptions);
            },
            name: "read_knowledge_document",
            description: "Read the full content and metadata of a knowledge base document by its UUID.");

        var saveNote = AIFunctionFactory.Create(
            async (
                [Description("Concise title for the knowledge note.")] string title,
                [Description("Markdown or plain-text content to store in the personal knowledge base.")] string content,
                [Description("Optional tags for organizing and filtering the note.")] string[]? tags = null,
                CancellationToken cancellationToken = default) =>
            {
                var result = await knowledgeService.CreateNoteAsync(
                    context.Request.UserId,
                    new UpsertKnowledgeNoteRequest(title, content, tags),
                    cancellationToken);

                var succeeded = result.Status == KnowledgeOperationStatus.Succeeded && result.Value is not null;
                context.RecordAction(new TextAgentActionResult(
                    "save_knowledge_note",
                    succeeded,
                    Detail: succeeded ? $"id={result.Value!.Id:D}" : result.Detail));

                return succeeded
                    ? JsonSerializer.Serialize(new { saved = true, document = result.Value }, JsonOptions)
                    : JsonSerializer.Serialize(new { saved = false, error = result.Detail }, JsonOptions);
            },
            name: "save_knowledge_note",
            description: "Save a durable note, article summary, or structured reference into the user's personal knowledge base.");

        var listDocuments = AIFunctionFactory.Create(
            async (
                [Description("Optional source filter: note, upload, attachment, or localFolder.")] string? sourceKind = null,
                [Description("Optional tag filter.")] string? tag = null,
                [Description("Maximum number of documents to list (default 25).")] int? limit = null,
                CancellationToken cancellationToken = default) =>
            {
                var result = await knowledgeService.ListDocumentsAsync(
                    context.Request.UserId,
                    sourceKind,
                    tag,
                    limit ?? 25,
                    cancellationToken);

                context.RecordAction(new TextAgentActionResult(
                    "list_knowledge_documents",
                    true,
                    Detail: $"count={result.Items.Count}"));

                return JsonSerializer.Serialize(result, JsonOptions);
            },
            name: "list_knowledge_documents",
            description: "List documents stored in the user's personal knowledge base.");

        var syncFolder = AIFunctionFactory.Create(
            async (
                [Description("Folder source UUID or exact folder source name to sync immediately.")] string folderIdOrName,
                CancellationToken cancellationToken = default) =>
            {
                if (string.IsNullOrWhiteSpace(folderIdOrName))
                {
                    return JsonSerializer.Serialize(new { synced = false, error = "folderIdOrName is required." }, JsonOptions);
                }

                var trimmed = folderIdOrName.Trim();
                Guid targetId;
                if (!Guid.TryParse(trimmed, out targetId))
                {
                    var folders = await knowledgeService.ListFolderSourcesAsync(context.Request.UserId, cancellationToken);
                    var match = folders.Items.FirstOrDefault(f =>
                        string.Equals(f.Name, trimmed, StringComparison.OrdinalIgnoreCase));
                    if (match is null)
                    {
                        context.RecordAction(new TextAgentActionResult("sync_knowledge_folder", false, Detail: "not_found"));
                        return JsonSerializer.Serialize(new { synced = false, error = $"No folder source named '{trimmed}'." }, JsonOptions);
                    }

                    targetId = match.Id;
                }

                var result = await knowledgeService.SyncFolderSourceAsync(context.Request.UserId, targetId, cancellationToken);
                var succeeded = result.Status == KnowledgeOperationStatus.Succeeded && result.Value is not null;
                context.RecordAction(new TextAgentActionResult(
                    "sync_knowledge_folder",
                    succeeded,
                    Detail: succeeded ? result.Value!.Summary : result.Detail));

                return succeeded
                    ? JsonSerializer.Serialize(new { synced = true, result = result.Value }, JsonOptions)
                    : JsonSerializer.Serialize(new { synced = false, error = result.Detail }, JsonOptions);
            },
            name: "sync_knowledge_folder",
            description: "Trigger an immediate incremental sync for a configured local knowledge folder (e.g., Obsidian vault).");

        return [searchKnowledge, readDocument, saveNote, listDocuments, syncFolder];
    }
}
