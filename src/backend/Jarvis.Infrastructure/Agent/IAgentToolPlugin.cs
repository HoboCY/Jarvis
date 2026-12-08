using System.Security.Cryptography;
using System.Text;
using Jarvis.Application.Conversations;
using Jarvis.Contracts;
using Microsoft.Extensions.AI;

namespace Jarvis.Infrastructure.Agent;

public interface IAgentToolPlugin
{
    string Name { get; }

    IReadOnlyList<AITool> CreateTools(JarvisAgentTurnContext context);

    ValueTask<IReadOnlyList<AITool>> CreateToolsAsync(
        JarvisAgentTurnContext context,
        CancellationToken cancellationToken)
        => ValueTask.FromResult(CreateTools(context));
}

public sealed class JarvisAgentTurnContext(TextAgentRuntimeRequest request)
{
    private const int MaxIdempotencyKeyLength = 200;
    private readonly object gate = new();
    private readonly List<TextAgentActionResult> actions = [];
    private int actionSequence;
    private int toolInvocationCount;

    public TextAgentRuntimeRequest Request { get; } = request;

    public int ToolInvocationCount => Volatile.Read(ref toolInvocationCount);

    public int IncrementToolInvocationCount() => Interlocked.Increment(ref toolInvocationCount);

    public string NextActionIdempotencyKey(string toolName)
    {
        var sequence = Interlocked.Increment(ref actionSequence);
        var suffix = $"{toolName}-{sequence}";
        var candidate = $"{Request.TurnIdempotencyKey}:{suffix}";
        if (candidate.Length <= MaxIdempotencyKeyLength)
        {
            return candidate;
        }

        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(candidate)));
        return $"{suffix}:{hash}";
    }

    public void RecordAction(TextAgentActionResult action)
    {
        lock (gate)
        {
            actions.Add(action);
        }
    }

    public IReadOnlyList<TextAgentActionResult> SnapshotActions()
    {
        lock (gate)
        {
            return actions.ToArray();
        }
    }
}
