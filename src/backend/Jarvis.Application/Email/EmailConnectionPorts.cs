using Jarvis.Contracts;

namespace Jarvis.Application.Email;

public interface IEmailTokenProtector
{
    string Protect(string plaintext);

    string Unprotect(string ciphertext);

    bool TryUnprotect(string ciphertext, out string plaintext);
}

public sealed record StoredEmailConnection(
    Guid Id,
    Guid UserId,
    EmailProviderKind Provider,
    string DisplayAddress,
    string ProtectedRefreshToken,
    string Scopes,
    long ConnectedAtMs);

public interface IEmailConnectionStore
{
    Task<StoredEmailConnection?> GetActiveAsync(
        Guid userId,
        EmailProviderKind provider,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<StoredEmailConnection>> ListActiveAsync(
        Guid userId,
        CancellationToken cancellationToken);

    Task<StoredEmailConnection> UpsertAsync(
        Guid userId,
        EmailProviderKind provider,
        string displayAddress,
        string protectedRefreshToken,
        string scopes,
        CancellationToken cancellationToken);

    Task<bool> DisconnectAsync(
        Guid userId,
        EmailProviderKind provider,
        CancellationToken cancellationToken);
}

public sealed record StartEmailOAuthOperation(
    bool Succeeded,
    StartEmailOAuthResponse? Value = null,
    string? Error = null,
    int StatusCode = 200);

public sealed record CompleteEmailOAuthResult(
    bool Succeeded,
    EmailProviderKind Provider,
    string? DisplayAddress = null,
    string? Error = null,
    Guid? UserId = null);

public interface IEmailOAuthService
{
    Task<EmailAccountsListResponse> ListAccountsAsync(
        Guid userId,
        CancellationToken cancellationToken);

    Task<StartEmailOAuthOperation> StartOAuthAsync(
        Guid userId,
        EmailProviderKind provider,
        Uri callbackBaseUri,
        CancellationToken cancellationToken);

    Task<CompleteEmailOAuthResult> CompleteCallbackAsync(
        EmailProviderKind provider,
        string? code,
        string? state,
        string? providerError,
        CancellationToken cancellationToken);

    Task<DisconnectEmailAccountResponse> DisconnectAsync(
        Guid userId,
        EmailProviderKind provider,
        CancellationToken cancellationToken);
}
