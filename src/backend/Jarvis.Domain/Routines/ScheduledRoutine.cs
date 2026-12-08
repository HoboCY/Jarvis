namespace Jarvis.Domain.Routines;

public enum RoutineScheduleKind
{
    Daily,
    Weekdays,
    Weekly,
    IntervalMinutes
}

public enum RoutineActionKind
{
    DailyBriefing,
    AgentPrompt,
    Skill
}

public sealed class ScheduledRoutine
{
    private ScheduledRoutine()
    {
    }

    private ScheduledRoutine(
        Guid id,
        Guid userId,
        Guid? targetConversationId,
        string name,
        RoutineActionKind actionKind,
        string? prompt,
        RoutineScheduleKind scheduleKind,
        int hourOfDay,
        int minuteOfHour,
        int? dayOfWeek,
        int? intervalMinutes,
        string timeZoneId,
        bool enabled,
        long? nextRunAtMs,
        long createdAtMs,
        Guid? skillId = null,
        string? skillArgumentsJson = null)
    {
        Id = id;
        UserId = userId;
        TargetConversationId = targetConversationId;
        Name = name;
        ActionKind = actionKind;
        Prompt = prompt;
        SkillId = skillId;
        SkillArgumentsJson = skillArgumentsJson;
        ScheduleKind = scheduleKind;
        HourOfDay = hourOfDay;
        MinuteOfHour = minuteOfHour;
        DayOfWeek = dayOfWeek;
        IntervalMinutes = intervalMinutes;
        TimeZoneId = timeZoneId;
        Enabled = enabled;
        NextRunAtMs = nextRunAtMs;
        CreatedAtMs = createdAtMs;
        UpdatedAtMs = createdAtMs;
    }

    public Guid Id { get; private set; }

    public Guid UserId { get; private set; }

    public Guid? TargetConversationId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public RoutineActionKind ActionKind { get; private set; }

    public string? Prompt { get; private set; }

    public Guid? SkillId { get; private set; }

    public string? SkillArgumentsJson { get; private set; }

    public RoutineScheduleKind ScheduleKind { get; private set; }

    public int HourOfDay { get; private set; }

    public int MinuteOfHour { get; private set; }

    public int? DayOfWeek { get; private set; }

    public int? IntervalMinutes { get; private set; }

    public string TimeZoneId { get; private set; } = "Asia/Shanghai";

    public bool Enabled { get; private set; }

    public long? NextRunAtMs { get; private set; }

    public long? LastRunAtMs { get; private set; }

    public string? LastSummary { get; private set; }

    public string? LastError { get; private set; }

    public long CreatedAtMs { get; private set; }

    public long UpdatedAtMs { get; private set; }

    public long Version { get; private set; }

    public static ScheduledRoutine Create(
        Guid id,
        Guid userId,
        Guid? targetConversationId,
        string name,
        RoutineActionKind actionKind,
        string? prompt,
        RoutineScheduleKind scheduleKind,
        int hourOfDay,
        int minuteOfHour,
        int? dayOfWeek,
        int? intervalMinutes,
        string? timeZoneId,
        bool enabled,
        long? nextRunAtMs,
        long nowMs,
        Guid? skillId = null,
        string? skillArgumentsJson = null)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(id, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(userId, Guid.Empty);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentOutOfRangeException.ThrowIfNegative(nowMs);

        var (normalizedName, normalizedPrompt, clampedHour, clampedMinute, normalizedDow, clampedInterval, normalizedTz) =
            Normalize(name, actionKind, prompt, scheduleKind, hourOfDay, minuteOfHour, dayOfWeek, intervalMinutes, timeZoneId);
        var (normalizedSkillId, normalizedSkillArgs) = NormalizeSkill(actionKind, skillId, skillArgumentsJson);

        return new ScheduledRoutine(
            id,
            userId,
            targetConversationId is Guid cid && cid != Guid.Empty ? cid : null,
            normalizedName,
            actionKind,
            normalizedPrompt,
            scheduleKind,
            clampedHour,
            clampedMinute,
            normalizedDow,
            clampedInterval,
            normalizedTz,
            enabled,
            enabled ? nextRunAtMs : null,
            nowMs,
            normalizedSkillId,
            normalizedSkillArgs);
    }

    public void Update(
        Guid? targetConversationId,
        string name,
        RoutineActionKind actionKind,
        string? prompt,
        RoutineScheduleKind scheduleKind,
        int hourOfDay,
        int minuteOfHour,
        int? dayOfWeek,
        int? intervalMinutes,
        string? timeZoneId,
        bool enabled,
        long? nextRunAtMs,
        long nowMs,
        Guid? skillId = null,
        string? skillArgumentsJson = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentOutOfRangeException.ThrowIfNegative(nowMs);

        var (normalizedName, normalizedPrompt, clampedHour, clampedMinute, normalizedDow, clampedInterval, normalizedTz) =
            Normalize(name, actionKind, prompt, scheduleKind, hourOfDay, minuteOfHour, dayOfWeek, intervalMinutes, timeZoneId);
        var (normalizedSkillId, normalizedSkillArgs) = NormalizeSkill(actionKind, skillId, skillArgumentsJson);

        TargetConversationId = targetConversationId is Guid cid && cid != Guid.Empty ? cid : null;
        Name = normalizedName;
        ActionKind = actionKind;
        Prompt = normalizedPrompt;
        SkillId = normalizedSkillId;
        SkillArgumentsJson = normalizedSkillArgs;
        ScheduleKind = scheduleKind;
        HourOfDay = clampedHour;
        MinuteOfHour = clampedMinute;
        DayOfWeek = normalizedDow;
        IntervalMinutes = clampedInterval;
        TimeZoneId = normalizedTz;
        Enabled = enabled;
        NextRunAtMs = enabled ? nextRunAtMs : null;
        UpdatedAtMs = nowMs;
    }

