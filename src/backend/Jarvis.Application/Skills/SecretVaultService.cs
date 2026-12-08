using System.Text.RegularExpressions;
using Jarvis.Contracts;
using Jarvis.Domain.Skills;

namespace Jarvis.Application.Skills;

public enum SecretOperationStatus
{
    Succeeded,
    NotFound,
    Invalid
}

public sealed record SecretOperation<T>(
    SecretOperationStatus Status,
    T? Value = default,
    string? Detail = null);

public sealed partial class SecretVaultService(
    IUserSecretStore store,
    ISkillSecretProtector protector,
    TimeProvider timeProvider)
{
    public const int MaxSecretValueLength = 16_384;

    [GeneratedRegex("^[A-Z][A-Z0-9_]{1,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex SecretNameRegex();

    public static bool IsValidSecretName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && SecretNameRegex().IsMatch(name.Trim());

    public async Task<UserSecretListResponse> ListAsync(Guid userId, CancellationToken cancellationToken)
    {
        var items = await store.ListAsync(userId, cancellationToken);
        return new UserSecretListResponse(items.Select(MapToResponse).ToArray());
    }

    public async Task<SecretOperation<UserSecretResponse>> UpsertAsync(
        Guid userId,
        string? name,
        UpsertUserSecretRequest? request,
        CancellationToken cancellationToken)
    {
        if (!IsValidSecretName(name))
        {
            return new(
                SecretOperationStatus.Invalid,
                Detail: "Secret name must be 2-64 uppercase letters, digits, or underscores, starting with an uppercase letter (e.g., GITHUB_TOKEN).");
        }

        if (request is null || string.IsNullOrWhiteSpace(request.Value))
        {
            return new(SecretOperationStatus.Invalid, Detail: "Secret value is required.");
        }

        if (request.Value.Length > MaxSecretValueLength)
        {
            return new(SecretOperationStatus.Invalid, Detail: $"Secret value must be at most {MaxSecretValueLength} characters.");
        }

        var normalizedName = name!.Trim();
        var protectedValue = protector.Protect(request.Value);
        var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();

        var existing = await store.FindByNameAsync(userId, normalizedName, cancellationToken);
        if (existing is null)
        {
            var created = UserSecret.Create(
                Guid.CreateVersion7(),
                userId,
                normalizedName,
                protectedValue,
                request.Description,
                nowMs);
            await store.AddAsync(created, cancellationToken);
            return new(SecretOperationStatus.Succeeded, MapToResponse(created));
        }

        existing.Update(protectedValue, request.Description, nowMs);
        await store.UpdateAsync(existing, cancellationToken);
        return new(SecretOperationStatus.Succeeded, MapToResponse(existing));
    }

    public async Task<bool> DeleteAsync(Guid userId, string? name, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        return await store.DeleteAsync(userId, name.Trim(), cancellationToken);
    }

    public async Task<(Dictionary<string, string> Resolved, IReadOnlyList<string> Missing)> ResolvePlaintextAsync(
        Guid userId,
        IReadOnlyList<string> names,
        CancellationToken cancellationToken)
    {
        var resolved = new Dictionary<string, string>(StringComparer.Ordinal);
        if (names.Count == 0)
        {
            return (resolved, []);
        }

        var requested = names
            .Where(IsValidSecretName)
            .Select(n => n.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (requested.Length == 0)
        {
            return (resolved, []);
        }

        var stored = await store.GetManyByNamesAsync(userId, requested, cancellationToken);
        var byName = stored.ToDictionary(s => s.Name, StringComparer.Ordinal);
        var missing = new List<string>();

        foreach (var key in requested)
        {
            if (!byName.TryGetValue(key, out var item))
            {
                missing.Add(key);
                continue;
            }

            var plaintext = protector.Unprotect(item.ProtectedValue);
            if (string.IsNullOrEmpty(plaintext))
            {
                missing.Add(key);
                continue;
            }

            resolved[key] = plaintext;
        }

        return (resolved, missing);
    }

    public static string ScrubSecrets(string text, IEnumerable<string> secretValues)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        var output = text;
        foreach (var value in secretValues)
        {
            if (!string.IsNullOrEmpty(value) && value.Length >= 4)
            {
                output = output.Replace(value, "***REDACTED***", StringComparison.Ordinal);
            }
        }

        return output;
    }

    private static UserSecretResponse MapToResponse(UserSecret secret) => new(
        secret.Name,
        secret.Description,
        secret.CreatedAtMs,
        secret.UpdatedAtMs);
}
