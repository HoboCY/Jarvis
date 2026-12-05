using Jarvis.Application.Conversations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jarvis.Infrastructure.Conversations;

public sealed partial class VoiceAgentWorker(IServiceScopeFactory scopes, ILogger<VoiceAgentWorker> logger) : BackgroundService
{
    private readonly SemaphoreSlim wake = new(0);

    internal void Notify() => wake.Release();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var turns = scope.ServiceProvider.GetRequiredService<VoiceAgentTurns>();
                if (await turns.RunNextAsync(scope.ServiceProvider.GetRequiredService<TextAgentService>(), stoppingToken))
                    continue;
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                LogFailure(logger, ex.GetType().Name);
            }
            // Also find work committed by another process or immediately before a restart.
            await wake.WaitAsync(TimeSpan.FromSeconds(15), stoppingToken);
        }
    }

    public override void Dispose()
    {
        base.Dispose();
        wake.Dispose();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Voice agent worker interrupted ({ExceptionType}).")]
    private static partial void LogFailure(ILogger logger, string exceptionType);
}
