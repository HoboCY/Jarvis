namespace Jarvis.Domain.Email;

public enum EmailProvider
{
    Outlook,
    Gmail
}

public enum EmailConnectionStatus
{
    Connected,
    Revoked
}

public sealed class EmailConnection
{
    private EmailConnection()
    {
    }

    private EmailConnection(
        Guid id,
        Guid userId,
        EmailProvider provider,
        string displayAddress,
        string protectedRefreshToken,
        string scopes,
        long nowMs)
    {
        Id = id;
        UserId = userId;
        Provider = provider;
        DisplayAddress = displayAddress;
        ProtectedRefreshToken = protectedRefreshToken;
        Scopes = scopes;
        Status = EmailConnectionStatus.Connected;
        ConnectedAtMs = nowMs;
        UpdatedAtMs = nowMs;
        Version = 1;
    }

    public Guid Id { get; private set; }

    public Guid UserId { get; private set; }

    public EmailProvider Provider { get; private set; }

    public string DisplayAddress { get; private set; } = string.Empty;

    public string ProtectedRefreshToken { get; private set; } = string.Empty;

    public string Scopes { get; private set; } = string.Empty;

    public EmailConnectionStatus Status { get; private set; }

    public long ConnectedAtMs { get; private set; }

    public long UpdatedAtMs { get; private set; }

    public long Version { get; private set; }

    public static EmailConnection Create(
        Guid id,
        Guid userId,
        EmailProvider provider,
        string displayAddress,
        string protectedRefreshToken,
        string scopes,
        long nowMs)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("Connection id is required.", nameof(id));
        }

        if (userId == Guid.Empty)
        {
            throw new ArgumentException("User id is required.", nameof(userId));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(displayAddress);
        ArgumentException.ThrowIfNullOrWhiteSpace(protectedRefreshToken);

        return new EmailConnection(
            id,
            userId,
            provider,
            displayAddress.Trim(),
            protectedRefreshToken,
            (scopes ?? string.Empty).Trim(),
            nowMs);
    }

    public void Reconnect(
        string displayAddress,
        string protectedRefreshToken,
        string scopes,
        long nowMs)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(displayAddress);
        ArgumentException.ThrowIfNullOrWhiteSpace(protectedRefreshToken);

        DisplayAddress = displayAddress.Trim();
        ProtectedRefreshToken = protectedRefreshToken;
        Scopes = (scopes ?? string.Empty).Trim();
        Status = EmailConnectionStatus.Connected;
        ConnectedAtMs = nowMs;
        UpdatedAtMs = nowMs;
        Version++;
    }

    public void Disconnect(long nowMs)
    {
        ProtectedRefreshToken = string.Empty;
        Status = EmailConnectionStatus.Revoked;
        UpdatedAtMs = nowMs;
        Version++;
    }
}
