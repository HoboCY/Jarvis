namespace Jarvis.Domain.Workspaces;

public sealed class ProjectProfile
{
    private ProjectProfile()
    {
    }

    private ProjectProfile(
        Guid id,
        Guid userId,
        string name,
        string rootPath,
        string? description,
        bool allowWriteFiles,
        bool allowRunCommands,
        bool allowNetwork,
        bool isDefault,
        long createdAtMs)
    {
        Id = id;
        UserId = userId;
        Name = name;
        RootPath = rootPath;
        Description = description;
        AllowWriteFiles = allowWriteFiles;
        AllowRunCommands = allowRunCommands;
        AllowNetwork = allowNetwork;
        IsDefault = isDefault;
        CreatedAtMs = createdAtMs;
        UpdatedAtMs = createdAtMs;
    }

    public Guid Id { get; private set; }

    public Guid UserId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string RootPath { get; private set; } = string.Empty;

    public string? Description { get; private set; }

    public bool AllowWriteFiles { get; private set; }

    public bool AllowRunCommands { get; private set; }

    public bool AllowNetwork { get; private set; }

    public bool IsDefault { get; private set; }

    public long CreatedAtMs { get; private set; }

    public long UpdatedAtMs { get; private set; }

    public long Version { get; private set; }

    public static ProjectProfile Create(
        Guid id,
        Guid userId,
        string name,
        string rootPath,
        string? description,
        bool allowWriteFiles,
        bool allowRunCommands,
        bool allowNetwork,
        bool isDefault,
        long nowMs)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(id, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(userId, Guid.Empty);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        ArgumentOutOfRangeException.ThrowIfNegative(nowMs);

        var (normalizedName, normalizedRoot, normalizedDesc) = Normalize(name, rootPath, description);
        return new ProjectProfile(
            id,
            userId,
            normalizedName,
            normalizedRoot,
            normalizedDesc,
            allowWriteFiles,
            allowRunCommands,
            allowNetwork,
            isDefault,
            nowMs);
    }

    public void Update(
        string name,
        string rootPath,
        string? description,
        bool allowWriteFiles,
        bool allowRunCommands,
        bool allowNetwork,
        bool isDefault,
        long nowMs)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        ArgumentOutOfRangeException.ThrowIfNegative(nowMs);

        var (normalizedName, normalizedRoot, normalizedDesc) = Normalize(name, rootPath, description);
        Name = normalizedName;
        RootPath = normalizedRoot;
        Description = normalizedDesc;
        AllowWriteFiles = allowWriteFiles;
        AllowRunCommands = allowRunCommands;
        AllowNetwork = allowNetwork;
        IsDefault = isDefault;
        UpdatedAtMs = nowMs;
    }

    public void ClearDefault(long nowMs)
    {
        if (!IsDefault)
        {
            return;
        }

        IsDefault = false;
        UpdatedAtMs = nowMs;
    }

    private static (string Name, string RootPath, string? Description) Normalize(
        string name,
        string rootPath,
        string? description)
    {
        var trimmedName = name.Trim();
        if (trimmedName.Length > 64)
        {
            trimmedName = trimmedName[..64];
        }

        var trimmedRoot = rootPath.Trim();
        if (trimmedRoot.Length > 1_000)
        {
            throw new ArgumentException("RootPath must be at most 1000 characters.", nameof(rootPath));
        }

        string? trimmedDesc = null;
        if (!string.IsNullOrWhiteSpace(description))
        {
            trimmedDesc = description.Trim();
            if (trimmedDesc.Length > 500)
            {
                trimmedDesc = trimmedDesc[..500];
            }
        }

        return (trimmedName, trimmedRoot, trimmedDesc);
    }
}
