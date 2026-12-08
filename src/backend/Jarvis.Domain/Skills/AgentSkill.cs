namespace Jarvis.Domain.Skills;

public enum SkillRuntimeKind
{
    None = 0,
    Python3 = 1,
    Node = 2,
    Bash = 3
}

public enum SkillTrustMode
{
    RequireApproval = 0,
    TrustedAutoRun = 1
}

public sealed class AgentSkill
{
    private AgentSkill()
    {
    }

    private AgentSkill(
        Guid id,
        Guid userId,
        string slug,
        string title,
        string description,
        string instructionsMarkdown,
        SkillRuntimeKind runtimeKind,
        string? scriptContent,
        string requiredSecretsJson,
        SkillTrustMode trustMode,
        bool enabled,
        long createdAtMs)
    {
        Id = id;
        UserId = userId;
        Slug = slug;
        Title = title;
        Description = description;
        InstructionsMarkdown = instructionsMarkdown;
        RuntimeKind = runtimeKind;
        ScriptContent = scriptContent;
        RequiredSecretsJson = requiredSecretsJson;
        TrustMode = trustMode;
        Enabled = enabled;
        CreatedAtMs = createdAtMs;
        UpdatedAtMs = createdAtMs;
    }

    public Guid Id { get; private set; }

    public Guid UserId { get; private set; }

    public string Slug { get; private set; } = string.Empty;

    public string Title { get; private set; } = string.Empty;

    public string Description { get; private set; } = string.Empty;

    public string InstructionsMarkdown { get; private set; } = string.Empty;

    public SkillRuntimeKind RuntimeKind { get; private set; }

    public string? ScriptContent { get; private set; }

    public string RequiredSecretsJson { get; private set; } = "[]";

    public SkillTrustMode TrustMode { get; private set; }

    public bool Enabled { get; private set; }

    public long? LastRunAtMs { get; private set; }

    public string? LastRunSummary { get; private set; }

    public string? LastRunError { get; private set; }

    public long CreatedAtMs { get; private set; }

    public long UpdatedAtMs { get; private set; }

    public long Version { get; private set; }

    public static AgentSkill Create(
        Guid id,
        Guid userId,
        string slug,
        string title,
        string description,
        string instructionsMarkdown,
        SkillRuntimeKind runtimeKind,
        string? scriptContent,
        string? requiredSecretsJson,
        SkillTrustMode trustMode,
        bool enabled,
        long nowMs)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(id, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(userId, Guid.Empty);
        ArgumentException.ThrowIfNullOrWhiteSpace(slug);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentOutOfRangeException.ThrowIfNegative(nowMs);

        var normalized = Normalize(slug, title, description, instructionsMarkdown, runtimeKind, scriptContent, requiredSecretsJson);
        return new AgentSkill(
            id,
            userId,
            normalized.Slug,
            normalized.Title,
            normalized.Description,
            normalized.InstructionsMarkdown,
            runtimeKind,
            normalized.ScriptContent,
            normalized.RequiredSecretsJson,
            trustMode,
            enabled,
            nowMs);
    }

    public void UpdateByUser(
        string slug,
        string title,
        string description,
        string instructionsMarkdown,
        SkillRuntimeKind runtimeKind,
        string? scriptContent,
        string? requiredSecretsJson,
        SkillTrustMode trustMode,
        bool enabled,
        long nowMs)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(slug);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentOutOfRangeException.ThrowIfNegative(nowMs);

        var normalized = Normalize(slug, title, description, instructionsMarkdown, runtimeKind, scriptContent, requiredSecretsJson);
        Slug = normalized.Slug;
        Title = normalized.Title;
        Description = normalized.Description;
        InstructionsMarkdown = normalized.InstructionsMarkdown;
        RuntimeKind = runtimeKind;
        ScriptContent = normalized.ScriptContent;
        RequiredSecretsJson = normalized.RequiredSecretsJson;
        TrustMode = trustMode;
        Enabled = enabled;
        UpdatedAtMs = nowMs;
    }

    public void UpdateByAgent(
        string title,
        string description,
        string instructionsMarkdown,
        SkillRuntimeKind runtimeKind,
        string? scriptContent,
        string? requiredSecretsJson,
        bool enabled,
        long nowMs)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentOutOfRangeException.ThrowIfNegative(nowMs);

        var normalized = Normalize(Slug, title, description, instructionsMarkdown, runtimeKind, scriptContent, requiredSecretsJson);
        var executionChanged = RuntimeKind != runtimeKind
            || !string.Equals(ScriptContent, normalized.ScriptContent, StringComparison.Ordinal)
            || !string.Equals(RequiredSecretsJson, normalized.RequiredSecretsJson, StringComparison.Ordinal);

        Title = normalized.Title;
        Description = normalized.Description;
        InstructionsMarkdown = normalized.InstructionsMarkdown;
        RuntimeKind = runtimeKind;
        ScriptContent = normalized.ScriptContent;
        RequiredSecretsJson = normalized.RequiredSecretsJson;
        Enabled = enabled;
        if (executionChanged)
        {
            // Critical security invariant: any agent modification to executable code or secrets
            // automatically resets trust so prompt injection cannot hijack a trusted skill.
            TrustMode = SkillTrustMode.RequireApproval;
        }

        UpdatedAtMs = nowMs;
    }

    public void SetTrustMode(SkillTrustMode trustMode, long nowMs)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(nowMs);
        TrustMode = trustMode;
        UpdatedAtMs = nowMs;
    }

    public void RecordRun(long nowMs, string? summary, string? error)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(nowMs);
        LastRunAtMs = nowMs;
        LastRunSummary = ClampOptional(summary, 2_000);
        LastRunError = ClampOptional(error, 1_000);
        UpdatedAtMs = nowMs;
    }

    private static (
        string Slug,
        string Title,
        string Description,
        string InstructionsMarkdown,
        string? ScriptContent,
        string RequiredSecretsJson) Normalize(
        string slug,
        string title,
        string description,
        string instructionsMarkdown,
        SkillRuntimeKind runtimeKind,
        string? scriptContent,
        string? requiredSecretsJson)
    {
        var normalizedSlug = slug.Trim().ToLowerInvariant();
        if (normalizedSlug.Length > 64)
        {
            normalizedSlug = normalizedSlug[..64];
        }

        var normalizedTitle = ClampRequired(title, 120);
        var normalizedDesc = ClampOptional(description, 400) ?? string.Empty;
        var normalizedInstructions = ClampOptional(instructionsMarkdown, 32_000) ?? string.Empty;

        string? normalizedScript = null;
        if (runtimeKind != SkillRuntimeKind.None && !string.IsNullOrWhiteSpace(scriptContent))
        {
            normalizedScript = scriptContent.Length > 65_536 ? scriptContent[..65_536] : scriptContent;
        }

        var normalizedSecrets = string.IsNullOrWhiteSpace(requiredSecretsJson)
            ? "[]"
            : requiredSecretsJson.Trim();

        return (normalizedSlug, normalizedTitle, normalizedDesc, normalizedInstructions, normalizedScript, normalizedSecrets);
    }

    private static string ClampRequired(string value, int maxLength)
    {
        var trimmed = value.Trim();
        return trimmed.Length > maxLength ? trimmed[..maxLength] : trimmed;
    }

    private static string? ClampOptional(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        return trimmed.Length > maxLength ? trimmed[..maxLength] : trimmed;
    }
}
