using System.Text;

namespace Jarvis.Application.Conversations;

/// <summary>
/// Shows the user a reply while its turn is still running. Fragments are a preview: they are never stored, and the
/// saved reply announced by <c>message.assistant.created</c> replaces whatever was shown.
/// </summary>
public interface IReplyFragmentPublisher
{
    // shortcut: fragments carry no position, so a client that reconnects mid-turn shows a gap until the reply is
    // saved; add an offset if the preview ever has to survive a reconnect.
    Task PublishAsync(Guid userId, Guid conversationId, Guid messageId, bool voiceTurn, string text, CancellationToken cancellationToken);
}

/// <summary>
/// Turns the model's text deltas into what the user may see: nothing before the first visible character and, for a
/// voice turn, nothing of the label line that <see cref="TextAgentService"/> removes from the saved reply.
/// </summary>
public sealed class ReplyFragments(bool voice)
{
    public const string SpokenPrefix = "SPOKEN:";

    public static IReadOnlyDictionary<string, VoiceReplyKind> VoiceLabels { get; } = new Dictionary<string, VoiceReplyKind>(StringComparer.Ordinal)
    {
        ["TASK_RESULT"] = VoiceReplyKind.TaskResult,
        ["DIALOGUE"] = VoiceReplyKind.Dialogue,
        ["NEEDS_INPUT"] = VoiceReplyKind.NeedsInput,
        ["INCOMPLETE"] = VoiceReplyKind.Incomplete
    };

    // Null once the start of the reply is settled and deltas pass through unchanged.
    private StringBuilder? held = new();
    private bool labelPending = voice;
    private bool spokenPending;

    /// <summary>Returns the text that may be shown now; empty while the start of the reply is still undecided.</summary>
    public string Next(string delta)
    {
        if (held is null) return delta;
        var text = held.Append(delta).ToString().TrimStart();
        if (labelPending)
        {
            var newline = text.IndexOf('\n');
            var line = (newline < 0 ? text : text[..newline]).TrimEnd('\r');
            // An unfinished first line that can still become a label stays hidden.
            if (newline < 0 && VoiceLabels.Keys.Any(label => label.StartsWith(line, StringComparison.Ordinal))) return "";
            labelPending = false;
            if (newline >= 0 && VoiceLabels.ContainsKey(line))
            {
                text = text[(newline + 1)..].TrimStart();
                held.Clear().Append(text);
                spokenPending = true;
            }
        }
        if (spokenPending)
        {
            if (text.Length == 0) return "";
            var newline = text.IndexOf('\n');
            var line = (newline < 0 ? text : text[..newline]).TrimEnd('\r');
            if (newline < 0)
            {
                if (SpokenPrefix.StartsWith(line, StringComparison.Ordinal)
                    || line.StartsWith(SpokenPrefix, StringComparison.Ordinal))
                    return "";
                spokenPending = false;
            }
            else
            {
                spokenPending = false;
                if (line.StartsWith(SpokenPrefix, StringComparison.Ordinal))
                {
                    text = text[(newline + 1)..].TrimStart();
                    held.Clear().Append(text);
                }
            }
        }
        if (text.Length == 0) return "";
        held = null;
        return text;
    }
}
