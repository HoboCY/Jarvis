using Jarvis.Domain.Attachments;

namespace Jarvis.Application.Attachments;

public sealed record ResolvedTurnAttachment(
    Guid Id,
    string FileName,
    string ContentType,
    bool IsImage,
    byte[]? ImageBytes,
    string? ExtractedText,
    string AttachmentRef);

public interface IAttachmentStore
{
    Task<IReadOnlyList<Attachment>> ListAsync(
        Guid userId,
        Guid? conversationId,
        int limit,
        CancellationToken cancellationToken);

    Task<Attachment?> GetAsync(
        Guid userId,
        Guid attachmentId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<Attachment>> GetManyAsync(
        Guid userId,
        IReadOnlyList<Guid> attachmentIds,
        CancellationToken cancellationToken);

    Task AddAsync(Attachment attachment, CancellationToken cancellationToken);

    Task<bool> DeleteAsync(Guid userId, Guid attachmentId, CancellationToken cancellationToken);
}

public interface IAttachmentBlobStore
{
    Task<string> SaveAsync(
        Guid attachmentId,
        string safeExtension,
        byte[] bytes,
        CancellationToken cancellationToken);

    Task<byte[]?> ReadAsync(string storagePath, CancellationToken cancellationToken);

    Task DeleteAsync(string storagePath, CancellationToken cancellationToken);
}
