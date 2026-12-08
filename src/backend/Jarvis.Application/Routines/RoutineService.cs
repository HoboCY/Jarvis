using System.Globalization;
using System.Text;
using Jarvis.Application.Actions;
using Jarvis.Application.Calendar;
using Jarvis.Application.Email;
using Jarvis.Application.Reminders;
using Jarvis.Application.Skills;
using Jarvis.Contracts;
using Jarvis.Domain.Notifications;
using Jarvis.Domain.Routines;
using Jarvis.Domain.Skills;

namespace Jarvis.Application.Routines;

public enum RoutineOperationStatus
{
    Succeeded,
    NotFound,
    Conflict,
    Invalid
}

public sealed record RoutineOperation<T>(
    RoutineOperationStatus Status,
    T? Value = default,
    string? Detail = null);

public sealed class RoutineService(
    IRoutineStore store,
    CalendarToolService calendarService,
    ReminderService reminderService,
    EmailToolService emailService,
    ExternalActionService actionService,
    IRoutinePromptExecutor promptExecutor,
    TimeProvider timeProvider,
    SkillService? skillService = null)
{
    private static readonly TimeSpan DefaultLocalOffset = TimeSpan.FromHours(8);

    public async Task<ScheduledRoutineListResponse> ListAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        var items = await store.ListAsync(userId, cancellationToken);
        return new ScheduledRoutineListResponse(items.Select(MapToResponse).ToArray());
    }

    public async Task<RoutineOperation<ScheduledRoutineResponse>> CreateAsync(
        Guid userId,
        UpsertScheduledRoutineRequest? request,
        CancellationToken cancellationToken)
    {
        if (!TryValidateRequest(request, out var normalized, out var error))
        {
            return new(RoutineOperationStatus.Invalid, Detail: error);
        }

        var existing = await store.FindByNameAsync(userId, normalized.Name, cancellationToken);
        if (existing is not null)
        {
            return new(RoutineOperationStatus.Conflict, Detail: $"A routine named '{normalized.Name}' already exists.");
        }

        var (resolvedSkillId, skillError) = await ResolveRoutineSkillAsync(userId, normalized, cancellationToken);
        if (skillError is not null)
        {
            return new(RoutineOperationStatus.Invalid, Detail: skillError);
        }

        var now = timeProvider.GetUtcNow();
        var nextRunAtMs = normalized.Enabled
            ? RoutineScheduleCalculator.ComputeNextRunAtMs(
                normalized.ScheduleKind,
                normalized.HourOfDay,
                normalized.MinuteOfHour,
                normalized.DayOfWeek,
                normalized.IntervalMinutes,
                normalized.TimeZoneId,
                now)
            : null;

        var routine = ScheduledRoutine.Create(
            Guid.CreateVersion7(),
            userId,
            normalized.TargetConversationId,
            normalized.Name,
            normalized.ActionKind,
            normalized.Prompt,
            normalized.ScheduleKind,
            normalized.HourOfDay,
            normalized.MinuteOfHour,
            normalized.DayOfWeek,
            normalized.IntervalMinutes,
            normalized.TimeZoneId,
            normalized.Enabled,
            nextRunAtMs,
            now.ToUnixTimeMilliseconds(),
            resolvedSkillId,
            normalized.SkillArgumentsJson);

        await store.AddAsync(routine, cancellationToken);
        return new(RoutineOperationStatus.Succeeded, MapToResponse(routine));
    }

    public async Task<RoutineOperation<ScheduledRoutineResponse>> UpdateAsync(
        Guid userId,
        Guid routineId,
        UpsertScheduledRoutineRequest? request,
        CancellationToken cancellationToken)
    {
        if (routineId == Guid.Empty)
        {
            return new(RoutineOperationStatus.NotFound, Detail: "Routine was not found.");
        }

        if (!TryValidateRequest(request, out var normalized, out var error))
        {
            return new(RoutineOperationStatus.Invalid, Detail: error);
        }

        var existing = await store.GetAsync(userId, routineId, cancellationToken);
        if (existing is null)
        {
            return new(RoutineOperationStatus.NotFound, Detail: "Routine was not found.");
        }

        var duplicate = await store.FindByNameAsync(userId, normalized.Name, cancellationToken);
        if (duplicate is not null && duplicate.Id != existing.Id)
        {
            return new(RoutineOperationStatus.Conflict, Detail: $"A routine named '{normalized.Name}' already exists.");
        }

        var (resolvedSkillId, skillError) = await ResolveRoutineSkillAsync(userId, normalized, cancellationToken);
        if (skillError is not null)
        {
            return new(RoutineOperationStatus.Invalid, Detail: skillError);
        }

        var now = timeProvider.GetUtcNow();
        var nextRunAtMs = normalized.Enabled
            ? RoutineScheduleCalculator.ComputeNextRunAtMs(
                normalized.ScheduleKind,
                normalized.HourOfDay,
                normalized.MinuteOfHour,
                normalized.DayOfWeek,
                normalized.IntervalMinutes,
                normalized.TimeZoneId,
                now)
            : null;

        existing.Update(
            normalized.TargetConversationId,
            normalized.Name,
            normalized.ActionKind,
            normalized.Prompt,
            normalized.ScheduleKind,
            normalized.HourOfDay,
            normalized.MinuteOfHour,
            normalized.DayOfWeek,
            normalized.IntervalMinutes,
            normalized.TimeZoneId,
            normalized.Enabled,
            nextRunAtMs,
            now.ToUnixTimeMilliseconds(),
            resolvedSkillId,
            normalized.SkillArgumentsJson);

        await store.UpdateAsync(existing, cancellationToken);
        return new(RoutineOperationStatus.Succeeded, MapToResponse(existing));
    }

    public async Task<RoutineOperation<ScheduledRoutineResponse>> UpsertByNameAsync(
        Guid userId,
        UpsertScheduledRoutineRequest? request,
        CancellationToken cancellationToken)
    {
        if (!TryValidateRequest(request, out var normalized, out var error))
        {
            return new(RoutineOperationStatus.Invalid, Detail: error);
        }

        var existing = await store.FindByNameAsync(userId, normalized.Name, cancellationToken);
        return existing is null
            ? await CreateAsync(userId, request, cancellationToken)
            : await UpdateAsync(userId, existing.Id, request, cancellationToken);
    }

    public Task<bool> DeleteAsync(
        Guid userId,
        Guid routineId,
        CancellationToken cancellationToken)
    {
        if (routineId == Guid.Empty)
        {
            return Task.FromResult(false);
        }

        return store.DeleteAsync(userId, routineId, cancellationToken);
    }

    public async Task<RoutineOperation<RunRoutineResponse>> RunNowAsync(
        Guid userId,
        Guid routineId,
        CancellationToken cancellationToken)
    {
        if (routineId == Guid.Empty)
        {
            return new(RoutineOperationStatus.NotFound, Detail: "Routine was not found.");
        }

        var routine = await store.GetAsync(userId, routineId, cancellationToken);
        if (routine is null)
        {
            return new(RoutineOperationStatus.NotFound, Detail: "Routine was not found.");
        }

        var (succeeded, summary, error, _) = await ExecuteRoutineAsync(routine, cancellationToken);
        return new(
            RoutineOperationStatus.Succeeded,
            new RunRoutineResponse(MapToResponse(routine), succeeded, summary, error));
    }

    public async Task<RunDueRoutinesResponse> ProcessDueRoutinesAsync(CancellationToken cancellationToken)
    {
        var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        var due = await store.ListDueEnabledAsync(nowMs, 25, cancellationToken);
        var executed = 0;
        var notifications = 0;

        foreach (var routine in due)
        {
            var (_, _, _, notificationCreated) = await ExecuteRoutineAsync(routine, cancellationToken);
            executed++;
            if (notificationCreated)
            {
                notifications++;
            }
        }

        return new RunDueRoutinesResponse(due.Count, executed, notifications);
    }

    private async Task<(bool Succeeded, string Summary, string? Error, bool NotificationCreated)> ExecuteRoutineAsync(
        ScheduledRoutine routine,
        CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var ranAtMs = now.ToUnixTimeMilliseconds();

        bool succeeded;
        string output;
        string? error;

        if (routine.ActionKind == RoutineActionKind.DailyBriefing)
        {
            output = await BuildDailyBriefingAsync(routine.UserId, now, cancellationToken);
            succeeded = true;
            error = null;
        }
        else if (routine.ActionKind == RoutineActionKind.Skill)
        {
            if (skillService is null || routine.SkillId is not Guid skillId || skillId == Guid.Empty)
            {
                succeeded = false;
                output = string.Empty;
                error = "Skill execution service is unavailable or SkillId is missing.";
            }
            else
            {
                var runOp = await skillService.RunDirectAsync(
                    routine.UserId,
                    skillId,
                    new RunSkillRequest(routine.SkillArgumentsJson),
                    cancellationToken);
                if (runOp.Status != SkillOperationStatus.Succeeded || runOp.Value is null)
                {
                    succeeded = false;
                    output = string.Empty;
                    error = runOp.Detail ?? "Skill execution failed.";
                }
                else
                {
                    succeeded = runOp.Value.Succeeded;
                    output = string.IsNullOrWhiteSpace(runOp.Value.Stdout)
                        ? $"技能执行完成（exit {runOp.Value.ExitCode}, {runOp.Value.DurationMs}ms）。"
                        : runOp.Value.Stdout;
                    error = runOp.Value.Succeeded
                        ? null
                        : (runOp.Value.Error ?? runOp.Value.Stderr);
                }
            }
        }
        else
        {
            (succeeded, output, error) = await promptExecutor.ExecutePromptAsync(
                routine.UserId,
                routine.TargetConversationId,
                routine.Prompt ?? string.Empty,
                cancellationToken);
        }

        var nextRunAtMs = routine.Enabled
            ? RoutineScheduleCalculator.ComputeNextRunAtMs(
                routine.ScheduleKind,
                routine.HourOfDay,
                routine.MinuteOfHour,
                routine.DayOfWeek,
                routine.IntervalMinutes,
                routine.TimeZoneId,
                now)
            : null;

        routine.RecordRun(ranAtMs, nextRunAtMs, succeeded ? output : null, error);

        Notification? notification = null;
        if (!string.IsNullOrWhiteSpace(output) || !string.IsNullOrWhiteSpace(error))
        {
            notification = Notification.Create(
                Guid.CreateVersion7(),
                routine.UserId,
                routine.TargetConversationId,
                taskId: null,
                type: "routine.completed",
                severity: succeeded ? NotificationSeverity.Info : NotificationSeverity.Warning,
                title: succeeded ? $"定时简报：{routine.Name}" : $"定时任务失败：{routine.Name}",
                body: succeeded ? output : (error ?? "定时任务执行失败。"),
                dedupKey: $"routine:{routine.Id:D}:{ranAtMs}",
                nowMs: ranAtMs);
        }

        await store.RecordRunWithNotificationAsync(routine, notification, cancellationToken);
        return (succeeded, output, error, notification is not null);
    }

    private async Task<string> BuildDailyBriefingAsync(
        Guid userId,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken)
    {
        var localNow = nowUtc.ToOffset(DefaultLocalOffset);
        var dayStart = new DateTimeOffset(localNow.Year, localNow.Month, localNow.Day, 0, 0, 0, DefaultLocalOffset);
        var dayEnd = dayStart.AddDays(1);

        var calendarTask = calendarService.ListEventsAsync(
            userId,
            providerFilter: null,
            startIso: dayStart.ToString("O", CultureInfo.InvariantCulture),
            endIso: dayEnd.ToString("O", CultureInfo.InvariantCulture),
            maxResults: 20,
            cancellationToken: cancellationToken);
        var remindersTask = reminderService.ListAsync(userId, includeCompleted: false, limit: 20, cancellationToken);
        // Never mark unread emails as read during automated briefing!
        var emailsTask = emailService.ListEmailsAsync(
            userId,
            new EmailSearchQuery(Provider: null, UnreadOnly: true, MaxResults: 10, ExcludePromotions: true),
            cancellationToken);
        var actionsTask = actionService.ListAsync(userId, "pending", 20, cancellationToken);

        await Task.WhenAll(calendarTask, remindersTask, emailsTask, actionsTask);

        var cal = await calendarTask;
        var reminders = await remindersTask;
        var emails = await emailsTask;
        var actions = await actionsTask;

        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"### 📅 今日简报（{localNow:yyyy-MM-dd}）");

        sb.AppendLine();
        sb.AppendLine("**今日日程**");
        if (cal.Events.Count == 0)
        {
            sb.AppendLine("- 今日暂无日程安排。");
        }
        else
        {
            foreach (var ev in cal.Events.Take(10))
            {
                var startLocal = ev.StartUtc.ToOffset(DefaultLocalOffset);
                var endLocal = ev.EndUtc.ToOffset(DefaultLocalOffset);
                var timeLabel = ev.IsAllDay ? "全天" : $"{startLocal:HH:mm}–{endLocal:HH:mm}";
                sb.AppendLine(CultureInfo.InvariantCulture, $"- {timeLabel} {ev.Title} ({ev.Provider.ToString().ToLowerInvariant()})");
            }
        }

        sb.AppendLine();
        sb.AppendLine("**待办提醒**");
        if (reminders.Items.Count == 0)
        {
            sb.AppendLine("- 当前没有待处理提醒。");
        }
        else
        {
            foreach (var r in reminders.Items.Take(10))
            {
                var dueStr = r.DueAtMs is long dueMs
                    ? DateTimeOffset.FromUnixTimeMilliseconds(dueMs).ToOffset(DefaultLocalOffset).ToString("MM-dd", CultureInfo.InvariantCulture)
                    : "无截止日";
                sb.AppendLine(CultureInfo.InvariantCulture, $"- {r.Title}（{dueStr}）");
            }
        }

        sb.AppendLine();
        sb.AppendLine("**未读重要邮件**");
        if (emails.Messages.Count == 0)
        {
            sb.AppendLine("- 暂无新的未读邮件。");
        }
        else
        {
            foreach (var msg in emails.Messages.Take(8))
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"- [{msg.Provider.ToString().ToLowerInvariant()}] {msg.Subject} · {msg.From}");
            }
        }

        if (actions.Items.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine(CultureInfo.InvariantCulture, $"**待审批外部操作**：共 {actions.Items.Count} 项等待确认。");
        }

        return sb.ToString().Trim();
    }

    internal static ScheduledRoutineResponse MapToResponse(ScheduledRoutine routine) => new(
        Id: routine.Id,
        TargetConversationId: routine.TargetConversationId,
        Name: routine.Name,
        ActionKind: FormatActionKind(routine.ActionKind),
        Prompt: routine.Prompt,
        ScheduleKind: FormatScheduleKind(routine.ScheduleKind),
        HourOfDay: routine.HourOfDay,
        MinuteOfHour: routine.MinuteOfHour,
        DayOfWeek: routine.DayOfWeek,
        IntervalMinutes: routine.IntervalMinutes,
        TimeZoneId: routine.TimeZoneId,
        Enabled: routine.Enabled,
        NextRunAtMs: routine.NextRunAtMs,
        LastRunAtMs: routine.LastRunAtMs,
        LastSummary: routine.LastSummary,
        LastError: routine.LastError,
        CreatedAtMs: routine.CreatedAtMs,
        UpdatedAtMs: routine.UpdatedAtMs,
        SkillId: routine.SkillId,
        SkillArgumentsJson: routine.SkillArgumentsJson);

    private async Task<(Guid? SkillId, string? Error)> ResolveRoutineSkillAsync(
        Guid userId,
        NormalizedRoutineRequest normalized,
        CancellationToken cancellationToken)
    {
        if (normalized.ActionKind != RoutineActionKind.Skill)
        {
            return (null, null);
        }

        if (skillService is null)
        {
            return (null, "SkillService is not configured.");
        }

        SkillResponse? skill = null;
        if (!string.IsNullOrWhiteSpace(normalized.SkillSlug))
        {
            var found = await skillService.FindBySlugAsync(userId, normalized.SkillSlug, cancellationToken);
            if (found is not null)
            {
                skill = SkillService.MapToResponse(found);
            }
        }
        else if (normalized.SkillId is Guid id && id != Guid.Empty)
        {
            var list = await skillService.ListAsync(userId, cancellationToken);
            skill = list.Items.FirstOrDefault(s => s.Id == id);
        }

        if (skill is null)
        {
            return (null, "Specified skill was not found.");
        }

        if (string.Equals(skill.RuntimeKind, "none", StringComparison.OrdinalIgnoreCase))
        {
            return (null, $"Skill '{skill.Slug}' has no executable script.");
        }

        if (!string.Equals(skill.TrustMode, SkillService.FormatTrustMode(SkillTrustMode.TrustedAutoRun), StringComparison.Ordinal))
        {
            return (null, $"Skill '{skill.Slug}' must be marked as Trusted (已信任自动运行) before scheduling as a background routine.");
        }

        return (skill.Id, null);
    }

    private static bool TryValidateRequest(
        UpsertScheduledRoutineRequest? request,
        out NormalizedRoutineRequest normalized,
        out string error)
    {
        normalized = null!;
        error = string.Empty;
        if (request is null)
        {
            error = "Request body is required.";
            return false;
        }

        var name = request.Name?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(name) || name.Length > 100)
        {
            error = "Name is required and must be at most 100 characters.";
            return false;
        }

        if (!TryParseActionKind(request.ActionKind, out var actionKind))
        {
            error = "ActionKind must be 'dailyBriefing', 'agentPrompt', or 'skill'.";
            return false;
        }

        if (!TryParseScheduleKind(request.ScheduleKind, out var scheduleKind))
        {
            error = "ScheduleKind must be 'daily', 'weekdays', 'weekly', or 'intervalMinutes'.";
            return false;
        }

        if (actionKind == RoutineActionKind.AgentPrompt && string.IsNullOrWhiteSpace(request.Prompt))
        {
            error = "Prompt is required when ActionKind is 'agentPrompt'.";
            return false;
        }

        if (actionKind == RoutineActionKind.Skill
            && (request.SkillId is null || request.SkillId == Guid.Empty)
            && string.IsNullOrWhiteSpace(request.SkillSlug))
        {
            error = "SkillId or SkillSlug is required when ActionKind is 'skill'.";
            return false;
        }

        if (request.HourOfDay is < 0 or > 23)
        {
            error = "HourOfDay must be between 0 and 23.";
            return false;
        }

        if (request.MinuteOfHour is < 0 or > 59)
        {
            error = "MinuteOfHour must be between 0 and 59.";
            return false;
        }

        if (scheduleKind == RoutineScheduleKind.Weekly && request.DayOfWeek is < 0 or > 6)
        {
            error = "DayOfWeek must be between 0 (Sunday) and 6 (Saturday) for weekly routines.";
            return false;
        }

        if (scheduleKind == RoutineScheduleKind.IntervalMinutes && request.IntervalMinutes is < 15 or > 10_080)
        {
            error = "IntervalMinutes must be between 15 and 10080.";
            return false;
        }

        var tz = string.IsNullOrWhiteSpace(request.TimeZoneId) ? "Asia/Shanghai" : request.TimeZoneId.Trim();
        normalized = new NormalizedRoutineRequest(
            name,
            actionKind,
            request.Prompt?.Trim(),
            scheduleKind,
            request.HourOfDay,
            request.MinuteOfHour,
            request.DayOfWeek,
            request.IntervalMinutes,
            tz,
            request.Enabled,
            request.TargetConversationId,
            request.SkillId,
            request.SkillSlug?.Trim().ToLowerInvariant(),
            request.SkillArgumentsJson?.Trim());
        return true;
    }

    private static bool TryParseActionKind(string? raw, out RoutineActionKind kind)
    {
        switch (raw?.Trim().ToLowerInvariant())
        {
            case "dailybriefing":
            case "daily_briefing":
                kind = RoutineActionKind.DailyBriefing;
                return true;
            case "agentprompt":
            case "agent_prompt":
                kind = RoutineActionKind.AgentPrompt;
                return true;
            case "skill":
                kind = RoutineActionKind.Skill;
                return true;
            default:
                kind = default;
                return false;
        }
    }

    private static bool TryParseScheduleKind(string? raw, out RoutineScheduleKind kind)
    {
        switch (raw?.Trim().ToLowerInvariant())
        {
            case "daily":
                kind = RoutineScheduleKind.Daily;
                return true;
            case "weekdays":
                kind = RoutineScheduleKind.Weekdays;
                return true;
            case "weekly":
                kind = RoutineScheduleKind.Weekly;
                return true;
            case "intervalminutes":
            case "interval_minutes":
            case "interval":
                kind = RoutineScheduleKind.IntervalMinutes;
                return true;
            default:
                kind = default;
                return false;
        }
    }

    private static string FormatActionKind(RoutineActionKind kind) => kind switch
    {
        RoutineActionKind.DailyBriefing => "dailyBriefing",
        RoutineActionKind.AgentPrompt => "agentPrompt",
        RoutineActionKind.Skill => "skill",
        _ => "dailyBriefing"
    };

    private static string FormatScheduleKind(RoutineScheduleKind kind) => kind switch
    {
        RoutineScheduleKind.Daily => "daily",
        RoutineScheduleKind.Weekdays => "weekdays",
        RoutineScheduleKind.Weekly => "weekly",
        RoutineScheduleKind.IntervalMinutes => "intervalMinutes",
        _ => "daily"
    };

    private sealed record NormalizedRoutineRequest(
        string Name,
        RoutineActionKind ActionKind,
        string? Prompt,
        RoutineScheduleKind ScheduleKind,
        int HourOfDay,
        int MinuteOfHour,
        int? DayOfWeek,
        int? IntervalMinutes,
        string TimeZoneId,
        bool Enabled,
        Guid? TargetConversationId,
        Guid? SkillId,
        string? SkillSlug,
        string? SkillArgumentsJson);
}
