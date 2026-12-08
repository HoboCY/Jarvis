namespace Jarvis.Contracts;

public sealed record ScheduledRoutineResponse(
    Guid Id,
    Guid? TargetConversationId,
    string Name,
    string ActionKind,
    string? Prompt,
    string ScheduleKind,
    int HourOfDay,
    int MinuteOfHour,
    int? DayOfWeek,
    int? IntervalMinutes,
    string TimeZoneId,
    bool Enabled,
    long? NextRunAtMs,
    long? LastRunAtMs,
    string? LastSummary,
    string? LastError,
    long CreatedAtMs,
    long UpdatedAtMs,
    Guid? SkillId = null,
    string? SkillArgumentsJson = null);

public sealed record ScheduledRoutineListResponse(IReadOnlyList<ScheduledRoutineResponse> Items);

public sealed record UpsertScheduledRoutineRequest(
    string Name,
    string ActionKind,
    string ScheduleKind,
    string? Prompt = null,
    int HourOfDay = 9,
    int MinuteOfHour = 0,
    int? DayOfWeek = null,
    int? IntervalMinutes = null,
    string? TimeZoneId = null,
    bool Enabled = true,
    Guid? TargetConversationId = null,
    Guid? SkillId = null,
    string? SkillSlug = null,
    string? SkillArgumentsJson = null);

public sealed record RunRoutineResponse(
    ScheduledRoutineResponse Routine,
    bool Succeeded,
    string Summary,
    string? Error);

public sealed record RunDueRoutinesResponse(
    int CheckedCount,
    int ExecutedCount,
    int NotificationsCreated);
