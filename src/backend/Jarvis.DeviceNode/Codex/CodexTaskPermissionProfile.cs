using System.Globalization;
using System.Text;
using Jarvis.Application.Devices;

namespace Jarvis.DeviceNode.Codex;

/// <summary>
/// The task-scoped native Codex permissions profile passed to one app-server process.
/// </summary>
public sealed class CodexTaskPermissionProfile
{
    private static readonly string[] MacOsTemporaryRoots =
    [
        "/tmp",
        "/private/tmp",
        "/var/tmp",
        "/private/var/tmp"
    ];

    private static readonly string[] SensitiveGlobs =
    [
        ".env",
        "**/.env",
        ".env.*",
        "**/.env.*",
        "*.env",
        "**/*.env",
        ".ssh",
        ".ssh/**",
        "**/.ssh",
        "**/.ssh/**",
        ".aws",
        ".aws/**",
        "**/.aws",
        "**/.aws/**",
        ".azure",
        ".azure/**",
        "**/.azure",
        "**/.azure/**",
        ".config/gcloud",
        ".config/gcloud/**",
        "**/.config/gcloud",
        "**/.config/gcloud/**",
        "id_rsa",
        "**/id_rsa",
        "id_ed25519",
        "**/id_ed25519",
        "credentials",
        "credentials/**",
        "**/credentials",
        "**/credentials/**",
        "secrets.json",
        "**/secrets.json"
    ];

    private CodexTaskPermissionProfile(string id, IReadOnlyList<string> cliConfigOverrides)
    {
        Id = id;
        CliConfigOverrides = cliConfigOverrides;
    }

    public string Id { get; }

    /// <summary>
    /// Values for repeated <c>codex app-server -c key=value</c> arguments.
    /// </summary>
    public IReadOnlyList<string> CliConfigOverrides { get; }

    public static CodexTaskPermissionProfile Create(Guid taskId, CapabilityPolicy policy)
    {
        if (taskId == Guid.Empty)
        {
            throw new ArgumentException("A task id is required.", nameof(taskId));
        }

        ArgumentNullException.ThrowIfNull(policy);

        var id = $"jarvis-task-{taskId:N}";
        var filesystemEntries = new List<string>
        {
            $"{TomlKey(":minimal")}={TomlString("read")}"
        };

        // WriteFiles bounds what an approval may grant. A new thread has no write grant yet.
        if (policy.ReadFiles || policy.WriteFiles)
        {
            foreach (var root in policy.AllowedRoots)
            {
                if (policy.ReadFiles)
                {
                    filesystemEntries.Add($"{TomlKey(root)}={TomlString("read")}");
                }
                foreach (var sensitivePath in SensitivePaths(root))
                {
                    filesystemEntries.Add($"{TomlKey(sensitivePath)}={TomlString("deny")}");
                }
            }
        }

        if (OperatingSystem.IsMacOS())
        {
            EnsureMacOsAllowedRootsAreOutsideTemporaryPaths(policy.AllowedRoots);
            foreach (var root in MacOsTemporaryRoots)
            {
                filesystemEntries.Add($"{TomlKey(root + "/**")}={TomlString("deny")}");
            }
        }

        var overrides = new List<string>
        {
            $"default_permissions={TomlString(id)}",
            $"permissions.{id}.filesystem={{{string.Join(",", filesystemEntries)}}}",
        };
        overrides.Add($"permissions.{id}.network.enabled={(policy.Network ? "true" : "false")}");
        return new CodexTaskPermissionProfile(id, overrides);
    }

    private static void EnsureMacOsAllowedRootsAreOutsideTemporaryPaths(IReadOnlyList<string> allowedRoots)
    {
        if (MacOsTemporaryRoots.Any(root => !Directory.Exists(root)))
        {
            throw new InvalidOperationException("macOS temporary directories must exist before creating a Codex permission profile.");
        }

        const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
        var physicalTemporaryRoots = MacOsTemporaryRoots
            .Select(CodexHomeValidator.ResolveExistingPath)
            .ToArray();
        foreach (var root in allowedRoots)
        {
            if (!Directory.Exists(root))
            {
                throw new ArgumentException("macOS allowed roots must be existing directories outside global temporary paths.", nameof(allowedRoots));
            }

            var physicalRoot = CodexHomeValidator.ResolveExistingPath(root);
            var isFilesystemRoot = string.Equals(physicalRoot, Path.GetPathRoot(physicalRoot), comparison);
            if (isFilesystemRoot || physicalTemporaryRoots.Any(temporaryRoot =>
                    CodexHomeValidator.IsSameOrDescendant(physicalRoot, temporaryRoot, comparison)
                    || CodexHomeValidator.IsSameOrDescendant(temporaryRoot, physicalRoot, comparison)))
            {
                throw new ArgumentException("macOS allowed roots must not overlap global temporary paths.", nameof(allowedRoots));
            }
        }
    }

    private static IEnumerable<string> SensitivePaths(string root)
    {
        foreach (var glob in SensitiveGlobs)
        {
            yield return $"{root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)}{Path.DirectorySeparatorChar}{glob.Replace('/', Path.DirectorySeparatorChar)}";
        }
    }

    private static string TomlKey(string value) => TomlString(value);

    private static string TomlString(string value)
    {
        var builder = new StringBuilder(value.Length + 2);
        builder.Append('"');
        foreach (var character in value)
        {
            switch (character)
            {
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\b':
                    builder.Append("\\b");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\f':
                    builder.Append("\\f");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                default:
                    if (character < ' ' || character == '\u007f')
                    {
                        builder.Append("\\u");
                        builder.Append(((int)character).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(character);
                    }

                    break;
            }
        }

        builder.Append('"');
        return builder.ToString();
    }
}
