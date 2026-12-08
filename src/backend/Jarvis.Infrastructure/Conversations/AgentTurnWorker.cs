using Jarvis.Application.Conversations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Jarvis.Infrastructure.Conversations;

public sealed class AgentTurnWorkerOptions
{
    public const string SectionName = "AgentTurnWorker";

    public int PollIntervalMs { get; set; } = 15_000;
}

public sealed partial class AgentTurnWorker(
    IServiceScopeFactory scopes,
    ILogger<AgentTurnWorker> logger,
    IOptions<AgentTurnWorkerOptions> options) : BackgroundService
{
    private readonly SemaphoreSlim wake = new(0);

    internal void Notify() => wake.Release();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var pollInterval = TimeSpan.FromMilliseconds(Math.Clamp(options.Value.PollIntervalMs, 10, 60_000));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var turns = scope.ServiceProvider.GetRequiredService<AgentTurns>();
                if (await turns.RunNextAsync(scope.ServiceProvider.GetRequiredService<TextAgentService>(), stoppingToken))
                    continue;
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                LogFailure(logger, ex.GetType().Name);
            }
            // Also find work committed by another process or immediately before a restart.
            await wake.WaitAsync(pollInterval, stoppingToken);
        }
    }

    public override void Dispose()
    {
        base.Dispose();
        wake.Dispose();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Agent turn worker interrupted ({ExceptionType}).")]
    private static partial void LogFailure(ILogger logger, string exceptionType);
}
