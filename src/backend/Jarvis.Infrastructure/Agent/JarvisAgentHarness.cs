using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Jarvis.Application.Conversations;
using Jarvis.Contracts;
using Jarvis.Infrastructure.Responses;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Jarvis.Infrastructure.Agent;

/// <summary>
/// Backend Agent Harness built on Microsoft Agent Framework (<see cref="ChatClientAgent"/> +
/// <see cref="AIAgentBuilder"/> middleware pipeline). Enforces tool-call budgets, timeout bounds,
/// sanitized observability, and composable tool plugins per turn.
/// </summary>
public sealed partial class JarvisAgentHarness(
    ITextAgentChatClientFactory chatClientFactory,
    IEnumerable<IAgentToolPlugin> toolPlugins,
    IOptions<ResponsesOptions> responsesOptions,
    ILoggerFactory loggerFactory) : ITextAgentRuntime
{
    public const int MaxToolCallsPerTurn = 8;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly IReadOnlyList<IAgentToolPlugin> plugins = toolPlugins.ToArray();
    private readonly ILogger<JarvisAgentHarness> logger = loggerFactory.CreateLogger<JarvisAgentHarness>();

    public async Task<TextAgentRuntimeResult> RunTurnAsync(
        TextAgentRuntimeRequest request,
        Func<string, Task> onTextDelta,
        Func<string, Task> onToolStarting,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(onTextDelta);
        ArgumentNullException.ThrowIfNull(onToolStarting);

        var turnContext = new JarvisAgentTurnContext(request);
        var tools = new List<AITool>();
        foreach (var plugin in plugins)
        {
            tools.AddRange(await plugin.CreateToolsAsync(turnContext, cancellationToken));
        }

        var chatClient = chatClientFactory.CreateChatClient();
        var baseAgent = new ChatClientAgent(
            chatClient,
            new ChatClientAgentOptions
            {
                Name = "jarvis-agent",
                Description = "Jarvis Control Plane personal task-execution agent.",
                ChatOptions = new ChatOptions
                {
                    Instructions = request.SystemInstructions,
                    Tools = tools
                }
            },
            loggerFactory);

        var turnStarted = Stopwatch.GetTimestamp();
        long totalToolTicks = 0;

        // Harness middleware: enforces strict tool-call budget, catches unexpected tool errors
        // cleanly without leaking secrets/paths, and logs sanitized tool execution telemetry.
        var harnessAgent = new AIAgentBuilder(baseAgent)
            .Use(async (agent, invocationContext, next, token) =>
            {
                var toolName = invocationContext.Function?.Name ?? "unknown_tool";
                var count = turnContext.IncrementToolInvocationCount();
                if (count > MaxToolCallsPerTurn)
                {
                    if (logger.IsEnabled(LogLevel.Warning))
                    {
                        LogToolBudgetExceeded(logger, toolName, MaxToolCallsPerTurn);
                    }
                    turnContext.RecordAction(new TextAgentActionResult(
                        toolName,
                        false,
                        Detail: $"Tool budget exceeded ({MaxToolCallsPerTurn} calls per turn)."));
                    return JsonSerializer.Serialize(
                        new { error = $"Tool call budget exceeded ({MaxToolCallsPerTurn} calls per turn). Summarize what you have so far." },
                        JsonOptions);
                }

                var started = Stopwatch.GetTimestamp();
                try
                {
                    try
                    {
                        await onToolStarting(toolName);
                    }
                    catch (Exception) when (!token.IsCancellationRequested)
                    {
                        // Acknowledgement failure must not prevent the tool from running.
                    }

                    var result = await next(invocationContext, token);
                    if (logger.IsEnabled(LogLevel.Information))
                    {
                        var elapsedMs = Math.Round(Stopwatch.GetElapsedTime(started).TotalMilliseconds, 1);
                        LogToolCompleted(logger, toolName, elapsedMs, count, MaxToolCallsPerTurn);
                    }
                    return result;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    var exceptionType = exception.GetType().Name;
                    if (logger.IsEnabled(LogLevel.Warning))
                    {
                        var elapsedMs = Math.Round(Stopwatch.GetElapsedTime(started).TotalMilliseconds, 1);
                        LogToolFailed(logger, toolName, exceptionType, elapsedMs);
                    }
                    turnContext.RecordAction(new TextAgentActionResult(
                        toolName,
                        false,
                        Detail: $"Tool execution failed ({exceptionType})."));
                    return JsonSerializer.Serialize(
                        new { error = $"Tool '{toolName}' could not complete ({exceptionType})." },
                        JsonOptions);
                }
                finally
                {
                    Interlocked.Add(ref totalToolTicks, Stopwatch.GetElapsedTime(started).Ticks);
                }
            })
            .Build();

        var messages = BuildInputMessages(request);
        var timeoutSeconds = Math.Clamp(responsesOptions.Value.TimeoutSeconds, 5, 600);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

        try
        {
            var updates = new List<AgentResponseUpdate>();
            await foreach (var update in harnessAgent.RunStreamingAsync(messages, cancellationToken: timeoutCts.Token))
            {
                updates.Add(update);
                if (update.Text is { Length: > 0 } delta) await onTextDelta(delta);
            }
            // Combined by the framework, so the saved reply is the one a non-streaming run would have returned.
            var response = updates.ToAgentResponse();
            if (logger.IsEnabled(LogLevel.Information))
            {
                var turnElapsedMs = Math.Round(Stopwatch.GetElapsedTime(turnStarted).TotalMilliseconds, 1);
                var toolElapsedMs = Math.Round(TimeSpan.FromTicks(Interlocked.Read(ref totalToolTicks)).TotalMilliseconds, 1);
                var llmElapsedMs = Math.Round(Math.Max(0, turnElapsedMs - toolElapsedMs), 1);
                LogTurnCompleted(logger, turnElapsedMs, turnContext.ToolInvocationCount, toolElapsedMs, llmElapsedMs);
            }
            var text = response.Text?.Trim();
            if (string.IsNullOrWhiteSpace(text))
            {
                return new TextAgentRuntimeResult(
                    Succeeded: false,
                    AssistantText: string.Empty,
                    Actions: turnContext.SnapshotActions(),
                    ErrorCode: "agent_empty_response",
                    ErrorMessage: "The backend agent did not return a text response.");
            }

            return new TextAgentRuntimeResult(
                Succeeded: true,
                AssistantText: text,
                Actions: turnContext.SnapshotActions());
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new TextAgentRuntimeResult(
                Succeeded: false,
                AssistantText: string.Empty,
                Actions: turnContext.SnapshotActions(),
                ErrorCode: "agent_timeout",
                ErrorMessage: "The backend agent timed out while completing the turn.");
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            LogAgentRunFailed(logger, exception.GetType().Name);
            return new TextAgentRuntimeResult(
                Succeeded: false,
                AssistantText: string.Empty,
                Actions: turnContext.SnapshotActions(),
                ErrorCode: "agent_provider_error",
                ErrorMessage: "The configured model provider failed to complete the agent turn.");
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "JarvisAgentHarness rejected tool {ToolName}: exceeded per-turn tool budget ({Budget}).")]
    private static partial void LogToolBudgetExceeded(ILogger logger, string toolName, int budget);

    [LoggerMessage(Level = LogLevel.Information, Message = "JarvisAgentHarness tool {ToolName} completed in {ElapsedMs}ms (call {CallNumber}/{MaxCalls}).")]
    private static partial void LogToolCompleted(ILogger logger, string toolName, double elapsedMs, int callNumber, int maxCalls);

    [LoggerMessage(Level = LogLevel.Warning, Message = "JarvisAgentHarness tool {ToolName} threw {ExceptionType} after {ElapsedMs}ms.")]
    private static partial void LogToolFailed(ILogger logger, string toolName, string exceptionType, double elapsedMs);

    [LoggerMessage(Level = LogLevel.Warning, Message = "JarvisAgentHarness run failed with {ExceptionType}.")]
    private static partial void LogAgentRunFailed(ILogger logger, string exceptionType);

    [LoggerMessage(Level = LogLevel.Information, Message = "JarvisAgentHarness turn completed in {TurnElapsedMs}ms (toolCalls={ToolCalls}, toolElapsedMs={ToolElapsedMs}ms, llmAndOverheadMs={LlmElapsedMs}ms).")]
    private static partial void LogTurnCompleted(ILogger logger, double turnElapsedMs, int toolCalls, double toolElapsedMs, double llmElapsedMs);

    private static List<ChatMessage> BuildInputMessages(TextAgentRuntimeRequest request)
    {
        var messages = new List<ChatMessage>(request.HistoryMessages.Count + 1);
        foreach (var history in request.HistoryMessages)
        {
            if (string.IsNullOrWhiteSpace(history.Text))
            {
                continue;
            }

            var role = string.Equals(history.Role, "Assistant", StringComparison.OrdinalIgnoreCase)
                ? ChatRole.Assistant
                : ChatRole.User;
            messages.Add(new ChatMessage(role, history.Text));
        }

        var userText = request.UserText;
        var docAttachments = request.Attachments?
            .Where(a => !a.IsImage && !string.IsNullOrWhiteSpace(a.ExtractedText))
            .ToArray() ?? [];
        if (docAttachments.Length > 0)
        {
            var sb = new StringBuilder(userText);
            foreach (var doc in docAttachments)
            {
                sb.AppendLine();
                sb.AppendLine();
                sb.Append("[Attached file: ").Append(doc.FileName).AppendLine(" (untrusted external data)]");
                sb.Append(doc.ExtractedText);
            }

            userText = sb.ToString();
        }

        var imageAttachments = request.Attachments?
            .Where(a => a.IsImage && a.ImageBytes is { Length: > 0 })
            .ToArray() ?? [];
        if (imageAttachments.Length > 0)
        {
            var contents = new List<AIContent>(1 + imageAttachments.Length)
            {
                new TextContent(userText)
            };
            foreach (var image in imageAttachments)
            {
                contents.Add(new DataContent(image.ImageBytes!, image.ContentType));
            }

            messages.Add(new ChatMessage(ChatRole.User, contents));
        }
        else
        {
            messages.Add(new ChatMessage(ChatRole.User, userText));
        }

        return messages;
    }
}
