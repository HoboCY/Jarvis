namespace Jarvis.Infrastructure.Email;

public sealed class EmailOptions
{
    public const string SectionName = "Email";

    /// <summary>
    /// Optional public redirect base URL for OAuth callbacks (e.g. https://jarvis.example.com).
    /// When omitted, the current API request's scheme + host is used (e.g. http://127.0.0.1:5004).
    /// </summary>
    public string RedirectBaseUrl { get; set; } = string.Empty;

    public OutlookEmailOptions Outlook { get; set; } = new();

    public GmailEmailOptions Gmail { get; set; } = new();
}

public sealed class OutlookEmailOptions
{
    public bool Enabled { get; set; }

    public string DisplayAddress { get; set; } = string.Empty;

    public string TenantId { get; set; } = "common";

    /// <summary>
    /// App-level Microsoft Entra ID OAuth Client ID (public PKCE client; set once by the app deployment).
    /// </summary>
    public string ClientId { get; set; } = string.Empty;

    public string ClientSecret { get; set; } = string.Empty;

    public string RefreshToken { get; set; } = string.Empty;

    public string AccessToken { get; set; } = string.Empty;

    public string Scopes { get; set; } = "https://graph.microsoft.com/Mail.ReadWrite https://graph.microsoft.com/Calendars.ReadWrite https://graph.microsoft.com/User.Read offline_access openid profile email";

    public string GraphBaseUrl { get; set; } = "https://graph.microsoft.com/v1.0/";

    public string AuthorizeEndpointBaseUrl { get; set; } = "https://login.microsoftonline.com/";

    public string TokenEndpointBaseUrl { get; set; } = "https://login.microsoftonline.com/";

    public bool IsOAuthAppReady => !string.IsNullOrWhiteSpace(ClientId);

    public bool HasStaticCredentials =>
        Enabled && (
            !string.IsNullOrWhiteSpace(AccessToken)
            || (!string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(RefreshToken)));
}

public sealed class GmailEmailOptions
{
    public bool Enabled { get; set; }

    public string DisplayAddress { get; set; } = string.Empty;

    /// <summary>
    /// App-level Google OAuth Client ID (set once by the app deployment).
    /// </summary>
    public string ClientId { get; set; } = string.Empty;

    public string ClientSecret { get; set; } = string.Empty;

    public string RefreshToken { get; set; } = string.Empty;

    public string AccessToken { get; set; } = string.Empty;

    public string Scopes { get; set; } = "https://www.googleapis.com/auth/gmail.modify https://www.googleapis.com/auth/calendar.events email";

    public string ApiBaseUrl { get; set; } = "https://gmail.googleapis.com/gmail/v1/";

    public string CalendarApiBaseUrl { get; set; } = "https://www.googleapis.com/calendar/v3/";

    public string AuthorizeEndpoint { get; set; } = "https://accounts.google.com/o/oauth2/v2/auth";

    public string TokenEndpoint { get; set; } = "https://oauth2.googleapis.com/token";

    public bool IsOAuthAppReady => !string.IsNullOrWhiteSpace(ClientId);

    public bool HasStaticCredentials =>
        Enabled && (
            !string.IsNullOrWhiteSpace(AccessToken)
            || (!string.IsNullOrWhiteSpace(ClientId)
                && !string.IsNullOrWhiteSpace(ClientSecret)
                && !string.IsNullOrWhiteSpace(RefreshToken)));
}
