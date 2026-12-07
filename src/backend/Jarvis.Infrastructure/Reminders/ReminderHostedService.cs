using Jarvis.Application.Reminders;
using Jarvis.Infrastructure.Observability;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Jarvis.Infrastructure.Reminders;

public sealed class ReminderWorkerOptions
{
    public const string SectionName = "ReminderWorker";

    public bool Enabled { get; set; } = true;

    public int PollingIntervalMs { get; set; } = 60_000;
}

public sealed partial class ReminderHostedService(
    IServiceScopeFactory scopeFactory,
    IOptions<ReminderWorkerOptions> options,
    ILogger<ReminderHostedService> logger,
    IRuntimeStateObserver stateObserver) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        stateObserver.SetWorker("ReminderWorker", "starting");
        if (!options.Value.Enabled)
        {
            stateObserver.SetWorker("ReminderWorker", "disabled");
            return;
        }

        stateObserver.SetWorker("ReminderWorker", "running");
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await using var scope = scopeFactory.CreateAsyncScope();
                    var result = await scope.ServiceProvider
                        .GetRequiredService<ReminderService>()
                        .ProcessDueRemindersAsync(stoppingToken);
                    stateObserver.SetWorker("ReminderWorker", "running");
                    if (result.NotificationsCreated > 0 && logger.IsEnabled(LogLevel.Information))
                    {
                        LogCycleCompleted(logger, result.NotificationsCreated);
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception exception)
                {
                    stateObserver.SetWorker("ReminderWorker", "faulted");
                    if (logger.IsEnabled(LogLevel.Error))
                    {
                        LogCycleFailed(logger, exception);
                    }
                }

                await Task.Delay(Math.Clamp(options.Value.PollingIntervalMs, 100, 3_600_000), stoppingToken);
            }
        }
        finally
        {
            stateObserver.SetWorker("ReminderWorker", "stopped");
        }
    }

    [LoggerMessage(EventId = 3601, Level = LogLevel.Information, Message = "Reminder worker created {NotificationCount} due notification(s).")]
    private static partial void LogCycleCompleted(ILogger logger, int notificationCount);

    [LoggerMessage(EventId = 3602, Level = LogLevel.Error, Message = "Reminder worker cycle failed.")]
    private static partial void LogCycleFailed(ILogger logger, Exception exception);
}
