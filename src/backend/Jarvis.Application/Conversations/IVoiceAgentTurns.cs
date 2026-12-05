using Jarvis.Contracts;

namespace Jarvis.Application.Conversations;

public interface IVoiceAgentTurns
{
    Task<(TextAgentTurnStatus Status, VoiceAgentTurnResponse? Turn)> AcceptAsync(
        Guid userId, Guid conversationId, Guid sessionId, TextAgentTurnRequest request, CancellationToken cancellationToken);

    Task<VoiceAgentTurnResponse?> GetAsync(Guid userId, Guid conversationId, Guid turnId, CancellationToken cancellationToken);
}
