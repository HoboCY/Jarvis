using System.Text.Json.Serialization;

namespace Jarvis.Contracts;

[JsonConverter(typeof(CamelCaseEnumConverter<EmailProviderValue>))]
public enum EmailProviderValue
{
    Outlook,
    Gmail
}

public sealed record EmailAccountConnectionResponse(
    EmailProviderValue Provider,
    bool Connected,
    bool OAuthReady,
    string? DisplayAddress,
    string? Scopes,
    long? ConnectedAtMs,
    string? Detail);

public sealed record EmailAccountsListResponse(
    IReadOnlyList<EmailAccountConnectionResponse> Accounts);

public sealed record StartEmailOAuthResponse(
    EmailProviderValue Provider,
    string AuthorizationUrl,
    string State,
    long ExpiresAtMs);

public sealed record DisconnectEmailAccountResponse(
    EmailProviderValue Provider,
    bool Disconnected);
