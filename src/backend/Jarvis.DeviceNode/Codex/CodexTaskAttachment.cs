using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Jarvis.Application.Devices;
using Microsoft.Win32.SafeHandles;

namespace Jarvis.DeviceNode.Codex;

internal static class CodexTaskAttachment
{
    internal const string Name = "read_task_attachment";
    private const int MaximumBytes = 16 * 1024;
    private static readonly string[] RequiredArguments = ["attachmentIndex"];
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static JsonNode Specification() => JsonSerializer.SerializeToNode(new
    {
        type = "function",
        name = Name,
        description = "After the user answers, read the explicitly attached UTF-8 text file by its zero-based attachment index.",
        inputSchema = new
        {
            type = "object",
            properties = new { attachmentIndex = new { type = "integer", minimum = 0, maximum = 99 } },
            required = RequiredArguments,
            additionalProperties = false
        }
    })!;

    internal static bool CanOffer(IReadOnlyList<string> refs, CapabilityPolicy policy) =>
        policy.ReadFiles && !policy.WriteFiles && !policy.RunCommands && !policy.Network
        && refs.Any(reference => TryReference(reference, out var uri) && policy.IsAllowedPath(uri!.LocalPath, write: false));

    internal static string? Read(JsonElement request, string threadId, string turnId, IReadOnlyList<string> refs,
        CapabilityPolicy policy, bool answered, out int index)
    {
        index = -1;
        if (!answered || !CanOffer(refs, policy) || request.ValueKind != JsonValueKind.Object
            || !Matches(request, "tool", Name) || !Matches(request, "threadId", threadId) || !Matches(request, "turnId", turnId)
            || !request.TryGetProperty("callId", out var call) || call.ValueKind != JsonValueKind.String
            || call.GetString() is not { Length: > 0 and <= 200 }
            || (request.TryGetProperty("namespace", out var ns) && ns.ValueKind != JsonValueKind.Null)
            || !request.TryGetProperty("arguments", out var args) || args.ValueKind != JsonValueKind.Object
            || args.EnumerateObject().Count() != 1 || !args.TryGetProperty("attachmentIndex", out var number)
            || number.ValueKind != JsonValueKind.Number || !number.TryGetInt32(out index) || index < 0 || index >= refs.Count
            || !TryReference(refs[index], out var reference))
        {
            return null;
        }

        try
        {
            var path = CodexCompletionProjection.CanonicalArtifactPath(reference!.LocalPath, policy);
            if (path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(segment =>
                segment.StartsWith(".env.", StringComparison.OrdinalIgnoreCase) || segment.EndsWith(".env", StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }
            var file = new FileInfo(path);
            if (!file.Exists || (file.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) != 0
                || file.Length > MaximumBytes)
            {
                return null;
            }
            using var handle = OpenReadOnly(path);
            if (handle.IsInvalid) return null;
            var length = RandomAccess.GetLength(handle);
            if (length < 0 || length > MaximumBytes) return null;
            var bytes = new byte[(int)length + 1];
            var count = 0;
            while (count < bytes.Length)
            {
                var read = RandomAccess.Read(handle, bytes.AsSpan(count), count);
                if (read == 0) break;
                count += read;
            }
            if (count != length || !string.Equals(Convert.ToHexString(SHA256.HashData(bytes.AsSpan(0, count))),
                reference.Fragment[8..], StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            return Utf8.GetString(bytes, 0, count);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static bool TryReference(string value, out Uri? uri)
    {
        uri = null;
        return value.StartsWith("file:///", StringComparison.OrdinalIgnoreCase)
            && Uri.TryCreate(value, UriKind.Absolute, out uri) && uri.IsFile && uri.Host.Length == 0 && uri.Query.Length == 0
            && uri.Fragment.Length == 72 && uri.Fragment.StartsWith("#sha256=", StringComparison.Ordinal)
            && uri.Fragment[8..].All(Uri.IsHexDigit);
    }

    private static bool Matches(JsonElement value, string key, string expected) =>
        value.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.String && field.ValueEquals(expected);

    private static SafeFileHandle OpenReadOnly(string path)
    {
        // O_NOFOLLOW | O_NONBLOCK | O_CLOEXEC prevents following a replaced leaf or waiting on a special file.
        if (OperatingSystem.IsMacOS()) return new SafeFileHandle(OpenUnix(Utf8.GetBytes(path + '\0'), 0x100 | 0x4 | 0x1000000), ownsHandle: true);
        if (OperatingSystem.IsLinux()) return new SafeFileHandle(OpenUnix(Utf8.GetBytes(path + '\0'), 0x20000 | 0x800 | 0x80000), ownsHandle: true);
        return File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
    }

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int OpenUnix([In] byte[] path, int flags);
}
