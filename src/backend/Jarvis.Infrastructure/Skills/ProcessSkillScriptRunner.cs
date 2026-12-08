using System.Diagnostics;
using System.Text;
using Jarvis.Application.Skills;
using Jarvis.Domain.Skills;

namespace Jarvis.Infrastructure.Skills;

public sealed class ProcessSkillScriptRunner : ISkillScriptRunner
{
    private const int MaxStreamChars = 32_768;

    public async Task<SkillScriptRunResult> RunAsync(
        SkillScriptRunRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var (executable, extension) = request.RuntimeKind switch
        {
            SkillRuntimeKind.Python3 => ("python3", ".py"),
            SkillRuntimeKind.Node => ("node", ".mjs"),
            SkillRuntimeKind.Bash => ("bash", ".sh"),
            _ => throw new InvalidOperationException($"Unsupported script runtime '{request.RuntimeKind}'.")
        };

        var tempDir = Path.Combine(Path.GetTempPath(), "jarvis-skill-runs", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var scriptPath = Path.Combine(tempDir, $"skill{extension}");
        await File.WriteAllTextAsync(scriptPath, request.ScriptContent, new UTF8Encoding(false), cancellationToken);

        var workingDir = !string.IsNullOrWhiteSpace(request.WorkingDirectory) && Directory.Exists(request.WorkingDirectory.Trim())
            ? request.WorkingDirectory.Trim()
            : tempDir;

        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = workingDir,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false)
        };
        startInfo.ArgumentList.Add(scriptPath);

        EnrichPath(startInfo);
        startInfo.Environment["JARVIS_SKILL_ARGS"] = request.ArgumentsJson ?? "{}";
        foreach (var pair in request.EnvironmentVariables)
        {
            startInfo.Environment[pair.Key] = pair.Value;
        }

        var started = Stopwatch.GetTimestamp();
        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                return new SkillScriptRunResult(false, -1, string.Empty, string.Empty, 0, $"Failed to start '{executable}'.");
            }
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            TryDeleteDirectory(tempDir);
            return new SkillScriptRunResult(
                false,
                -1,
                string.Empty,
                string.Empty,
                0,
                $"Failed to start '{executable}': {ex.Message}");
        }

        try
        {
            if (!string.IsNullOrEmpty(request.ArgumentsJson))
            {
                await process.StandardInput.WriteAsync(request.ArgumentsJson.AsMemory(), cancellationToken);
            }
            process.StandardInput.Close();

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var timeoutSeconds = Math.Clamp(request.TimeoutSeconds, 5, 120);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

            var stdoutTask = ReadBoundedAsync(process.StandardOutput, MaxStreamChars, timeoutCts.Token);
            var stderrTask = ReadBoundedAsync(process.StandardError, MaxStreamChars, timeoutCts.Token);

            try
            {
                await process.WaitForExitAsync(timeoutCts.Token);
                var stdout = await stdoutTask;
                var stderr = await stderrTask;
                var elapsedMs = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                return new SkillScriptRunResult(
                    process.ExitCode == 0,
                    process.ExitCode,
                    stdout,
                    stderr,
                    elapsedMs,
                    process.ExitCode == 0 ? null : $"Script exited with code {process.ExitCode}.");
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                KillProcessTreeQuietly(process);
                var elapsedMs = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                return new SkillScriptRunResult(
                    false,
                    -1,
                    string.Empty,
                    string.Empty,
                    elapsedMs,
                    $"Script timed out after {timeoutSeconds}s.");
            }
        }
        finally
        {
            KillProcessTreeQuietly(process);
            TryDeleteDirectory(tempDir);
        }
    }

    public static void EnrichPath(ProcessStartInfo startInfo)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var existing = startInfo.Environment.TryGetValue("PATH", out var val) && val is not null
            ? val
            : Environment.GetEnvironmentVariable("PATH") ?? string.Empty;

        var extras = new List<string> { "/opt/homebrew/bin", "/usr/local/bin" };
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(home))
        {
            extras.Add(Path.Combine(home, ".local", "bin"));
        }

        var currentParts = existing.Split(':', StringSplitOptions.RemoveEmptyEntries);
        var toAdd = extras.Where(p => !currentParts.Contains(p, StringComparer.Ordinal)).ToArray();
        if (toAdd.Length > 0)
        {
            startInfo.Environment["PATH"] = string.IsNullOrEmpty(existing)
                ? string.Join(':', toAdd)
                : $"{string.Join(':', toAdd)}:{existing}";
        }
    }

    private static async Task<string> ReadBoundedAsync(
        StreamReader reader,
        int maxChars,
        CancellationToken cancellationToken)
    {
        var sb = new StringBuilder();
        var buffer = new char[2048];
        while (true)
        {
            int read;
            try
            {
                read = await reader.ReadAsync(buffer.AsMemory(), cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (read == 0)
            {
                break;
            }

            var remaining = maxChars - sb.Length;
            if (remaining > 0)
            {
                sb.Append(buffer, 0, Math.Min(read, remaining));
            }
        }

        return sb.ToString();
    }

    private static void KillProcessTreeQuietly(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Ignore process termination errors.
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Best-effort temp cleanup.
        }
    }
}
