using Jarvis.Application.Attachments;
using Microsoft.Extensions.Options;

namespace Jarvis.Infrastructure.Attachments;

public sealed class AttachmentsOptions
{
    public const string SectionName = "Attachments";

    public string StorageDirectory { get; set; } = "attachments";
}

public sealed class FileSystemAttachmentBlobStore(IOptions<AttachmentsOptions> options) : IAttachmentBlobStore
{
    public async Task<string> SaveAsync(
        Guid attachmentId,
        string safeExtension,
        byte[] bytes,
        CancellationToken cancellationToken)
    {
        var root = ResolveRootDirectory();
        Directory.CreateDirectory(root);

        var fileName = $"{attachmentId:N}{safeExtension}";
        var fullPath = Path.Combine(root, fileName);
        await File.WriteAllBytesAsync(fullPath, bytes, cancellationToken);
        return fileName;
    }

    public async Task<byte[]?> ReadAsync(string storagePath, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(storagePath))
        {
            return null;
        }

        var fullPath = ResolveSafePath(storagePath);
        if (fullPath is null || !File.Exists(fullPath))
        {
            return null;
        }

        return await File.ReadAllBytesAsync(fullPath, cancellationToken);
    }

    public Task DeleteAsync(string storagePath, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(storagePath))
        {
            var fullPath = ResolveSafePath(storagePath);
            if (fullPath is not null && File.Exists(fullPath))
            {
                File.Delete(fullPath);
            }
        }

        return Task.CompletedTask;
    }

    private string ResolveRootDirectory()
    {
        var configured = string.IsNullOrWhiteSpace(options.Value.StorageDirectory)
            ? "attachments"
            : options.Value.StorageDirectory.Trim();
        return Path.IsPathFullyQualified(configured)
            ? configured
            : Path.Combine(AppContext.BaseDirectory, configured);
    }

    private string? ResolveSafePath(string storagePath)
    {
        var fileName = Path.GetFileName(storagePath.Trim());
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        var root = Path.GetFullPath(ResolveRootDirectory());
        var combined = Path.GetFullPath(Path.Combine(root, fileName));
        return combined.StartsWith(root, StringComparison.Ordinal) ? combined : null;
    }
}
