namespace Jarvis.Contracts;

public sealed record SkillResponse(
    Guid Id,
    string Slug,
    string Title,
    string Description,
    string InstructionsMarkdown,
    string RuntimeKind,
    string? ScriptContent,
    IReadOnlyList<string> RequiredSecrets,
    string TrustMode,
    bool Enabled,
    long? LastRunAtMs,
    string? LastRunSummary,
    string? LastRunError,
    long CreatedAtMs,
    long UpdatedAtMs);

public sealed record SkillListResponse(IReadOnlyList<SkillResponse> Items);

public sealed record UpsertSkillRequest(
    string Slug,
    string Title,
    string Description,
    string InstructionsMarkdown,
    string RuntimeKind = "none",
    string? ScriptContent = null,
    IReadOnlyList<string>? RequiredSecrets = null,
    string? TrustMode = null,
    bool Enabled = true);

public sealed record RunSkillRequest(
    string? ArgumentsJson = null,
    string? WorkingDirectory = null);

public sealed record RunSkillResponse(
    bool Succeeded,
    int ExitCode,
    string Stdout,
    string Stderr,
    long DurationMs,
    string? Error = null);

public sealed record UserSecretResponse(
    string Name,
    string? Description,
    long CreatedAtMs,
    long UpdatedAtMs);

public sealed record UserSecretListResponse(IReadOnlyList<UserSecretResponse> Items);

public sealed record UpsertUserSecretRequest(
    string Value,
    string? Description = null);
