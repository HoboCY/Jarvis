namespace Jarvis.Domain.Knowledge;

public sealed class KnowledgeFolderSource
{
    private KnowledgeFolderSource()
    {
    }

    private KnowledgeFolderSource(
        Guid id,
        Guid userId,
        string name,
        string rootPath,
        string includeExtensionsJson,
        bool enabled,
        int autoSyncIntervalMinutes,
        long nowMs)
    {
        Id = id;
        UserId = userId;
        Name = name;
        RootPath = rootPath;
        IncludeExtensionsJson = includeExtensionsJson;
        Enabled = enabled;
        AutoSyncIntervalMinutes = autoSyncIntervalMinutes;
        CreatedAtMs = nowMs;
        UpdatedAtMs = nowMs;
    }

    public Guid Id { get; private set; }

    public Guid UserId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string RootPath { get; private set; } = string.Empty;

    public string IncludeExtensionsJson { get; private set; } = "[]";

    public bool Enabled { get; private set; }

    public int AutoSyncIntervalMinutes { get; private set; }

    public long? LastSyncedAtMs { get; private set; }

    public string? LastSyncSummary { get; private set; }

    public string? LastSyncError { get; private set; }

    public long CreatedAtMs { get; private set; }

    public long UpdatedAtMs { get; private set; }

    public long Version { get; private set; }

    public static KnowledgeFolderSource Create(
        Guid id,
        Guid userId,
        string name,
        string rootPath,
        string includeExtensionsJson,
        bool enabled,
        int autoSyncIntervalMinutes,
        long nowMs)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(id, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(userId, Guid.Empty);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        ArgumentOutOfRangeException.ThrowIfNegative(autoSyncIntervalMinutes);
        ArgumentOutOfRangeException.ThrowIfNegative(nowMs);

        return new KnowledgeFolderSource(
            id,
            userId,
            name.Trim(),
            rootPath.Trim(),
            string.IsNullOrWhiteSpace(includeExtensionsJson) ? "[]" : includeExtensionsJson,
            enabled,
            autoSyncIntervalMinutes,
            nowMs);
    }

    public void Update(
        string name,
        string rootPath,
        string includeExtensionsJson,
        bool enabled,
        int autoSyncIntervalMinutes,
        long nowMs)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        ArgumentOutOfRangeException.ThrowIfNegative(autoSyncIntervalMinutes);
        ArgumentOutOfRangeException.ThrowIfNegative(nowMs);

        Name = name.Trim();
        RootPath = rootPath.Trim();
        IncludeExtensionsJson = string.IsNullOrWhiteSpace(includeExtensionsJson) ? "[]" : includeExtensionsJson;
        Enabled = enabled;
        AutoSyncIntervalMinutes = autoSyncIntervalMinutes;
        UpdatedAtMs = nowMs;
    }

    public void RecordSyncSuccess(string summary, long nowMs)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(summary);
        ArgumentOutOfRangeException.ThrowIfNegative(nowMs);

        LastSyncedAtMs = nowMs;
        LastSyncSummary = summary.Trim();
        LastSyncError = null;
        UpdatedAtMs = nowMs;
    }

    public void RecordSyncFailure(string error, long nowMs)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(error);
        ArgumentOutOfRangeException.ThrowIfNegative(nowMs);

        LastSyncError = error.Trim();
        UpdatedAtMs = nowMs;
    }
}
