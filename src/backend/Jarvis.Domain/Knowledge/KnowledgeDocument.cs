namespace Jarvis.Domain.Knowledge;

public enum KnowledgeSourceKind
{
    Note,
    Upload,
    Attachment,
    LocalFolder
}

public enum KnowledgeDocumentStatus
{
    Pending,
    Indexed,
    Failed
}

public sealed class KnowledgeDocument
{
    private KnowledgeDocument()
    {
    }

    private KnowledgeDocument(
        Guid id,
        Guid userId,
        Guid? folderSourceId,
        KnowledgeSourceKind sourceKind,
        string title,
        string content,
        string contentType,
        string? sourceRef,
        string contentSha256,
        string tagsJson,
        long nowMs)
    {
        Id = id;
        UserId = userId;
        FolderSourceId = folderSourceId;
        SourceKind = sourceKind;
        Title = title;
        Content = content;
        ContentType = contentType;
        SourceRef = sourceRef;
        ContentSha256 = contentSha256;
        TagsJson = tagsJson;
        ChunkCount = 0;
        Status = KnowledgeDocumentStatus.Pending;
        CreatedAtMs = nowMs;
        UpdatedAtMs = nowMs;
    }

    public Guid Id { get; private set; }

    public Guid UserId { get; private set; }

    public Guid? FolderSourceId { get; private set; }

    public KnowledgeSourceKind SourceKind { get; private set; }

    public string Title { get; private set; } = string.Empty;

    public string Content { get; private set; } = string.Empty;

    public string ContentType { get; private set; } = string.Empty;

    public string? SourceRef { get; private set; }

    public string ContentSha256 { get; private set; } = string.Empty;

    public string TagsJson { get; private set; } = "[]";

    public int ChunkCount { get; private set; }

    public KnowledgeDocumentStatus Status { get; private set; }

    public string? LastError { get; private set; }

    public long CreatedAtMs { get; private set; }

    public long UpdatedAtMs { get; private set; }

    public long Version { get; private set; }

    public static KnowledgeDocument Create(
        Guid id,
        Guid userId,
        Guid? folderSourceId,
        KnowledgeSourceKind sourceKind,
        string title,
        string content,
        string contentType,
        string? sourceRef,
        string contentSha256,
        string tagsJson,
        long nowMs)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(id, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(userId, Guid.Empty);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentException.ThrowIfNullOrWhiteSpace(contentType);
        ArgumentException.ThrowIfNullOrWhiteSpace(contentSha256);
        ArgumentOutOfRangeException.ThrowIfNegative(nowMs);

        return new KnowledgeDocument(
            id,
            userId,
            folderSourceId,
            sourceKind,
            title.Trim(),
            content,
            contentType.Trim(),
            string.IsNullOrWhiteSpace(sourceRef) ? null : sourceRef.Trim(),
            contentSha256.Trim(),
            string.IsNullOrWhiteSpace(tagsJson) ? "[]" : tagsJson,
            nowMs);
    }

    public void UpdateContent(
        string title,
        string content,
        string contentType,
        string contentSha256,
        string tagsJson,
        long nowMs)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentException.ThrowIfNullOrWhiteSpace(contentType);
        ArgumentException.ThrowIfNullOrWhiteSpace(contentSha256);
        ArgumentOutOfRangeException.ThrowIfNegative(nowMs);

        Title = title.Trim();
        Content = content;
        ContentType = contentType.Trim();
        ContentSha256 = contentSha256.Trim();
        TagsJson = string.IsNullOrWhiteSpace(tagsJson) ? "[]" : tagsJson;
        Status = KnowledgeDocumentStatus.Pending;
        LastError = null;
        UpdatedAtMs = nowMs;
    }

    public void MarkIndexed(int chunkCount, long nowMs)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(chunkCount);
        ArgumentOutOfRangeException.ThrowIfNegative(nowMs);

        ChunkCount = chunkCount;
        Status = KnowledgeDocumentStatus.Indexed;
        LastError = null;
        UpdatedAtMs = nowMs;
    }

    public void MarkFailed(string error, long nowMs)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(error);
        ArgumentOutOfRangeException.ThrowIfNegative(nowMs);

        Status = KnowledgeDocumentStatus.Failed;
        LastError = error.Trim();
        UpdatedAtMs = nowMs;
    }
}
