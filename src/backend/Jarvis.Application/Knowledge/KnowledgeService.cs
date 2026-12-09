using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Jarvis.Application.Attachments;
using Jarvis.Application.Memory;
using Jarvis.Contracts;
using Jarvis.Domain.Knowledge;

namespace Jarvis.Application.Knowledge;

public enum KnowledgeOperationStatus
{
    Succeeded,
    NotFound,
    Invalid,
    Conflict
}

public sealed record KnowledgeOperation<T>(
    KnowledgeOperationStatus Status,
    T? Value = default,
    string? Detail = null);

public sealed class KnowledgeService(
    IKnowledgeStore store,
    IKnowledgeEmbeddingGenerator embeddingGenerator,
    IKnowledgeFolderReader folderReader,
    TimeProvider timeProvider,
    IAttachmentStore? attachmentStore = null,
    IAttachmentBlobStore? attachmentBlobStore = null,
    IMemoryStore? memoryStore = null)
{
    public const int MaxTitleLength = 256;
    public const int MaxContentChars = 500_000;
    public const int MaxFileBytes = 10 * 1024 * 1024;
    public const int MaxTags = 20;
    public const int MaxTagLength = 64;
    public const int MaxTopK = 20;
    public const int MaxFolderFiles = 1_000;

    public static readonly IReadOnlyList<string> DefaultExtensions =
    [
        ".md", ".txt", ".pdf", ".cs", ".ts", ".tsx", ".js", ".py", ".json", ".yaml", ".yml"
    ];

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static readonly HashSet<string> TextApplicationMimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "application/json",
        "application/xml",
        "application/javascript",
        "application/typescript",
        "application/x-yaml"
    };

    public async Task<KnowledgeDocumentListResponse> ListDocumentsAsync(
        Guid userId,
        string? sourceKind,
        string? tag,
        int limit,
        CancellationToken cancellationToken)
    {
        KnowledgeSourceKind? parsedKind = null;
        if (!string.IsNullOrWhiteSpace(sourceKind) && TryParseSourceKind(sourceKind, out var kind))
        {
            parsedKind = kind;
        }

        var normalizedTag = string.IsNullOrWhiteSpace(tag) ? null : tag.Trim();
        var boundedLimit = Math.Clamp(limit <= 0 ? 100 : limit, 1, 500);
        var docs = await store.ListDocumentsAsync(userId, parsedKind, normalizedTag, boundedLimit, cancellationToken);
        return new KnowledgeDocumentListResponse(docs.Select(MapToSummary).ToArray());
    }

    public async Task<KnowledgeOperation<KnowledgeDocumentDetailResponse>> GetDocumentAsync(
        Guid userId,
        Guid documentId,
        CancellationToken cancellationToken)
    {
        if (documentId == Guid.Empty)
        {
            return Invalid<KnowledgeDocumentDetailResponse>("documentId is required.");
        }

        var doc = await store.GetDocumentAsync(userId, documentId, cancellationToken);
        return doc is null
            ? NotFound<KnowledgeDocumentDetailResponse>("Knowledge document was not found.")
            : Succeeded(MapToDetail(doc));
    }

    public async Task<KnowledgeOperation<KnowledgeDocumentDetailResponse>> CreateNoteAsync(
        Guid userId,
        UpsertKnowledgeNoteRequest? request,
        CancellationToken cancellationToken)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Title) || string.IsNullOrWhiteSpace(request.Content))
        {
            return Invalid<KnowledgeDocumentDetailResponse>("title and content are required.");
        }

        var title = request.Title.Trim();
        if (title.Length > MaxTitleLength)
        {
            return Invalid<KnowledgeDocumentDetailResponse>($"title must be at most {MaxTitleLength} characters.");
        }

        var content = request.Content.Trim();
        if (content.Length > MaxContentChars)
        {
            return Invalid<KnowledgeDocumentDetailResponse>($"content must be at most {MaxContentChars} characters.");
        }

        var tags = NormalizeTags(request.Tags);
        var sha256 = ComputeSha256(content);
        var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();

        var doc = KnowledgeDocument.Create(
            Guid.CreateVersion7(),
            userId,
            folderSourceId: null,
            KnowledgeSourceKind.Note,
            title,
            content,
            "text/markdown",
            sourceRef: null,
            sha256,
            JsonSerializer.Serialize(tags, JsonOptions),
            nowMs);

        var chunks = await BuildChunksWithOptionalEmbeddingsAsync(doc, nowMs, cancellationToken);
        doc.MarkIndexed(chunks.Count, nowMs);

        await store.SaveDocumentWithChunksAsync(doc, chunks, isNewDocument: true, cancellationToken);
        return Succeeded(MapToDetail(doc));
    }

    public async Task<KnowledgeOperation<KnowledgeDocumentDetailResponse>> UpdateNoteAsync(
        Guid userId,
        Guid documentId,
        UpsertKnowledgeNoteRequest? request,
        CancellationToken cancellationToken)
    {
        if (documentId == Guid.Empty)
        {
            return Invalid<KnowledgeDocumentDetailResponse>("documentId is required.");
        }

        if (request is null || string.IsNullOrWhiteSpace(request.Title) || string.IsNullOrWhiteSpace(request.Content))
        {
            return Invalid<KnowledgeDocumentDetailResponse>("title and content are required.");
        }

        var title = request.Title.Trim();
        if (title.Length > MaxTitleLength)
        {
            return Invalid<KnowledgeDocumentDetailResponse>($"title must be at most {MaxTitleLength} characters.");
        }

        var content = request.Content.Trim();
        if (content.Length > MaxContentChars)
        {
            return Invalid<KnowledgeDocumentDetailResponse>($"content must be at most {MaxContentChars} characters.");
        }

        var doc = await store.GetDocumentAsync(userId, documentId, cancellationToken);
        if (doc is null)
        {
            return NotFound<KnowledgeDocumentDetailResponse>("Knowledge document was not found.");
        }

        if (doc.SourceKind != KnowledgeSourceKind.Note)
        {
            return Invalid<KnowledgeDocumentDetailResponse>("Only manual notes can be edited directly.");
        }

        var tags = NormalizeTags(request.Tags);
        var sha256 = ComputeSha256(content);
        var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();

        doc.UpdateContent(title, content, "text/markdown", sha256, JsonSerializer.Serialize(tags, JsonOptions), nowMs);
        var chunks = await BuildChunksWithOptionalEmbeddingsAsync(doc, nowMs, cancellationToken);
        doc.MarkIndexed(chunks.Count, nowMs);

        await store.SaveDocumentWithChunksAsync(doc, chunks, isNewDocument: false, cancellationToken);
        return Succeeded(MapToDetail(doc));
    }

    public async Task<KnowledgeOperation<KnowledgeDocumentDetailResponse>> UploadDocumentAsync(
        Guid userId,
        UploadKnowledgeDocumentRequest? request,
        CancellationToken cancellationToken)
    {
        if (request is null
            || string.IsNullOrWhiteSpace(request.FileName)
            || string.IsNullOrWhiteSpace(request.ContentType)
            || string.IsNullOrWhiteSpace(request.Base64Data))
        {
            return Invalid<KnowledgeDocumentDetailResponse>("fileName, contentType, and base64Data are required.");
        }

        var contentType = request.ContentType.Split(';')[0].Trim().ToLowerInvariant();
        if (!IsSupportedDocumentMimeType(contentType))
        {
            return Invalid<KnowledgeDocumentDetailResponse>($"Unsupported document content type '{contentType}'.");
        }

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(StripDataUriPrefix(request.Base64Data.Trim()));
        }
        catch (FormatException)
        {
            return Invalid<KnowledgeDocumentDetailResponse>("base64Data is not valid base64.");
        }

        if (bytes.Length == 0 || bytes.Length > MaxFileBytes)
        {
            return Invalid<KnowledgeDocumentDetailResponse>($"Document size must be between 1 byte and {MaxFileBytes} bytes.");
        }

        var safeFileName = Path.GetFileName(request.FileName.Trim());
        if (string.IsNullOrWhiteSpace(safeFileName))
        {
            safeFileName = "document.txt";
        }

        var extracted = string.Equals(contentType, "application/pdf", StringComparison.OrdinalIgnoreCase)
            ? PdfTextExtractor.TryExtractText(bytes, MaxContentChars)
            : DecodeUtf8Bounded(bytes, MaxContentChars);

        if (string.IsNullOrWhiteSpace(extracted))
        {
            return Invalid<KnowledgeDocumentDetailResponse>("No readable text could be extracted from the document.");
        }

        var title = string.IsNullOrWhiteSpace(request.Title)
            ? safeFileName
            : request.Title.Trim();
        if (title.Length > MaxTitleLength)
        {
            title = title[..MaxTitleLength];
        }

        var tags = NormalizeTags(request.Tags);
        var sha256 = ComputeSha256(extracted);
        var existing = await store.FindBySha256Async(userId, KnowledgeSourceKind.Upload, sha256, cancellationToken);
        if (existing is not null)
        {
            return Succeeded(MapToDetail(existing));
        }

        var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        var doc = KnowledgeDocument.Create(
            Guid.CreateVersion7(),
            userId,
            folderSourceId: null,
            KnowledgeSourceKind.Upload,
            title,
            extracted,
            contentType,
            safeFileName,
            sha256,
            JsonSerializer.Serialize(tags, JsonOptions),
            nowMs);

        var chunks = await BuildChunksWithOptionalEmbeddingsAsync(doc, nowMs, cancellationToken);
        doc.MarkIndexed(chunks.Count, nowMs);

        await store.SaveDocumentWithChunksAsync(doc, chunks, isNewDocument: true, cancellationToken);
        return Succeeded(MapToDetail(doc));
    }

    public async Task<KnowledgeOperation<KnowledgeDocumentDetailResponse>> IngestAttachmentAsync(
        Guid userId,
        Guid attachmentId,
        IngestAttachmentKnowledgeRequest? request,
        CancellationToken cancellationToken)
    {
        if (attachmentId == Guid.Empty)
        {
            return Invalid<KnowledgeDocumentDetailResponse>("attachmentId is required.");
        }

        if (attachmentStore is null)
        {
            return Invalid<KnowledgeDocumentDetailResponse>("Attachment store is not available.");
        }

        var attachment = await attachmentStore.GetAsync(userId, attachmentId, cancellationToken);
        if (attachment is null)
        {
            return NotFound<KnowledgeDocumentDetailResponse>("Attachment was not found.");
        }

        var content = attachment.ExtractedText;
        if (string.IsNullOrWhiteSpace(content) && attachmentBlobStore is not null)
        {
            var bytes = await attachmentBlobStore.ReadAsync(attachment.StoragePath, cancellationToken);
            if (bytes is { Length: > 0 })
            {
                if (string.Equals(attachment.ContentType, "application/pdf", StringComparison.OrdinalIgnoreCase))
                {
                    content = PdfTextExtractor.TryExtractText(bytes, MaxContentChars);
                }
                else if (IsTextMimeType(attachment.ContentType))
                {
                    content = DecodeUtf8Bounded(bytes, MaxContentChars);
                }
            }
        }

        if (string.IsNullOrWhiteSpace(content))
        {
            return Invalid<KnowledgeDocumentDetailResponse>("Attachment does not contain extractable text.");
        }

        var sourceRef = $"attachment:{attachment.Id:D}";
        var existing = await store.FindBySourceRefAsync(userId, KnowledgeSourceKind.Attachment, sourceRef, cancellationToken);
        if (existing is not null)
        {
            return Succeeded(MapToDetail(existing));
        }

        var title = string.IsNullOrWhiteSpace(request?.Title)
            ? attachment.FileName
            : request!.Title!.Trim();
        if (title.Length > MaxTitleLength)
        {
            title = title[..MaxTitleLength];
        }

        var tags = NormalizeTags(request?.Tags);
        var sha256 = ComputeSha256(content);
        var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();

        var doc = KnowledgeDocument.Create(
            Guid.CreateVersion7(),
            userId,
            folderSourceId: null,
            KnowledgeSourceKind.Attachment,
            title,
            content,
            attachment.ContentType,
            sourceRef,
            sha256,
            JsonSerializer.Serialize(tags, JsonOptions),
            nowMs);

        var chunks = await BuildChunksWithOptionalEmbeddingsAsync(doc, nowMs, cancellationToken);
        doc.MarkIndexed(chunks.Count, nowMs);

        await store.SaveDocumentWithChunksAsync(doc, chunks, isNewDocument: true, cancellationToken);
        return Succeeded(MapToDetail(doc));
    }

    public async Task<bool> DeleteDocumentAsync(
        Guid userId,
        Guid documentId,
        CancellationToken cancellationToken)
    {
        if (documentId == Guid.Empty)
        {
            return false;
        }

        return await store.DeleteDocumentAsync(userId, documentId, cancellationToken);
    }

    public async Task<KnowledgeOperation<KnowledgeSearchResponse>> SearchAsync(
        Guid userId,
        KnowledgeSearchRequest? request,
        CancellationToken cancellationToken)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Query))
        {
            return Invalid<KnowledgeSearchResponse>("query is required.");
        }

        var query = request.Query.Trim();
        KnowledgeSourceKind? sourceKind = null;
        if (!string.IsNullOrWhiteSpace(request.SourceKind))
        {
            if (!TryParseSourceKind(request.SourceKind, out var parsed))
            {
                return Invalid<KnowledgeSearchResponse>($"Invalid sourceKind '{request.SourceKind}'.");
            }

            sourceKind = parsed;
        }

        var topK = Math.Clamp(request.TopK ?? 8, 1, MaxTopK);
        var normalizedTag = string.IsNullOrWhiteSpace(request.Tag) ? null : request.Tag.Trim();
        var ftsQuery = CjkSearchTokenizer.BuildFtsMatchQuery(query);

        ReadOnlyMemory<float>? queryEmbedding = null;
        string? embeddingModel = null;
        if (embeddingGenerator.IsConfigured)
        {
            try
            {
                var vectors = await embeddingGenerator.GenerateAsync([query], cancellationToken);
                if (vectors is { Count: > 0 } && vectors[0].Values.Length > 0)
                {
                    queryEmbedding = vectors[0].Values;
                    embeddingModel = vectors[0].Model;
                }
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                // Graceful fallback to FTS5 when embedding provider fails.
            }
        }

        var fusion = await store.HybridSearchAsync(
            userId,
            ftsQuery,
            queryEmbedding,
            embeddingModel,
            topK,
            sourceKind,
            normalizedTag,
            cancellationToken);

        var hits = fusion.Hits.Select(hit => new KnowledgeSearchHitResponse(
            hit.DocumentId,
            hit.ChunkId,
            hit.DocumentTitle,
            hit.SourceKind,
            hit.SourceRef,
            hit.HeadingPath,
            hit.ChunkIndex,
            hit.Content.Length > 600 ? hit.Content[..600] + "..." : hit.Content,
            hit.Score,
            hit.FtsScore,
            hit.VectorScore,
            hit.Tags)).ToArray();

        return Succeeded(new KnowledgeSearchResponse(query, fusion.SearchMode, hits));
    }

    public async Task<KnowledgeFolderSourceListResponse> ListFolderSourcesAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        var items = await store.ListFolderSourcesAsync(userId, cancellationToken);
        return new KnowledgeFolderSourceListResponse(items.Select(MapFolderToResponse).ToArray());
    }

    public async Task<KnowledgeOperation<KnowledgeFolderSourceResponse>> CreateFolderSourceAsync(
        Guid userId,
        UpsertKnowledgeFolderSourceRequest? request,
        CancellationToken cancellationToken)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.RootPath))
        {
            return Invalid<KnowledgeFolderSourceResponse>("name and rootPath are required.");
        }

        var name = request.Name.Trim();
        var rootPath = request.RootPath.Trim();
        if (name.Length > 100 || rootPath.Length > 1_000 || !Path.IsPathFullyQualified(rootPath))
        {
            return Invalid<KnowledgeFolderSourceResponse>("name (<=100 chars) and an absolute rootPath are required.");
        }

        var existing = await store.FindFolderSourceByNameAsync(userId, name, cancellationToken);
        if (existing is not null)
        {
            return new(KnowledgeOperationStatus.Conflict, Detail: $"A folder source named '{name}' already exists.");
        }

        var extensions = NormalizeExtensions(request.IncludeExtensions);
        var interval = Math.Clamp(request.AutoSyncIntervalMinutes, 0, 10_080);
        var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();

        var source = KnowledgeFolderSource.Create(
            Guid.CreateVersion7(),
            userId,
            name,
            rootPath,
            JsonSerializer.Serialize(extensions, JsonOptions),
            request.Enabled,
            interval,
            nowMs);

        await store.SaveFolderSourceAsync(source, isNew: true, cancellationToken);
        return Succeeded(MapFolderToResponse(source));
    }

    public async Task<KnowledgeOperation<KnowledgeFolderSourceResponse>> UpdateFolderSourceAsync(
        Guid userId,
        Guid sourceId,
        UpsertKnowledgeFolderSourceRequest? request,
        CancellationToken cancellationToken)
    {
        if (sourceId == Guid.Empty)
        {
            return Invalid<KnowledgeFolderSourceResponse>("sourceId is required.");
        }

        if (request is null || string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.RootPath))
        {
            return Invalid<KnowledgeFolderSourceResponse>("name and rootPath are required.");
        }

        var name = request.Name.Trim();
        var rootPath = request.RootPath.Trim();
        if (name.Length > 100 || rootPath.Length > 1_000 || !Path.IsPathFullyQualified(rootPath))
        {
            return Invalid<KnowledgeFolderSourceResponse>("name (<=100 chars) and an absolute rootPath are required.");
        }

        var source = await store.GetFolderSourceAsync(userId, sourceId, cancellationToken);
        if (source is null)
        {
            return NotFound<KnowledgeFolderSourceResponse>("Folder source was not found.");
        }

        var duplicate = await store.FindFolderSourceByNameAsync(userId, name, cancellationToken);
        if (duplicate is not null && duplicate.Id != sourceId)
        {
            return new(KnowledgeOperationStatus.Conflict, Detail: $"A folder source named '{name}' already exists.");
        }

        var extensions = NormalizeExtensions(request.IncludeExtensions);
        var interval = Math.Clamp(request.AutoSyncIntervalMinutes, 0, 10_080);
        var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();

        source.Update(name, rootPath, JsonSerializer.Serialize(extensions, JsonOptions), request.Enabled, interval, nowMs);
        await store.SaveFolderSourceAsync(source, isNew: false, cancellationToken);
        return Succeeded(MapFolderToResponse(source));
    }

    public async Task<bool> DeleteFolderSourceAsync(
        Guid userId,
        Guid sourceId,
        CancellationToken cancellationToken)
    {
        if (sourceId == Guid.Empty)
        {
            return false;
        }

        return await store.DeleteFolderSourceAsync(userId, sourceId, cancellationToken);
    }

    public async Task<KnowledgeOperation<KnowledgeFolderSyncResponse>> SyncFolderSourceAsync(
        Guid userId,
        Guid sourceId,
        CancellationToken cancellationToken)
    {
        if (sourceId == Guid.Empty)
        {
            return Invalid<KnowledgeFolderSyncResponse>("sourceId is required.");
        }

        var source = await store.GetFolderSourceAsync(userId, sourceId, cancellationToken);
        if (source is null)
        {
            return NotFound<KnowledgeFolderSyncResponse>("Folder source was not found.");
        }

        var extensions = DeserializeStringList(source.IncludeExtensionsJson);
        var allowedSet = new HashSet<string>(
            extensions.Length > 0 ? extensions : DefaultExtensions,
            StringComparer.OrdinalIgnoreCase);

        IReadOnlyList<ScannedFolderFile> scanned;
        try
        {
            scanned = folderReader.ScanDirectory(source.RootPath, allowedSet, MaxFolderFiles, MaxFileBytes);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            var errNowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
            source.RecordSyncFailure(ex.Message, errNowMs);
            await store.SaveFolderSourceAsync(source, isNew: false, cancellationToken);
            return Invalid<KnowledgeFolderSyncResponse>($"Failed to scan folder '{source.RootPath}': {ex.Message}");
        }

        var existingDocs = await store.ListByFolderSourceAsync(userId, source.Id, cancellationToken);
        var byRef = existingDocs
            .Where(d => !string.IsNullOrWhiteSpace(d.SourceRef))
            .ToDictionary(d => d.SourceRef!, StringComparer.Ordinal);

        var seenRefs = new HashSet<string>(StringComparer.Ordinal);
        var added = 0;
        var updated = 0;
        var unchanged = 0;
        var deleted = 0;
        var failed = 0;

        foreach (var file in scanned)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sourceRef = $"folder:{source.Id:D}:{file.RelativePath}";
            seenRefs.Add(sourceRef);

            try
            {
                var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
                if (byRef.TryGetValue(sourceRef, out var existing))
                {
                    if (string.Equals(existing.ContentSha256, file.ContentSha256, StringComparison.Ordinal)
                        && existing.Status == KnowledgeDocumentStatus.Indexed)
                    {
                        unchanged++;
                        continue;
                    }

                    var title = Path.GetFileNameWithoutExtension(file.FileName);
                    if (string.IsNullOrWhiteSpace(title))
                    {
                        title = file.FileName;
                    }

                    existing.UpdateContent(
                        title,
                        file.Content,
                        file.ContentType,
                        file.ContentSha256,
                        JsonSerializer.Serialize(new[] { source.Name }, JsonOptions),
                        nowMs);
                    var chunks = await BuildChunksWithOptionalEmbeddingsAsync(existing, nowMs, cancellationToken);
                    existing.MarkIndexed(chunks.Count, nowMs);
                    await store.SaveDocumentWithChunksAsync(existing, chunks, isNewDocument: false, cancellationToken);
                    updated++;
                }
                else
                {
                    var title = Path.GetFileNameWithoutExtension(file.FileName);
                    if (string.IsNullOrWhiteSpace(title))
                    {
                        title = file.FileName;
                    }

                    var doc = KnowledgeDocument.Create(
                        Guid.CreateVersion7(),
                        userId,
                        source.Id,
                        KnowledgeSourceKind.LocalFolder,
                        title,
                        file.Content,
                        file.ContentType,
                        sourceRef,
                        file.ContentSha256,
                        JsonSerializer.Serialize(new[] { source.Name }, JsonOptions),
                        nowMs);
                    var chunks = await BuildChunksWithOptionalEmbeddingsAsync(doc, nowMs, cancellationToken);
                    doc.MarkIndexed(chunks.Count, nowMs);
                    await store.SaveDocumentWithChunksAsync(doc, chunks, isNewDocument: true, cancellationToken);
                    added++;
                }
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                failed++;
            }
        }

        foreach (var stale in existingDocs)
        {
            if (string.IsNullOrWhiteSpace(stale.SourceRef) || !seenRefs.Contains(stale.SourceRef))
            {
                if (await store.DeleteDocumentAsync(userId, stale.Id, cancellationToken))
                {
                    deleted++;
                }
            }
        }

        var summary = $"扫描 {scanned.Count} 个文件：新增 {added}，更新 {updated}，未变更 {unchanged}，移除 {deleted}"
            + (failed > 0 ? $"，失败 {failed}" : string.Empty);
        var doneMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        source.RecordSyncSuccess(summary, doneMs);
        await store.SaveFolderSourceAsync(source, isNew: false, cancellationToken);

        return Succeeded(new KnowledgeFolderSyncResponse(
            source.Id,
            scanned.Count,
            added,
            updated,
            unchanged,
            deleted,
            failed,
            summary));
    }

    public async Task<KnowledgeStatusResponse> GetStatusAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        var counts = await store.GetStatusCountsAsync(userId, cancellationToken);
        var memoryCounts = memoryStore is null
            ? (ActiveCount: 0, EmbeddedCount: 0)
            : await memoryStore.GetEmbeddingCountsAsync(userId, cancellationToken);

        return new KnowledgeStatusResponse(
            counts.DocumentCount,
            counts.ChunkCount,
            counts.EmbeddedChunkCount,
            counts.FolderSourceCount,
            memoryCounts.ActiveCount,
            memoryCounts.EmbeddedCount,
            embeddingGenerator.IsConfigured,
            embeddingGenerator.ProviderName,
            embeddingGenerator.ModelName);
    }

    public async Task<KnowledgeReindexResponse> ReindexPendingEmbeddingsAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        if (!embeddingGenerator.IsConfigured)
        {
            return new KnowledgeReindexResponse(
                0,
                0,
                false,
                "Embedding provider is not configured; using SQLite FTS5 keyword search.");
        }

        var embeddedChunks = 0;
        var pendingChunks = await store.ListChunksMissingEmbeddingAsync(userId, 256, cancellationToken);
        if (pendingChunks.Count > 0)
        {
            var vectors = await embeddingGenerator.GenerateAsync(
                pendingChunks.Select(c => c.Content).ToArray(),
                cancellationToken);
            if (vectors is not null && vectors.Count == pendingChunks.Count)
            {
                var updates = new List<(Guid ChunkId, byte[] EmbeddingBytes, string Model, int Dimensions)>(pendingChunks.Count);
                for (var i = 0; i < pendingChunks.Count; i++)
                {
                    var v = vectors[i];
                    if (v.Values.Length > 0)
                    {
                        updates.Add((pendingChunks[i].ChunkId, VectorMath.ToBytes(v.Values), v.Model, v.Dimensions));
                    }
                }

                if (updates.Count > 0)
                {
                    await store.UpdateChunkEmbeddingsAsync(updates, cancellationToken);
                    embeddedChunks = updates.Count;
                }
            }
        }

        var embeddedMemories = 0;
        if (memoryStore is not null)
        {
            var pendingMemories = await memoryStore.ListActiveMissingEmbeddingAsync(userId, 256, cancellationToken);
            if (pendingMemories.Count > 0)
            {
                var vectors = await embeddingGenerator.GenerateAsync(
                    pendingMemories.Select(m => $"{m.Key}: {m.Value}").ToArray(),
                    cancellationToken);
                if (vectors is not null && vectors.Count == pendingMemories.Count)
                {
                    var updates = new List<(Guid Id, byte[] EmbeddingBytes, string Model, int Dimensions)>(pendingMemories.Count);
                    for (var i = 0; i < pendingMemories.Count; i++)
                    {
                        var v = vectors[i];
                        if (v.Values.Length > 0)
                        {
                            updates.Add((pendingMemories[i].Id, VectorMath.ToBytes(v.Values), v.Model, v.Dimensions));
                        }
                    }

                    if (updates.Count > 0)
                    {
                        await memoryStore.UpdateEmbeddingsAsync(updates, cancellationToken);
                        embeddedMemories = updates.Count;
                    }
                }
            }
        }

        return new KnowledgeReindexResponse(
            embeddedChunks,
            embeddedMemories,
            true,
            $"已为 {embeddedChunks} 个知识分块和 {embeddedMemories} 条长期记忆生成向量索引。");
    }

    private async Task<IReadOnlyList<KnowledgeChunk>> BuildChunksWithOptionalEmbeddingsAsync(
        KnowledgeDocument doc,
        long nowMs,
        CancellationToken cancellationToken)
    {
        var drafts = KnowledgeChunker.Chunk(doc.Content);
        if (drafts.Count == 0)
        {
            return [];
        }

        IReadOnlyList<EmbeddingVector>? vectors = null;
        if (embeddingGenerator.IsConfigured)
        {
            try
            {
                var inputs = drafts.Select(d =>
                    string.IsNullOrWhiteSpace(d.HeadingPath)
                        ? $"{doc.Title}\n\n{d.Content}"
                        : $"{doc.Title} > {d.HeadingPath}\n\n{d.Content}").ToArray();
                vectors = await embeddingGenerator.GenerateAsync(inputs, cancellationToken);
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                vectors = null;
            }
        }

        var chunks = new List<KnowledgeChunk>(drafts.Count);
        for (var i = 0; i < drafts.Count; i++)
        {
            var draft = drafts[i];
            var chunk = KnowledgeChunk.Create(
                Guid.CreateVersion7(),
                doc.UserId,
                doc.Id,
                draft.ChunkIndex,
                draft.HeadingPath,
                draft.Content,
                draft.CharOffset,
                draft.TokenEstimate,
                nowMs);

            if (vectors is not null && i < vectors.Count && vectors[i].Values.Length > 0)
            {
                var vec = vectors[i];
                chunk.SetEmbedding(VectorMath.ToBytes(vec.Values), vec.Model, vec.Dimensions);
            }

            chunks.Add(chunk);
        }

        return chunks;
    }

    private static KnowledgeDocumentResponse MapToSummary(KnowledgeDocument doc) => new(
        doc.Id,
        doc.FolderSourceId,
        ToWireSourceKind(doc.SourceKind),
        doc.Title,
        doc.ContentType,
        doc.SourceRef,
        DeserializeStringList(doc.TagsJson),
        doc.ChunkCount,
        doc.Content.Length,
        doc.Status.ToString().ToLowerInvariant(),
        doc.LastError,
        doc.CreatedAtMs,
        doc.UpdatedAtMs);

    private static KnowledgeDocumentDetailResponse MapToDetail(KnowledgeDocument doc) => new(
        doc.Id,
        doc.FolderSourceId,
        ToWireSourceKind(doc.SourceKind),
        doc.Title,
        doc.Content,
        doc.ContentType,
        doc.SourceRef,
        DeserializeStringList(doc.TagsJson),
        doc.ChunkCount,
        doc.Status.ToString().ToLowerInvariant(),
        doc.LastError,
        doc.CreatedAtMs,
        doc.UpdatedAtMs);

    private static KnowledgeFolderSourceResponse MapFolderToResponse(KnowledgeFolderSource source) => new(
        source.Id,
        source.Name,
        source.RootPath,
        DeserializeStringList(source.IncludeExtensionsJson),
        source.Enabled,
        source.AutoSyncIntervalMinutes,
        source.LastSyncedAtMs,
        source.LastSyncSummary,
        source.LastSyncError,
        source.CreatedAtMs,
        source.UpdatedAtMs);

    public static string ToWireSourceKind(KnowledgeSourceKind kind) => kind switch
    {
        KnowledgeSourceKind.Note => "note",
        KnowledgeSourceKind.Upload => "upload",
        KnowledgeSourceKind.Attachment => "attachment",
        KnowledgeSourceKind.LocalFolder => "localFolder",
        _ => "note"
    };

    private static bool TryParseSourceKind(string raw, out KnowledgeSourceKind kind)
    {
        switch (raw.Trim().ToLowerInvariant())
        {
            case "note":
                kind = KnowledgeSourceKind.Note;
                return true;
            case "upload":
                kind = KnowledgeSourceKind.Upload;
                return true;
            case "attachment":
                kind = KnowledgeSourceKind.Attachment;
                return true;
            case "localfolder":
            case "local_folder":
            case "folder":
                kind = KnowledgeSourceKind.LocalFolder;
                return true;
            default:
                kind = default;
                return false;
        }
    }

    private static string[] NormalizeTags(IReadOnlyList<string>? tags) =>
        tags is null
            ? []
            : tags.Where(t => !string.IsNullOrWhiteSpace(t))
                .Select(t => t.Trim())
                .Select(t => t.Length > MaxTagLength ? t[..MaxTagLength] : t)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(MaxTags)
                .ToArray();

    private static string[] NormalizeExtensions(IReadOnlyList<string>? extensions)
    {
        if (extensions is null || extensions.Count == 0)
        {
            return DefaultExtensions.ToArray();
        }

        var normalized = extensions
            .Where(e => !string.IsNullOrWhiteSpace(e))
            .Select(e => e.Trim().ToLowerInvariant())
            .Select(e => e.StartsWith('.') ? e : "." + e)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(32)
            .ToArray();

        return normalized.Length > 0 ? normalized : DefaultExtensions.ToArray();
    }

    private static string[] DeserializeStringList(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<string[]>(json, JsonOptions) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static bool IsTextMimeType(string contentType) =>
        contentType.StartsWith("text/", StringComparison.OrdinalIgnoreCase)
        || TextApplicationMimeTypes.Contains(contentType);

    private static bool IsSupportedDocumentMimeType(string contentType) =>
        IsTextMimeType(contentType)
        || string.Equals(contentType, "application/pdf", StringComparison.OrdinalIgnoreCase);

    private static string StripDataUriPrefix(string value)
    {
        if (value.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            var commaIndex = value.IndexOf(',');
            if (commaIndex >= 0 && commaIndex + 1 < value.Length)
            {
                return value[(commaIndex + 1)..];
            }
        }

        return value;
    }

    private static string? DecodeUtf8Bounded(byte[] bytes, int maxChars)
    {
        var text = Encoding.UTF8.GetString(bytes).Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        return text.Length <= maxChars ? text : text[..maxChars];
    }

    private static string ComputeSha256(string content) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    private static KnowledgeOperation<T> Succeeded<T>(T value) => new(KnowledgeOperationStatus.Succeeded, value);

    private static KnowledgeOperation<T> Invalid<T>(string detail) => new(KnowledgeOperationStatus.Invalid, Detail: detail);

    private static KnowledgeOperation<T> NotFound<T>(string detail) => new(KnowledgeOperationStatus.NotFound, Detail: detail);
}
