namespace Jarvis.Domain.Skills;

public sealed class UserSecret
{
    private UserSecret()
    {
    }

    private UserSecret(
        Guid id,
        Guid userId,
        string name,
        string protectedValue,
        string? description,
        long createdAtMs)
    {
        Id = id;
        UserId = userId;
        Name = name;
        ProtectedValue = protectedValue;
        Description = description;
        CreatedAtMs = createdAtMs;
        UpdatedAtMs = createdAtMs;
    }

    public Guid Id { get; private set; }

    public Guid UserId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string ProtectedValue { get; private set; } = string.Empty;

    public string? Description { get; private set; }

    public long CreatedAtMs { get; private set; }

    public long UpdatedAtMs { get; private set; }

    public long Version { get; private set; }

    public static UserSecret Create(
        Guid id,
        Guid userId,
        string name,
        string protectedValue,
        string? description,
        long nowMs)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(id, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(userId, Guid.Empty);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(protectedValue);
        ArgumentOutOfRangeException.ThrowIfNegative(nowMs);

        var trimmedName = name.Trim();
        if (trimmedName.Length > 64)
        {
            trimmedName = trimmedName[..64];
        }

        var trimmedDesc = NormalizeDescription(description);
        return new UserSecret(id, userId, trimmedName, protectedValue, trimmedDesc, nowMs);
    }

    public void Update(string protectedValue, string? description, long nowMs)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(protectedValue);
        ArgumentOutOfRangeException.ThrowIfNegative(nowMs);

        ProtectedValue = protectedValue;
        Description = NormalizeDescription(description);
        UpdatedAtMs = nowMs;
    }

    private static string? NormalizeDescription(string? description)
    {
        if (string.IsNullOrWhiteSpace(description))
        {
            return null;
        }

        var trimmed = description.Trim();
        return trimmed.Length > 200 ? trimmed[..200] : trimmed;
    }
}
