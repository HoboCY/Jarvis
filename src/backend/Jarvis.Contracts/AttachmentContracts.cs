namespace Jarvis.Contracts;

public sealed record UploadAttachmentRequest(
    string FileName,
    string ContentType,
    string Base64Data,
    Guid? ConversationId = null);

public sealed record AttachmentResponse(
    Guid Id,
    Guid? ConversationId,
    string FileName,
    string ContentType,
    long SizeBytes,
    bool IsImage,
    bool HasExtractedText,
    int ExtractedTextLength,
    long CreatedAtMs);

public sealed record AttachmentListResponse(IReadOnlyList<AttachmentResponse> Items);
