using Jarvis.Application.Knowledge;
using Jarvis.Infrastructure.Observability;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Jarvis.Infrastructure.Knowledge;

public sealed partial class KnowledgeSyncHostedService(
    IServiceScopeFactory scopeFactory,
    IOptions<KnowledgeOptions> options,
    TimeProvider timeProvider,
    ILogger<KnowledgeSyncHostedService> logger,
    IRuntimeStateObserver stateObserver) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        stateObserver.SetWorker("KnowledgeSync", "starting");
        if (!options.Value.SyncWorkerEnabled)
        {
            stateObserver.SetWorker("KnowledgeSync", "disabled");
            return;
        }

        stateObserver.SetWorker("KnowledgeSync", "running");
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await using var scope = scopeFactory.CreateAsyncScope();
                    var store = scope.ServiceProvider.GetRequiredService<IKnowledgeStore>();
                    var service = scope.ServiceProvider.GetRequiredService<KnowledgeService>();

                    var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
                    var dueSources = await store.ListDueFolderSourcesAsync(nowMs, stoppingToken);
                    foreach (var source in dueSources)
                    {
                        await service.SyncFolderSourceAsync(source.UserId, source.Id, stoppingToken);
                    }

                    stateObserver.SetWorker("KnowledgeSync", "running");
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    stateObserver.SetWorker("KnowledgeSync", "faulted");
                    LogCycleFailed(logger, ex);
                }

                await Task.Delay(
                    Math.Clamp(options.Value.SyncWorkerPollingIntervalMs, 1_000, 3_600_000),
                    stoppingToken);
            }
        }
        finally
        {
            stateObserver.SetWorker("KnowledgeSync", "stopped");
        }
    }

    [LoggerMessage(EventId = 3602, Level = LogLevel.Error, Message = "Knowledge folder sync cycle failed.")]
    private static partial void LogCycleFailed(ILogger logger, Exception exception);
}
