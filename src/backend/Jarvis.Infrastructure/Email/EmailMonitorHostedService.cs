using Jarvis.Application.Email;
using Jarvis.Infrastructure.Observability;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Jarvis.Infrastructure.Email;

public sealed class EmailMonitorOptions
{
    public const string SectionName = "EmailMonitor";

    public bool Enabled { get; set; } = true;

    public int PollingIntervalMs { get; set; } = 30_000;

    public int DefaultIntervalMinutes { get; set; } = 10;

    public int LookbackHours { get; set; } = 24;

    public int MaxNotificationsPerCycle { get; set; } = 5;
}

public sealed partial class EmailMonitorHostedService(
    IServiceScopeFactory scopeFactory,
    IOptions<EmailMonitorOptions> options,
    ILogger<EmailMonitorHostedService> logger,
    IRuntimeStateObserver stateObserver) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        stateObserver.SetWorker("EmailMonitor", "starting");
        if (!options.Value.Enabled)
        {
            stateObserver.SetWorker("EmailMonitor", "disabled");
            return;
        }

        stateObserver.SetWorker("EmailMonitor", "running");
        try
        {
            // Give the host a brief moment to complete startup before first mailbox poll.
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await using var scope = scopeFactory.CreateAsyncScope();
                    var processed = await scope.ServiceProvider
                        .GetRequiredService<EmailMonitorService>()
                        .RunDueMonitorsAsync(stoppingToken);
                    stateObserver.SetWorker("EmailMonitor", "running");
                    if (processed > 0 && logger.IsEnabled(LogLevel.Information))
                    {
                        LogCycleCompleted(logger, processed);
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception exception)
                {
                    stateObserver.SetWorker("EmailMonitor", "faulted");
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
            stateObserver.SetWorker("EmailMonitor", "stopped");
        }
    }

    [LoggerMessage(EventId = 3501, Level = LogLevel.Information, Message = "Email monitor cycle completed for {UserCount} user(s).")]
    private static partial void LogCycleCompleted(ILogger logger, int userCount);

    [LoggerMessage(EventId = 3502, Level = LogLevel.Error, Message = "Email monitor cycle failed.")]
    private static partial void LogCycleFailed(ILogger logger, Exception exception);
}
