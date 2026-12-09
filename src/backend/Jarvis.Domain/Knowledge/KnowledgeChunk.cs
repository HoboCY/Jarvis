namespace Jarvis.Domain.Knowledge;

public sealed class KnowledgeChunk
{
    private KnowledgeChunk()
    {
    }

    private KnowledgeChunk(
        Guid id,
        Guid userId,
        Guid documentId,
        int chunkIndex,
        string? headingPath,
        string content,
        int charOffset,
        int tokenEstimate,
        long nowMs)
    {
        Id = id;
        UserId = userId;
        DocumentId = documentId;
        ChunkIndex = chunkIndex;
        HeadingPath = headingPath;
        Content = content;
        CharOffset = charOffset;
        TokenEstimate = tokenEstimate;
        CreatedAtMs = nowMs;
    }

    public Guid Id { get; private set; }

    public Guid UserId { get; private set; }

    public Guid DocumentId { get; private set; }

    public int ChunkIndex { get; private set; }

    public string? HeadingPath { get; private set; }

    public string Content { get; private set; } = string.Empty;

    public int CharOffset { get; private set; }

    public int TokenEstimate { get; private set; }

    public byte[]? EmbeddingBytes { get; private set; }

    public string? EmbeddingModel { get; private set; }

    public int? EmbeddingDimensions { get; private set; }

    public long CreatedAtMs { get; private set; }

    public static KnowledgeChunk Create(
        Guid id,
        Guid userId,
        Guid documentId,
        int chunkIndex,
        string? headingPath,
        string content,
        int charOffset,
        int tokenEstimate,
        long nowMs)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(id, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(userId, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(documentId, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfNegative(chunkIndex);
        ArgumentException.ThrowIfNullOrWhiteSpace(content);
        ArgumentOutOfRangeException.ThrowIfNegative(charOffset);
        ArgumentOutOfRangeException.ThrowIfNegative(tokenEstimate);
        ArgumentOutOfRangeException.ThrowIfNegative(nowMs);

        return new KnowledgeChunk(
            id,
            userId,
            documentId,
            chunkIndex,
            string.IsNullOrWhiteSpace(headingPath) ? null : headingPath.Trim(),
            content,
            charOffset,
            tokenEstimate,
            nowMs);
    }

    public void SetEmbedding(byte[] embeddingBytes, string model, int dimensions)
    {
        ArgumentNullException.ThrowIfNull(embeddingBytes);
        if (embeddingBytes.Length == 0)
        {
            throw new ArgumentException("Embedding bytes cannot be empty.", nameof(embeddingBytes));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(dimensions, 0);

        EmbeddingBytes = embeddingBytes;
        EmbeddingModel = model.Trim();
        EmbeddingDimensions = dimensions;
    }
}
