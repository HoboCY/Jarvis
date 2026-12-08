using Jarvis.Application.Routines;
using Jarvis.Infrastructure.Observability;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Jarvis.Infrastructure.Routines;

public sealed class RoutineWorkerOptions
{
    public const string SectionName = "RoutineWorker";

    public bool Enabled { get; set; } = true;

    public int PollingIntervalMs { get; set; } = 60_000;
}

public sealed partial class RoutineHostedService(
    IServiceScopeFactory scopeFactory,
    IOptions<RoutineWorkerOptions> options,
    ILogger<RoutineHostedService> logger,
    IRuntimeStateObserver stateObserver) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        stateObserver.SetWorker("RoutineWorker", "starting");
        if (!options.Value.Enabled)
        {
            stateObserver.SetWorker("RoutineWorker", "disabled");
            return;
        }

        stateObserver.SetWorker("RoutineWorker", "running");
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(7), stoppingToken);

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await using var scope = scopeFactory.CreateAsyncScope();
                    var result = await scope.ServiceProvider
                        .GetRequiredService<RoutineService>()
                        .ProcessDueRoutinesAsync(stoppingToken);
                    stateObserver.SetWorker("RoutineWorker", "running");
                    if (result.ExecutedCount > 0 && logger.IsEnabled(LogLevel.Information))
                    {
                        LogCycleCompleted(logger, result.ExecutedCount, result.NotificationsCreated);
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception exception)
                {
                    stateObserver.SetWorker("RoutineWorker", "faulted");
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
            stateObserver.SetWorker("RoutineWorker", "stopped");
        }
    }

    [LoggerMessage(EventId = 3801, Level = LogLevel.Information, Message = "Routine worker executed {ExecutedCount} routine(s) and created {NotificationCount} notification(s).")]
    private static partial void LogCycleCompleted(ILogger logger, int executedCount, int notificationCount);

    [LoggerMessage(EventId = 3802, Level = LogLevel.Error, Message = "Routine worker cycle failed.")]
    private static partial void LogCycleFailed(ILogger logger, Exception exception);
}
