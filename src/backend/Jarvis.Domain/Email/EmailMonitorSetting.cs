namespace Jarvis.Domain.Email;

public sealed class EmailMonitorSetting
{
    private EmailMonitorSetting()
    {
    }

    private EmailMonitorSetting(
        Guid userId,
        bool enabled,
        int intervalMinutes,
        int maxEmailsPerCheck,
        bool useAiClassification,
        string vipSendersJson,
        string importantKeywordsJson,
        long updatedAtMs,
        bool autoMarkReadOnList = true)
    {
        UserId = userId;
        Enabled = enabled;
        IntervalMinutes = ClampInterval(intervalMinutes);
        MaxEmailsPerCheck = ClampMaxEmails(maxEmailsPerCheck);
        UseAiClassification = useAiClassification;
        VipSendersJson = vipSendersJson;
        ImportantKeywordsJson = importantKeywordsJson;
        UpdatedAtMs = updatedAtMs;
        AutoMarkReadOnList = autoMarkReadOnList;
        Version = 1;
    }

    public Guid UserId { get; private set; }

    public bool Enabled { get; private set; }

    public int IntervalMinutes { get; private set; }

    public int MaxEmailsPerCheck { get; private set; }

    public bool UseAiClassification { get; private set; }

    public bool AutoMarkReadOnList { get; private set; } = true;

    public string VipSendersJson { get; private set; } = "[]";

    public string ImportantKeywordsJson { get; private set; } = "[]";

    public long? LastCheckedAtMs { get; private set; }

    public string? LastSummary { get; private set; }

    public string? LastError { get; private set; }

    public long UpdatedAtMs { get; private set; }

    public long Version { get; private set; }

    public static EmailMonitorSetting CreateDefault(
        Guid userId,
        long nowMs,
        int defaultIntervalMinutes = 10)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(userId, Guid.Empty);
        return new EmailMonitorSetting(
            userId,
            enabled: true,
            intervalMinutes: defaultIntervalMinutes,
            maxEmailsPerCheck: 15,
            useAiClassification: true,
            vipSendersJson: "[]",
            importantKeywordsJson: "[]",
            updatedAtMs: nowMs,
            autoMarkReadOnList: true);
    }

    public void UpdatePreferences(
        bool enabled,
        int intervalMinutes,
        int maxEmailsPerCheck,
        bool useAiClassification,
        string vipSendersJson,
        string importantKeywordsJson,
        long nowMs,
        bool? autoMarkReadOnList = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(vipSendersJson);
        ArgumentException.ThrowIfNullOrWhiteSpace(importantKeywordsJson);

        Enabled = enabled;
        IntervalMinutes = ClampInterval(intervalMinutes);
        MaxEmailsPerCheck = ClampMaxEmails(maxEmailsPerCheck);
        UseAiClassification = useAiClassification;
        if (autoMarkReadOnList.HasValue)
        {
            AutoMarkReadOnList = autoMarkReadOnList.Value;
        }
        VipSendersJson = vipSendersJson;
        ImportantKeywordsJson = importantKeywordsJson;
        UpdatedAtMs = nowMs;
        Version++;
    }

    public void RecordCheckSucceeded(long checkedAtMs, string summary)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(summary);
        LastCheckedAtMs = checkedAtMs;
        LastSummary = summary.Length > 500 ? summary[..500] : summary;
        LastError = null;
        UpdatedAtMs = checkedAtMs;
        Version++;
    }

    public void RecordCheckFailed(long checkedAtMs, string error)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(error);
        LastCheckedAtMs = checkedAtMs;
        LastError = error.Length > 500 ? error[..500] : error;
        UpdatedAtMs = checkedAtMs;
        Version++;
    }

    private static int ClampInterval(int value) => Math.Clamp(value, 1, 1440);

    private static int ClampMaxEmails(int value) => Math.Clamp(value, 1, 25);
}
