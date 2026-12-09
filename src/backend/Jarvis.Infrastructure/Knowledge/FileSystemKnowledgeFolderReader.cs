using System.Security.Cryptography;
using System.Text;
using Jarvis.Application.Attachments;
using Jarvis.Application.Knowledge;

namespace Jarvis.Infrastructure.Knowledge;

public sealed class FileSystemKnowledgeFolderReader : IKnowledgeFolderReader
{
    private static readonly HashSet<string> IgnoredDirectoryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git",
        ".hg",
        ".svn",
        "node_modules",
        "bin",
        "obj",
        ".obsidian",
        ".trash",
        ".vs",
        ".idea",
        "dist",
        "out"
    };

    public IReadOnlyList<ScannedFolderFile> ScanDirectory(
        string rootPath,
        IReadOnlySet<string> allowedExtensions,
        int maxFiles,
        long maxFileBytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        if (!Path.IsPathFullyQualified(rootPath))
        {
            throw new ArgumentException("Root path must be absolute.", nameof(rootPath));
        }

        var canonicalRoot = Path.GetFullPath(rootPath);
        if (!Directory.Exists(canonicalRoot))
        {
            throw new DirectoryNotFoundException($"Directory not found: {canonicalRoot}");
        }

        var rootPrefix = canonicalRoot.EndsWith(Path.DirectorySeparatorChar)
            ? canonicalRoot
            : canonicalRoot + Path.DirectorySeparatorChar;

        var results = new List<ScannedFolderFile>();
        var queue = new Queue<string>();
        queue.Enqueue(canonicalRoot);

        while (queue.Count > 0 && results.Count < maxFiles)
        {
            var currentDir = queue.Dequeue();
            IEnumerable<string> subDirs;
            try
            {
                subDirs = Directory.EnumerateDirectories(currentDir);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                continue;
            }

            foreach (var subDir in subDirs)
            {
                var info = new DirectoryInfo(subDir);
                if (info.Attributes.HasFlag(FileAttributes.ReparsePoint) || IgnoredDirectoryNames.Contains(info.Name))
                {
                    continue;
                }

                var fullSubDir = Path.GetFullPath(subDir);
                if (fullSubDir.StartsWith(rootPrefix, StringComparison.Ordinal))
                {
                    queue.Enqueue(fullSubDir);
                }
            }

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(currentDir);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                continue;
            }

            foreach (var filePath in files)
            {
                if (results.Count >= maxFiles)
                {
                    break;
                }

                var info = new FileInfo(filePath);
                if (!info.Exists || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    continue;
                }

                var fullPath = Path.GetFullPath(filePath);
                if (!fullPath.StartsWith(rootPrefix, StringComparison.Ordinal))
                {
                    continue;
                }

                var ext = info.Extension;
                if (string.IsNullOrEmpty(ext) || !allowedExtensions.Contains(ext))
                {
                    continue;
                }

                if (info.Length <= 0 || info.Length > maxFileBytes)
                {
                    continue;
                }

                byte[] bytes;
                try
                {
                    bytes = File.ReadAllBytes(fullPath);
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
                {
                    continue;
                }

                var contentType = ResolveContentType(ext);
                var content = string.Equals(ext, ".pdf", StringComparison.OrdinalIgnoreCase)
                    ? PdfTextExtractor.TryExtractText(bytes, KnowledgeService.MaxContentChars)
                    : DecodeUtf8(bytes, KnowledgeService.MaxContentChars);
                if (string.IsNullOrWhiteSpace(content))
                {
                    continue;
                }

                var relative = Path.GetRelativePath(canonicalRoot, fullPath).Replace('\\', '/');
                var sha256 = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
                results.Add(new ScannedFolderFile(relative, info.Name, contentType, content, sha256));
            }
        }

        return results;
    }

    private static string ResolveContentType(string ext) => ext.ToLowerInvariant() switch
    {
        ".md" or ".markdown" => "text/markdown",
        ".pdf" => "application/pdf",
        ".json" => "application/json",
        ".yaml" or ".yml" => "application/x-yaml",
        ".ts" or ".tsx" => "application/typescript",
        ".js" => "application/javascript",
        _ => "text/plain"
    };

    private static string? DecodeUtf8(byte[] bytes, int maxChars)
    {
        var text = Encoding.UTF8.GetString(bytes).Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        return text.Length <= maxChars ? text : text[..maxChars];
    }
}
