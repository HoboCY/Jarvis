namespace Jarvis.Contracts;

public sealed record KnowledgeDocumentResponse(
    Guid Id,
    Guid? FolderSourceId,
    string SourceKind,
    string Title,
    string ContentType,
    string? SourceRef,
    IReadOnlyList<string> Tags,
    int ChunkCount,
    int ContentLength,
    string Status,
    string? LastError,
    long CreatedAtMs,
    long UpdatedAtMs);

public sealed record KnowledgeDocumentDetailResponse(
    Guid Id,
    Guid? FolderSourceId,
    string SourceKind,
    string Title,
    string Content,
    string ContentType,
    string? SourceRef,
    IReadOnlyList<string> Tags,
    int ChunkCount,
    string Status,
    string? LastError,
    long CreatedAtMs,
    long UpdatedAtMs);

public sealed record KnowledgeDocumentListResponse(
    IReadOnlyList<KnowledgeDocumentResponse> Items);

public sealed record UpsertKnowledgeNoteRequest(
    string Title,
    string Content,
    IReadOnlyList<string>? Tags = null);

public sealed record UploadKnowledgeDocumentRequest(
    string FileName,
    string ContentType,
    string Base64Data,
    string? Title = null,
    IReadOnlyList<string>? Tags = null);

public sealed record IngestAttachmentKnowledgeRequest(
    string? Title = null,
    IReadOnlyList<string>? Tags = null);

public sealed record KnowledgeSearchRequest(
    string Query,
    int? TopK = null,
    string? SourceKind = null,
    string? Tag = null);

public sealed record KnowledgeSearchHitResponse(
    Guid DocumentId,
    Guid ChunkId,
    string DocumentTitle,
    string SourceKind,
    string? SourceRef,
    string? HeadingPath,
    int ChunkIndex,
    string Snippet,
    double Score,
    double? FtsScore,
    double? VectorScore,
    IReadOnlyList<string> Tags);

public sealed record KnowledgeSearchResponse(
    string Query,
    string SearchMode,
    IReadOnlyList<KnowledgeSearchHitResponse> Hits);

public sealed record KnowledgeFolderSourceResponse(
    Guid Id,
    string Name,
    string RootPath,
    IReadOnlyList<string> IncludeExtensions,
    bool Enabled,
    int AutoSyncIntervalMinutes,
    long? LastSyncedAtMs,
    string? LastSyncSummary,
    string? LastSyncError,
    long CreatedAtMs,
    long UpdatedAtMs);

public sealed record KnowledgeFolderSourceListResponse(
    IReadOnlyList<KnowledgeFolderSourceResponse> Items);

public sealed record UpsertKnowledgeFolderSourceRequest(
    string Name,
    string RootPath,
    IReadOnlyList<string>? IncludeExtensions = null,
    bool Enabled = true,
    int AutoSyncIntervalMinutes = 30);

public sealed record KnowledgeFolderSyncResponse(
    Guid SourceId,
    int ScannedFiles,
    int AddedDocuments,
    int UpdatedDocuments,
    int UnchangedDocuments,
    int DeletedDocuments,
    int FailedFiles,
    string Summary);

public sealed record KnowledgeStatusResponse(
    int DocumentCount,
    int ChunkCount,
    int EmbeddedChunkCount,
    int FolderSourceCount,
    int ActiveMemoryCount,
    int EmbeddedMemoryCount,
    bool EmbeddingConfigured,
    string EmbeddingProvider,
    string? EmbeddingModel);

public sealed record KnowledgeReindexResponse(
    int EmbeddedChunks,
    int EmbeddedMemories,
    bool EmbeddingConfigured,
    string? Detail);
