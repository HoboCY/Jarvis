using System.Text.Json;
using System.Text.RegularExpressions;
using Jarvis.Contracts;
using Jarvis.Domain.Skills;

namespace Jarvis.Application.Skills;

public enum SkillOperationStatus
{
    Succeeded,
    NotFound,
    Conflict,
    Invalid
}

public sealed record SkillOperation<T>(
    SkillOperationStatus Status,
    T? Value = default,
    string? Detail = null);

public sealed partial class SkillService(
    ISkillStore store,
    SecretVaultService secretVault,
    ISkillScriptRunner scriptRunner,
    TimeProvider timeProvider)
{
    public const int MaxScriptLength = 65_536;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [GeneratedRegex("^[a-z0-9][a-z0-9_-]{1,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex SkillSlugRegex();

    public async Task<SkillListResponse> ListAsync(Guid userId, CancellationToken cancellationToken)
    {
        var items = await store.ListAsync(userId, cancellationToken);
        return new SkillListResponse(items.Select(MapToResponse).ToArray());
    }

    public async Task<AgentSkill?> FindBySlugAsync(Guid userId, string? slug, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(slug))
        {
            return null;
        }

        return await store.FindBySlugAsync(userId, slug.Trim().ToLowerInvariant(), cancellationToken);
    }

    public async Task<SkillOperation<SkillResponse>> CreateAsync(
        Guid userId,
        UpsertSkillRequest? request,
        CancellationToken cancellationToken)
    {
        if (!TryValidateRequest(request, out var normalized, out var error))
        {
            return new(SkillOperationStatus.Invalid, Detail: error);
        }

        var existing = await store.FindBySlugAsync(userId, normalized.Slug, cancellationToken);
        if (existing is not null)
        {
            return new(SkillOperationStatus.Conflict, Detail: $"A skill with slug '{normalized.Slug}' already exists.");
        }

        var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        var skill = AgentSkill.Create(
            Guid.CreateVersion7(),
            userId,
            normalized.Slug,
            normalized.Title,
            normalized.Description,
            normalized.InstructionsMarkdown,
            normalized.RuntimeKind,
            normalized.ScriptContent,
            JsonSerializer.Serialize(normalized.RequiredSecrets, JsonOptions),
            normalized.TrustMode,
            normalized.Enabled,
            nowMs);

        await store.AddAsync(skill, cancellationToken);
        return new(SkillOperationStatus.Succeeded, MapToResponse(skill));
    }

    public async Task<SkillOperation<SkillResponse>> UpdateAsync(
        Guid userId,
        Guid skillId,
        UpsertSkillRequest? request,
        CancellationToken cancellationToken)
    {
        if (skillId == Guid.Empty)
        {
            return new(SkillOperationStatus.NotFound, Detail: "Skill was not found.");
        }

        if (!TryValidateRequest(request, out var normalized, out var error))
        {
            return new(SkillOperationStatus.Invalid, Detail: error);
        }

        var existing = await store.GetAsync(userId, skillId, cancellationToken);
        if (existing is null)
        {
            return new(SkillOperationStatus.NotFound, Detail: "Skill was not found.");
        }

        var duplicate = await store.FindBySlugAsync(userId, normalized.Slug, cancellationToken);
        if (duplicate is not null && duplicate.Id != existing.Id)
        {
            return new(SkillOperationStatus.Conflict, Detail: $"A skill with slug '{normalized.Slug}' already exists.");
        }

        var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        existing.UpdateByUser(
            normalized.Slug,
            normalized.Title,
            normalized.Description,
            normalized.InstructionsMarkdown,
            normalized.RuntimeKind,
            normalized.ScriptContent,
            JsonSerializer.Serialize(normalized.RequiredSecrets, JsonOptions),
            normalized.TrustMode,
            normalized.Enabled,
            nowMs);

        await store.UpdateAsync(existing, cancellationToken);
        return new(SkillOperationStatus.Succeeded, MapToResponse(existing));
    }

    public async Task<SkillOperation<SkillResponse>> SaveFromAgentAsync(
        Guid userId,
        UpsertSkillRequest? request,
        CancellationToken cancellationToken)
    {
        if (!TryValidateRequest(request, out var normalized, out var error))
        {
            return new(SkillOperationStatus.Invalid, Detail: error);
        }

        var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        var secretsJson = JsonSerializer.Serialize(normalized.RequiredSecrets, JsonOptions);
        var existing = await store.FindBySlugAsync(userId, normalized.Slug, cancellationToken);
        if (existing is null)
        {
            var created = AgentSkill.Create(
                Guid.CreateVersion7(),
                userId,
                normalized.Slug,
                normalized.Title,
                normalized.Description,
                normalized.InstructionsMarkdown,
                normalized.RuntimeKind,
                normalized.ScriptContent,
                secretsJson,
                SkillTrustMode.RequireApproval,
                normalized.Enabled,
                nowMs);
            await store.AddAsync(created, cancellationToken);
            return new(SkillOperationStatus.Succeeded, MapToResponse(created));
        }

        existing.UpdateByAgent(
            normalized.Title,
            normalized.Description,
            normalized.InstructionsMarkdown,
            normalized.RuntimeKind,
            normalized.ScriptContent,
            secretsJson,
            normalized.Enabled,
            nowMs);
        await store.UpdateAsync(existing, cancellationToken);
        return new(SkillOperationStatus.Succeeded, MapToResponse(existing));
    }

    public async Task<bool> DeleteAsync(Guid userId, Guid skillId, CancellationToken cancellationToken)
    {
        if (skillId == Guid.Empty)
        {
            return false;
        }

        return await store.DeleteAsync(userId, skillId, cancellationToken);
    }

    public async Task<bool> TrustAsync(Guid userId, Guid skillId, CancellationToken cancellationToken)
    {
        if (skillId == Guid.Empty)
        {
            return false;
        }

        var skill = await store.GetAsync(userId, skillId, cancellationToken);
        if (skill is null)
        {
            return false;
        }

        skill.SetTrustMode(SkillTrustMode.TrustedAutoRun, timeProvider.GetUtcNow().ToUnixTimeMilliseconds());
        await store.UpdateAsync(skill, cancellationToken);
        return true;
    }

    public async Task<SkillOperation<RunSkillResponse>> RunDirectAsync(
        Guid userId,
        Guid skillId,
        RunSkillRequest? request,
        CancellationToken cancellationToken)
    {
        if (skillId == Guid.Empty)
        {
            return new(SkillOperationStatus.NotFound, Detail: "Skill was not found.");
        }

        var skill = await store.GetAsync(userId, skillId, cancellationToken);
        if (skill is null)
        {
            return new(SkillOperationStatus.NotFound, Detail: "Skill was not found.");
        }

        if (skill.RuntimeKind == SkillRuntimeKind.None || string.IsNullOrWhiteSpace(skill.ScriptContent))
        {
            return new(SkillOperationStatus.Invalid, Detail: $"Skill '{skill.Slug}' has no executable script.");
        }

        var requiredSecrets = DeserializeSecrets(skill.RequiredSecretsJson);
        var result = await ExecuteScriptCoreAsync(
            userId,
            skill.RuntimeKind,
            skill.ScriptContent,
            request?.ArgumentsJson,
            request?.WorkingDirectory,
            requiredSecrets,
            cancellationToken);

        var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        var summary = result.Succeeded
            ? (string.IsNullOrWhiteSpace(result.Stdout) ? "Succeeded (exit 0)." : result.Stdout)
            : null;
        var errText = result.Succeeded ? null : (result.Error ?? result.Stderr);
        skill.RecordRun(nowMs, summary, errText);
        await store.UpdateAsync(skill, cancellationToken);

        return new(SkillOperationStatus.Succeeded, result);
    }

    public Task<RunSkillResponse> RunAdHocApprovedAsync(
        Guid userId,
        SkillRuntimeKind runtimeKind,
        string scriptContent,
        string? argumentsJson,
        string? workingDirectory,
        IReadOnlyList<string> requiredSecrets,
        CancellationToken cancellationToken) =>
        ExecuteScriptCoreAsync(
            userId,
            runtimeKind,
            scriptContent,
            argumentsJson,
            workingDirectory,
            requiredSecrets,
            cancellationToken);

    private async Task<RunSkillResponse> ExecuteScriptCoreAsync(
        Guid userId,
        SkillRuntimeKind runtimeKind,
        string scriptContent,
        string? argumentsJson,
        string? workingDirectory,
        IReadOnlyList<string> requiredSecrets,
        CancellationToken cancellationToken)
    {
        if (runtimeKind == SkillRuntimeKind.None || string.IsNullOrWhiteSpace(scriptContent))
        {
            return new RunSkillResponse(false, -1, string.Empty, string.Empty, 0, "No executable script provided.");
        }

        var (env, missing) = await secretVault.ResolvePlaintextAsync(userId, requiredSecrets, cancellationToken);
        if (missing.Count > 0)
        {
            return new RunSkillResponse(
                false,
                -1,
                string.Empty,
                string.Empty,
                0,
                $"Missing required secret(s) in Vault: {string.Join(", ", missing)}. Please add them in Settings -> 技能与密钥.");
        }

        var runResult = await scriptRunner.RunAsync(
            new SkillScriptRunRequest(
                runtimeKind,
                scriptContent,
                argumentsJson,
                workingDirectory,
                env,
                TimeoutSeconds: 30),
            cancellationToken);

        var scrubbedStdout = SecretVaultService.ScrubSecrets(runResult.Stdout, env.Values);
        var scrubbedStderr = SecretVaultService.ScrubSecrets(runResult.Stderr, env.Values);
        var scrubbedError = runResult.Error is null
            ? null
            : SecretVaultService.ScrubSecrets(runResult.Error, env.Values);

        return new RunSkillResponse(
            runResult.Succeeded,
            runResult.ExitCode,
            scrubbedStdout,
            scrubbedStderr,
            runResult.DurationMs,
            scrubbedError);
    }

    public static bool TryParseRuntimeKind(string? raw, out SkillRuntimeKind kind)
    {
        if (string.IsNullOrWhiteSpace(raw) || string.Equals(raw.Trim(), "none", StringComparison.OrdinalIgnoreCase))
        {
            kind = SkillRuntimeKind.None;
            return true;
        }

        if (string.Equals(raw.Trim(), "python3", StringComparison.OrdinalIgnoreCase)
            || string.Equals(raw.Trim(), "python", StringComparison.OrdinalIgnoreCase))
        {
            kind = SkillRuntimeKind.Python3;
            return true;
        }

        if (string.Equals(raw.Trim(), "node", StringComparison.OrdinalIgnoreCase))
        {
            kind = SkillRuntimeKind.Node;
            return true;
        }

        if (string.Equals(raw.Trim(), "bash", StringComparison.OrdinalIgnoreCase))
        {
            kind = SkillRuntimeKind.Bash;
            return true;
        }

        kind = default;
        return false;
    }

    private static bool TryParseTrustMode(string? raw, out SkillTrustMode trustMode)
    {
        if (string.IsNullOrWhiteSpace(raw) || string.Equals(raw.Trim(), "requireApproval", StringComparison.OrdinalIgnoreCase))
        {
            trustMode = SkillTrustMode.RequireApproval;
            return true;
        }

        if (string.Equals(raw.Trim(), "trustedAutoRun", StringComparison.OrdinalIgnoreCase))
        {
            trustMode = SkillTrustMode.TrustedAutoRun;
            return true;
        }

        trustMode = default;
        return false;
    }

    private static bool TryValidateRequest(
        UpsertSkillRequest? request,
        out NormalizedSkillRequest normalized,
        out string error)
    {
        normalized = default!;
        error = string.Empty;

        if (request is null)
        {
            error = "Request body is required.";
            return false;
        }

        var slug = request.Slug?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!SkillSlugRegex().IsMatch(slug))
        {
            error = "Slug must be 2-64 lowercase letters, digits, '-' or '_', starting with a letter or digit.";
            return false;
        }

        var title = request.Title?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(title) || title.Length > 120)
        {
            error = "Title must be between 1 and 120 characters.";
            return false;
        }

        if (!TryParseRuntimeKind(request.RuntimeKind, out var runtimeKind))
        {
            error = "RuntimeKind must be 'none', 'python3', 'node', or 'bash'.";
            return false;
        }

        if (!TryParseTrustMode(request.TrustMode, out var trustMode))
        {
            error = "TrustMode must be 'requireApproval' or 'trustedAutoRun'.";
            return false;
        }

        if (runtimeKind != SkillRuntimeKind.None && string.IsNullOrWhiteSpace(request.ScriptContent))
        {
            error = "ScriptContent is required when RuntimeKind is not 'none'.";
            return false;
        }

        if (request.ScriptContent is { Length: > MaxScriptLength })
        {
            error = $"ScriptContent must be at most {MaxScriptLength} characters.";
            return false;
        }

        var requiredSecrets = new List<string>();
        if (request.RequiredSecrets is not null)
        {
            foreach (var secretName in request.RequiredSecrets)
            {
                if (!SecretVaultService.IsValidSecretName(secretName))
                {
                    error = $"Invalid secret name '{secretName}'. Secret names must match ^[A-Z][A-Z0-9_]{{1,63}}$.";
                    return false;
                }

                var trimmed = secretName.Trim();
                if (!requiredSecrets.Contains(trimmed, StringComparer.Ordinal))
                {
                    requiredSecrets.Add(trimmed);
                }
            }
        }

        normalized = new NormalizedSkillRequest(
            slug,
            title,
            request.Description?.Trim() ?? string.Empty,
            request.InstructionsMarkdown?.Trim() ?? string.Empty,
            runtimeKind,
            runtimeKind == SkillRuntimeKind.None ? null : request.ScriptContent,
            requiredSecrets.ToArray(),
            trustMode,
            request.Enabled);
        return true;
    }

    public static string FormatRuntimeKind(SkillRuntimeKind kind) => kind switch
    {
        SkillRuntimeKind.Python3 => "python3",
        SkillRuntimeKind.Node => "node",
        SkillRuntimeKind.Bash => "bash",
        _ => "none"
    };

    public static string FormatTrustMode(SkillTrustMode mode) => mode switch
    {
        SkillTrustMode.TrustedAutoRun => "trustedAutoRun",
        _ => "requireApproval"
    };

    public static IReadOnlyList<string> DeserializeSecrets(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<string[]>(json, JsonOptions) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public static SkillResponse MapToResponse(AgentSkill skill) => new(
        skill.Id,
        skill.Slug,
        skill.Title,
        skill.Description,
        skill.InstructionsMarkdown,
        FormatRuntimeKind(skill.RuntimeKind),
        skill.ScriptContent,
        DeserializeSecrets(skill.RequiredSecretsJson),
        FormatTrustMode(skill.TrustMode),
        skill.Enabled,
        skill.LastRunAtMs,
        skill.LastRunSummary,
        skill.LastRunError,
        skill.CreatedAtMs,
        skill.UpdatedAtMs);

    private sealed record NormalizedSkillRequest(
        string Slug,
        string Title,
        string Description,
        string InstructionsMarkdown,
        SkillRuntimeKind RuntimeKind,
        string? ScriptContent,
        string[] RequiredSecrets,
        SkillTrustMode TrustMode,
        bool Enabled);
}
