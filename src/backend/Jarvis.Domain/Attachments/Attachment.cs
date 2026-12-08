namespace Jarvis.Domain.Attachments;

public sealed class Attachment
{
    private Attachment()
    {
    }

    private Attachment(
        Guid id,
        Guid userId,
        Guid? conversationId,
        string fileName,
        string contentType,
        long sizeBytes,
        string sha256,
        string storagePath,
        string? extractedText,
        long createdAtMs)
    {
        Id = id;
        UserId = userId;
        ConversationId = conversationId;
        FileName = fileName;
        ContentType = contentType;
        SizeBytes = sizeBytes;
        Sha256 = sha256;
        StoragePath = storagePath;
        ExtractedText = extractedText;
        CreatedAtMs = createdAtMs;
    }

    public Guid Id { get; private set; }

    public Guid UserId { get; private set; }

    public Guid? ConversationId { get; private set; }

    public string FileName { get; private set; } = string.Empty;

    public string ContentType { get; private set; } = string.Empty;

    public long SizeBytes { get; private set; }

    public string Sha256 { get; private set; } = string.Empty;

    public string StoragePath { get; private set; } = string.Empty;

    public string? ExtractedText { get; private set; }

    public long CreatedAtMs { get; private set; }

    public long Version { get; private set; }

    public static Attachment Create(
        Guid id,
        Guid userId,
        Guid? conversationId,
        string fileName,
        string contentType,
        long sizeBytes,
        string sha256,
        string storagePath,
        string? extractedText,
        long nowMs)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(id, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(userId, Guid.Empty);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentException.ThrowIfNullOrWhiteSpace(contentType);
        ArgumentOutOfRangeException.ThrowIfNegative(sizeBytes);
        ArgumentException.ThrowIfNullOrWhiteSpace(sha256);
        ArgumentException.ThrowIfNullOrWhiteSpace(storagePath);
        ArgumentOutOfRangeException.ThrowIfNegative(nowMs);

        var trimmedName = fileName.Trim();
        if (trimmedName.Length > 256)
        {
            trimmedName = trimmedName[..256];
        }

        var trimmedType = contentType.Trim();
        if (trimmedType.Length > 128)
        {
            trimmedType = trimmedType[..128];
        }

        var trimmedSha = sha256.Trim();
        if (trimmedSha.Length > 64)
        {
            trimmedSha = trimmedSha[..64];
        }

        var trimmedPath = storagePath.Trim();
        if (trimmedPath.Length > 1_000)
        {
            throw new ArgumentException("StoragePath must be at most 1000 characters.", nameof(storagePath));
        }

        string? trimmedText = null;
        if (!string.IsNullOrWhiteSpace(extractedText))
        {
            trimmedText = extractedText.Length <= 64_000 ? extractedText : extractedText[..64_000];
        }

        return new Attachment(
            id,
            userId,
            conversationId is Guid cid && cid != Guid.Empty ? cid : null,
            trimmedName,
            trimmedType,
            sizeBytes,
            trimmedSha,
            trimmedPath,
            trimmedText,
            nowMs);
    }
}
