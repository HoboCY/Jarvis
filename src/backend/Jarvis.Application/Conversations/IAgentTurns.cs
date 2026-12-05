using Jarvis.Contracts;

namespace Jarvis.Application.Conversations;

/// <summary>
/// One lifecycle for every Agent turn: admitted durably, run by the background worker, delivered into the
/// conversation. The entries differ only in how they admit a turn and how they report it.
/// </summary>
public interface IAgentTurns
{
    /// <summary>Voice entry: admits the transcript and returns at once; the reply is read with <see cref="GetAsync"/>.</summary>
    Task<(TextAgentTurnStatus Status, VoiceAgentTurnResponse? Turn)> AcceptVoiceAsync(
        Guid userId, Guid conversationId, Guid sessionId, TextAgentTurnRequest request, CancellationToken cancellationToken);

    Task<VoiceAgentTurnResponse?> GetAsync(Guid userId, Guid conversationId, Guid turnId, CancellationToken cancellationToken);

    /// <summary>
    /// Text entry: admits the message and waits until the turn is delegated or terminal. The turn keeps running if
    /// the caller stops waiting; the same key always returns the same turn.
    /// </summary>
    Task<TextAgentTurnOperation> ExecuteTextAsync(
        Guid userId, Guid conversationId, string idempotencyKey, TextAgentTurnRequest request, CancellationToken cancellationToken);
}