    public void RecordRun(long ranAtMs, long? nextRunAtMs, string? summary, string? error)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(ranAtMs);
        LastRunAtMs = ranAtMs;
        NextRunAtMs = Enabled ? nextRunAtMs : null;
        LastSummary = Truncate(summary, 2_000);
        LastError = Truncate(error, 500);
        UpdatedAtMs = ranAtMs;
    }

    private static (
        string Name,
        string? Prompt,
        int Hour,
        int Minute,
        int? DayOfWeek,
        int? IntervalMinutes,
        string TimeZoneId) Normalize(
        string name,
        RoutineActionKind actionKind,
        string? prompt,
        RoutineScheduleKind scheduleKind,
        int hourOfDay,
        int minuteOfHour,
        int? dayOfWeek,
        int? intervalMinutes,
        string? timeZoneId)
    {
        var trimmedName = name.Trim();
        if (trimmedName.Length > 100)
        {
            trimmedName = trimmedName[..100];
        }

        string? normalizedPrompt = null;
        if (actionKind == RoutineActionKind.AgentPrompt)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(prompt);
            normalizedPrompt = prompt.Trim();
            if (normalizedPrompt.Length > 4_000)
            {
                normalizedPrompt = normalizedPrompt[..4_000];
            }
        }
        else if (!string.IsNullOrWhiteSpace(prompt))
        {
            normalizedPrompt = prompt.Trim();
            if (normalizedPrompt.Length > 4_000)
            {
                normalizedPrompt = normalizedPrompt[..4_000];
            }
        }

        var clampedHour = Math.Clamp(hourOfDay, 0, 23);
        var clampedMinute = Math.Clamp(minuteOfHour, 0, 59);
        int? normalizedDow = scheduleKind == RoutineScheduleKind.Weekly
            ? Math.Clamp(dayOfWeek ?? 1, 0, 6)
            : null;
        int? clampedInterval = scheduleKind == RoutineScheduleKind.IntervalMinutes
            ? Math.Clamp(intervalMinutes ?? 60, 15, 10_080)
            : null;
        var tz = string.IsNullOrWhiteSpace(timeZoneId) ? "Asia/Shanghai" : timeZoneId.Trim();
        if (tz.Length > 64)
        {
            tz = tz[..64];
        }

        return (trimmedName, normalizedPrompt, clampedHour, clampedMinute, normalizedDow, clampedInterval, tz);
    }

    private static string? Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }

    private static (Guid? SkillId, string? SkillArgsJson) NormalizeSkill(
        RoutineActionKind actionKind,
        Guid? skillId,
        string? skillArgumentsJson)
    {
        if (actionKind != RoutineActionKind.Skill)
        {
            return (null, null);
        }

        if (skillId is not Guid id || id == Guid.Empty)
        {
            throw new ArgumentException("SkillId is required when ActionKind is Skill.", nameof(skillId));
        }

        return (id, Truncate(skillArgumentsJson, 8_000));
    }
}

public static class RoutineScheduleCalculator
{
    private static readonly TimeSpan FallbackOffset = TimeSpan.FromHours(8);

    public static long? ComputeNextRunAtMs(
        RoutineScheduleKind kind,
        int hourOfDay,
        int minuteOfHour,
        int? dayOfWeek,
        int? intervalMinutes,
        string? timeZoneId,
        DateTimeOffset referenceUtc)
    {
        var clampedHour = Math.Clamp(hourOfDay, 0, 23);
        var clampedMinute = Math.Clamp(minuteOfHour, 0, 59);

        if (kind == RoutineScheduleKind.IntervalMinutes)
        {
            var interval = Math.Clamp(intervalMinutes ?? 60, 15, 10_080);
            return referenceUtc.ToUniversalTime().AddMinutes(interval).ToUnixTimeMilliseconds();
        }

        var tz = ResolveTimeZone(timeZoneId);
        var localNow = TimeZoneInfo.ConvertTime(referenceUtc.ToUniversalTime(), tz);

        var candidate = new DateTimeOffset(
            localNow.Year,
            localNow.Month,
            localNow.Day,
            clampedHour,
            clampedMinute,
            0,
            localNow.Offset);

        if (candidate <= localNow)
        {
            candidate = candidate.AddDays(1);
        }

        if (kind == RoutineScheduleKind.Weekdays)
        {
            while (candidate.DayOfWeek is System.DayOfWeek.Saturday or System.DayOfWeek.Sunday)
            {
                candidate = candidate.AddDays(1);
            }
        }
        else if (kind == RoutineScheduleKind.Weekly)
        {
            var targetDow = (System.DayOfWeek)Math.Clamp(dayOfWeek ?? 1, 0, 6);
            while (candidate.DayOfWeek != targetDow)
            {
                candidate = candidate.AddDays(1);
            }
        }

        return candidate.ToUniversalTime().ToUnixTimeMilliseconds();
    }

    private static TimeZoneInfo ResolveTimeZone(string? timeZoneId)
    {
        if (!string.IsNullOrWhiteSpace(timeZoneId))
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(timeZoneId.Trim());
            }
            catch (TimeZoneNotFoundException)
            {
            }
            catch (InvalidTimeZoneException)
            {
            }
        }

        return TimeZoneInfo.CreateCustomTimeZone("Jarvis+08", FallbackOffset, "Asia/Shanghai", "Asia/Shanghai");
    }
}
