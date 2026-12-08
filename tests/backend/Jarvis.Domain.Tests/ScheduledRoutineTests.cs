using Jarvis.Domain.Routines;
using Xunit;

namespace Jarvis.Domain.Tests;

public sealed class ScheduledRoutineTests
{
    [Fact]
    public void RoutineScheduleCalculatorComputesDailyWeekdaysWeeklyAndInterval()
    {
        var offset = TimeSpan.FromHours(8);
        // Friday 2030-01-11 10:00 +08:00
        var fridayMorning = new DateTimeOffset(2030, 1, 11, 10, 0, 0, offset).ToUniversalTime();

        var daily = RoutineScheduleCalculator.ComputeNextRunAtMs(
            RoutineScheduleKind.Daily, 9, 0, null, null, "Asia/Shanghai", fridayMorning);
        Assert.Equal(new DateTimeOffset(2030, 1, 12, 9, 0, 0, offset).ToUniversalTime().ToUnixTimeMilliseconds(), daily);

        // Weekdays skips Sat (12) and Sun (13), lands on Monday Jan 14 09:00 +08:00
        var weekdays = RoutineScheduleCalculator.ComputeNextRunAtMs(
            RoutineScheduleKind.Weekdays, 9, 0, null, null, "Asia/Shanghai", fridayMorning);
        Assert.Equal(new DateTimeOffset(2030, 1, 14, 9, 0, 0, offset).ToUniversalTime().ToUnixTimeMilliseconds(), weekdays);

        // Weekly Wednesday (DayOfWeek = 3 -> Jan 16)
        var weekly = RoutineScheduleCalculator.ComputeNextRunAtMs(
            RoutineScheduleKind.Weekly, 18, 30, 3, null, "Asia/Shanghai", fridayMorning);
        Assert.Equal(new DateTimeOffset(2030, 1, 16, 18, 30, 0, offset).ToUniversalTime().ToUnixTimeMilliseconds(), weekly);

        // Interval 45 minutes
        var interval = RoutineScheduleCalculator.ComputeNextRunAtMs(
            RoutineScheduleKind.IntervalMinutes, 0, 0, null, 45, "Asia/Shanghai", fridayMorning);
        Assert.Equal(fridayMorning.AddMinutes(45).ToUnixTimeMilliseconds(), interval);
    }

    [Fact]
    public void ScheduledRoutineCreateUpdateAndRecordRunWork()
    {
        var routine = ScheduledRoutine.Create(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            null,
            "  晨间简报  ",
            RoutineActionKind.DailyBriefing,
            null,
            RoutineScheduleKind.Daily,
            9,
            0,
            null,
            null,
            "Asia/Shanghai",
            enabled: true,
            nextRunAtMs: 5_000,
            nowMs: 1_000);

        Assert.Equal("晨间简报", routine.Name);
        Assert.Equal(5_000, routine.NextRunAtMs);

        routine.RecordRun(5_100, 90_000, "Briefing OK", null);
        Assert.Equal(5_100, routine.LastRunAtMs);
        Assert.Equal(90_000, routine.NextRunAtMs);
        Assert.Equal("Briefing OK", routine.LastSummary);
    }
}
