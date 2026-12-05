using System.Text.Json;
using Jarvis.Api.Realtime;
using Jarvis.Application.Conversations;
using Jarvis.Contracts;
using Microsoft.AspNetCore.SignalR;

namespace Jarvis.Api.Conversations;

/// <summary>Sends reply fragments straight to the user's connected clients; unlike Outbox events they are not stored.</summary>
public sealed class SignalRReplyFragmentPublisher(IHubContext<ClientHub> clientHub, TimeProvider clock) : IReplyFragmentPublisher
{
    public const string EventType = "message.assistant.delta";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public Task PublishAsync(Guid userId, Guid conversationId, Guid messageId, bool voiceTurn, string text, CancellationToken cancellationToken) =>
        clientHub.Clients.User(userId.ToString("D")).SendAsync(EventType, new OutboxEventEnvelope(
            Guid.CreateVersion7(), clock.GetUtcNow().ToUnixTimeMilliseconds(), EventType,
            JsonSerializer.SerializeToElement(new { conversationId, messageId, voiceTurn, text }, JsonOptions)), cancellationToken);
}
