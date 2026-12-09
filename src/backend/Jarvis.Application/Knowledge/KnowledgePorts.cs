using Jarvis.Domain.Knowledge;

namespace Jarvis.Application.Knowledge;

public sealed record EmbeddingVector(
    float[] Values,
    string Model,
    int Dimensions);

public interface IKnowledgeEmbeddingGenerator
{
    bool IsConfigured { get; }

    string ProviderName { get; }

    string? ModelName { get; }

    Task<IReadOnlyList<EmbeddingVector>?> GenerateAsync(
        IReadOnlyList<string> inputs,
        CancellationToken cancellationToken);
}

public sealed record KnowledgeStatusCounts(
    int DocumentCount,
    int ChunkCount,
    int EmbeddedChunkCount,
    int FolderSourceCount);

public sealed record KnowledgeChunkEmbeddingTarget(
    Guid ChunkId,
    string Content);

public sealed record ScannedFolderFile(
    string RelativePath,
    string FileName,
    string ContentType,
    string Content,
    string ContentSha256);

public interface IKnowledgeFolderReader
{
    IReadOnlyList<ScannedFolderFile> ScanDirectory(
        string rootPath,
        IReadOnlySet<string> allowedExtensions,
        int maxFiles,
        long maxFileBytes);
}

public interface IKnowledgeStore
{
    Task<IReadOnlyList<KnowledgeDocument>> ListDocumentsAsync(
        Guid userId,
        KnowledgeSourceKind? sourceKind,
        string? tag,
        int limit,
        CancellationToken cancellationToken);

    Task<KnowledgeDocument?> GetDocumentAsync(
        Guid userId,
        Guid documentId,
        CancellationToken cancellationToken);

    Task<KnowledgeDocument?> FindBySourceRefAsync(
        Guid userId,
        KnowledgeSourceKind sourceKind,
        string sourceRef,
        CancellationToken cancellationToken);

    Task<KnowledgeDocument?> FindBySha256Async(
        Guid userId,
        KnowledgeSourceKind sourceKind,
        string contentSha256,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<KnowledgeDocument>> ListByFolderSourceAsync(
        Guid userId,
        Guid folderSourceId,
        CancellationToken cancellationToken);

    Task SaveDocumentWithChunksAsync(
        KnowledgeDocument document,
        IReadOnlyList<KnowledgeChunk> chunks,
        bool isNewDocument,
        CancellationToken cancellationToken);

    Task<bool> DeleteDocumentAsync(
        Guid userId,
        Guid documentId,
        CancellationToken cancellationToken);

    Task<HybridFusionResult> HybridSearchAsync(
        Guid userId,
        string? ftsMatchQuery,
        ReadOnlyMemory<float>? queryEmbedding,
        string? embeddingModel,
        int topK,
        KnowledgeSourceKind? sourceKind,
        string? tag,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<KnowledgeFolderSource>> ListFolderSourcesAsync(
        Guid userId,
        CancellationToken cancellationToken);

    Task<KnowledgeFolderSource?> GetFolderSourceAsync(
        Guid userId,
        Guid sourceId,
        CancellationToken cancellationToken);

    Task<KnowledgeFolderSource?> FindFolderSourceByNameAsync(
        Guid userId,
        string name,
        CancellationToken cancellationToken);

    Task SaveFolderSourceAsync(
        KnowledgeFolderSource source,
        bool isNew,
        CancellationToken cancellationToken);

    Task<bool> DeleteFolderSourceAsync(
        Guid userId,
        Guid sourceId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<KnowledgeFolderSource>> ListDueFolderSourcesAsync(
        long nowMs,
        CancellationToken cancellationToken);

    Task<KnowledgeStatusCounts> GetStatusCountsAsync(
        Guid userId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<KnowledgeChunkEmbeddingTarget>> ListChunksMissingEmbeddingAsync(
        Guid userId,
        int limit,
        CancellationToken cancellationToken);

    Task UpdateChunkEmbeddingsAsync(
        IReadOnlyList<(Guid ChunkId, byte[] EmbeddingBytes, string Model, int Dimensions)> updates,
        CancellationToken cancellationToken);
}
