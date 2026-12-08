using System.Security.Cryptography;
using System.Text;
using Jarvis.Contracts;
using Jarvis.Domain.Attachments;

namespace Jarvis.Application.Attachments;

public enum AttachmentOperationStatus
{
    Succeeded,
    NotFound,
    Invalid
}

public sealed record AttachmentOperation<T>(
    AttachmentOperationStatus Status,
    T? Value = default,
    string? Detail = null);

public sealed class AttachmentService(
    IAttachmentStore store,
    IAttachmentBlobStore blobStore,
    TimeProvider timeProvider)
{
    public const int MaxBytes = 10 * 1024 * 1024;
    public const int MaxExtractedChars = 32_000;
    public const int MaxAttachmentsPerTurn = 8;

    private static readonly HashSet<string> ImageMimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/png",
        "image/jpeg",
        "image/webp",
        "image/gif"
    };

    private static readonly HashSet<string> TextApplicationMimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "application/json",
        "application/xml",
        "application/javascript",
        "application/typescript",
        "application/x-yaml"
    };

    public async Task<AttachmentListResponse> ListAsync(
        Guid userId,
        Guid? conversationId,
        int limit,
        CancellationToken cancellationToken)
    {
        var items = await store.ListAsync(userId, conversationId, Math.Clamp(limit <= 0 ? 50 : limit, 1, 100), cancellationToken);
        return new AttachmentListResponse(items.Select(MapToResponse).ToArray());
    }

    public async Task<AttachmentOperation<AttachmentResponse>> UploadAsync(
        Guid userId,
        UploadAttachmentRequest? request,
        CancellationToken cancellationToken)
    {
        if (request is null
            || string.IsNullOrWhiteSpace(request.FileName)
            || string.IsNullOrWhiteSpace(request.ContentType)
            || string.IsNullOrWhiteSpace(request.Base64Data))
        {
            return new(AttachmentOperationStatus.Invalid, Detail: "FileName, ContentType, and Base64Data are required.");
        }

        var contentType = request.ContentType.Split(';')[0].Trim().ToLowerInvariant();
        if (!IsSupportedMimeType(contentType))
        {
            return new(AttachmentOperationStatus.Invalid, Detail: $"Unsupported attachment content type '{contentType}'.");
        }

        var base64 = StripDataUriPrefix(request.Base64Data.Trim());
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(base64);
        }
        catch (FormatException)
        {
            return new(AttachmentOperationStatus.Invalid, Detail: "Base64Data is not valid base64.");
        }

        if (bytes.Length == 0 || bytes.Length > MaxBytes)
        {
            return new(AttachmentOperationStatus.Invalid, Detail: $"Attachment size must be between 1 byte and {MaxBytes} bytes.");
        }

        var safeFileName = Path.GetFileName(request.FileName.Trim());
        if (string.IsNullOrWhiteSpace(safeFileName))
        {
            safeFileName = "attachment";
        }

        var ext = Path.GetExtension(safeFileName);
        if (string.IsNullOrWhiteSpace(ext) || ext.Length > 16)
        {
            ext = contentType switch
            {
                "image/png" => ".png",
                "image/jpeg" => ".jpg",
                "image/webp" => ".webp",
                "image/gif" => ".gif",
                "application/pdf" => ".pdf",
                _ => ".txt"
            };
        }

        string? extractedText = null;
        if (string.Equals(contentType, "application/pdf", StringComparison.OrdinalIgnoreCase))
        {
            extractedText = PdfTextExtractor.TryExtractText(bytes, MaxExtractedChars);
        }
        else if (IsTextMimeType(contentType))
        {
            extractedText = DecodeUtf8Bounded(bytes, MaxExtractedChars);
        }

        var id = Guid.CreateVersion7();
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var storagePath = await blobStore.SaveAsync(id, ext, bytes, cancellationToken);
        var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();

        var attachment = Attachment.Create(
            id,
            userId,
            request.ConversationId,
            safeFileName,
            contentType,
            bytes.Length,
            sha256,
            storagePath,
            extractedText,
            nowMs);

        await store.AddAsync(attachment, cancellationToken);
        return new(AttachmentOperationStatus.Succeeded, MapToResponse(attachment));
    }

    public async Task<bool> DeleteAsync(
        Guid userId,
        Guid attachmentId,
        CancellationToken cancellationToken)
    {
        if (attachmentId == Guid.Empty)
        {
            return false;
        }

        var existing = await store.GetAsync(userId, attachmentId, cancellationToken);
        if (existing is null)
        {
            return false;
        }

        var deleted = await store.DeleteAsync(userId, attachmentId, cancellationToken);
        if (deleted)
        {
            await blobStore.DeleteAsync(existing.StoragePath, cancellationToken);
        }

        return deleted;
    }

    public async Task<IReadOnlyList<ResolvedTurnAttachment>> ResolveForTurnAsync(
        Guid userId,
        IReadOnlyList<Guid>? attachmentIds,
        CancellationToken cancellationToken)
    {
        if (attachmentIds is null || attachmentIds.Count == 0)
        {
            return [];
        }

        var boundedIds = attachmentIds
            .Where(id => id != Guid.Empty)
            .Distinct()
            .Take(MaxAttachmentsPerTurn)
            .ToArray();
        if (boundedIds.Length == 0)
        {
            return [];
        }

        var records = await store.GetManyAsync(userId, boundedIds, cancellationToken);
        var byId = records.ToDictionary(r => r.Id);
        var resolved = new List<ResolvedTurnAttachment>(boundedIds.Length);

        foreach (var id in boundedIds)
        {
            if (!byId.TryGetValue(id, out var record))
            {
                continue;
            }

            var isImage = IsImageMimeType(record.ContentType);
            byte[]? imageBytes = null;
            if (isImage)
            {
                imageBytes = await blobStore.ReadAsync(record.StoragePath, cancellationToken);
            }

            resolved.Add(new ResolvedTurnAttachment(
                record.Id,
                record.FileName,
                record.ContentType,
                isImage,
                imageBytes,
                record.ExtractedText,
                $"attachment:{record.Id:D}"));
        }

        return resolved;
    }

    public static bool IsImageMimeType(string contentType) => ImageMimeTypes.Contains(contentType);

    private static bool IsTextMimeType(string contentType) =>
        contentType.StartsWith("text/", StringComparison.OrdinalIgnoreCase)
        || TextApplicationMimeTypes.Contains(contentType);

    private static bool IsSupportedMimeType(string contentType) =>
        IsImageMimeType(contentType)
        || IsTextMimeType(contentType)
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

    internal static AttachmentResponse MapToResponse(Attachment item) => new(
        Id: item.Id,
        ConversationId: item.ConversationId,
        FileName: item.FileName,
        ContentType: item.ContentType,
        SizeBytes: item.SizeBytes,
        IsImage: IsImageMimeType(item.ContentType),
        HasExtractedText: !string.IsNullOrWhiteSpace(item.ExtractedText),
        ExtractedTextLength: item.ExtractedText?.Length ?? 0,
        CreatedAtMs: item.CreatedAtMs);
}
