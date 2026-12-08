using Jarvis.Domain.Skills;

namespace Jarvis.Application.Skills;

public interface ISkillStore
{
    Task<IReadOnlyList<AgentSkill>> ListAsync(Guid userId, CancellationToken cancellationToken);

    Task<AgentSkill?> GetAsync(Guid userId, Guid skillId, CancellationToken cancellationToken);

    Task<AgentSkill?> FindBySlugAsync(Guid userId, string slug, CancellationToken cancellationToken);

    Task AddAsync(AgentSkill skill, CancellationToken cancellationToken);

    Task UpdateAsync(AgentSkill skill, CancellationToken cancellationToken);

    Task<bool> DeleteAsync(Guid userId, Guid skillId, CancellationToken cancellationToken);
}

public interface IUserSecretStore
{
    Task<IReadOnlyList<UserSecret>> ListAsync(Guid userId, CancellationToken cancellationToken);

    Task<UserSecret?> FindByNameAsync(Guid userId, string name, CancellationToken cancellationToken);

    Task<IReadOnlyList<UserSecret>> GetManyByNamesAsync(
        Guid userId,
        IReadOnlyList<string> names,
        CancellationToken cancellationToken);

    Task AddAsync(UserSecret secret, CancellationToken cancellationToken);

    Task UpdateAsync(UserSecret secret, CancellationToken cancellationToken);

    Task<bool> DeleteAsync(Guid userId, string name, CancellationToken cancellationToken);
}

public interface ISkillSecretProtector
{
    string Protect(string plaintext);

    string? Unprotect(string? protectedText);
}

public sealed record SkillScriptRunRequest(
    SkillRuntimeKind RuntimeKind,
    string ScriptContent,
    string? ArgumentsJson,
    string? WorkingDirectory,
    IReadOnlyDictionary<string, string> EnvironmentVariables,
    int TimeoutSeconds = 30);

public sealed record SkillScriptRunResult(
    bool Succeeded,
    int ExitCode,
    string Stdout,
    string Stderr,
    long DurationMs,
    string? Error = null);

public interface ISkillScriptRunner
{
    Task<SkillScriptRunResult> RunAsync(
        SkillScriptRunRequest request,
        CancellationToken cancellationToken);
}
