using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Jarvis.Application.Email;
using Jarvis.Contracts;
using Microsoft.Extensions.Options;

namespace Jarvis.Infrastructure.Email;

public sealed class EmailOAuthStateStore
{
    public sealed record PendingOAuthState(
        Guid UserId,
        EmailProviderKind Provider,
        string CodeVerifier,
        Uri RedirectUri,
        long ExpiresAtMs);

    private readonly ConcurrentDictionary<string, PendingOAuthState> pending = new(StringComparer.Ordinal);

    public string Create(
        Guid userId,
        EmailProviderKind provider,
        string codeVerifier,
        Uri redirectUri,
        long nowMs,
        long lifetimeMs = 10 * 60 * 1000)
    {
        PruneExpired(nowMs);
        var state = Base64Url(RandomNumberGenerator.GetBytes(24));
        pending[state] = new PendingOAuthState(userId, provider, codeVerifier, redirectUri, checked(nowMs + lifetimeMs));
        return state;
    }

    public PendingOAuthState? Consume(string state, EmailProviderKind expectedProvider, long nowMs)
    {
        if (string.IsNullOrWhiteSpace(state) || !pending.TryRemove(state.Trim(), out var entry))
        {
            return null;
        }

        if (entry.Provider != expectedProvider || entry.ExpiresAtMs <= nowMs)
        {
            return null;
        }

        return entry;
    }

    private void PruneExpired(long nowMs)
    {
        foreach (var pair in pending)
        {
            if (pair.Value.ExpiresAtMs <= nowMs)
            {
                pending.TryRemove(pair.Key, out _);
            }
        }
    }

    internal static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes)
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
}

public sealed class EmailOAuthService(
    IEmailConnectionStore connectionStore,
    IEmailTokenProtector tokenProtector,
    OAuthAccessTokenCache tokenCache,
    EmailOAuthStateStore stateStore,
    IHttpClientFactory httpClientFactory,
    IOptions<EmailOptions> options,
    TimeProvider timeProvider) : IEmailOAuthService
{
    public async Task<EmailAccountsListResponse> ListAccountsAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        var active = await connectionStore.ListActiveAsync(userId, cancellationToken);
        var byProvider = active.ToDictionary(item => item.Provider);
        var settings = options.Value;

        var accounts = new List<EmailAccountConnectionResponse>
        {
            BuildAccountResponse(
                EmailProviderKind.Outlook,
                EmailProviderValue.Outlook,
                byProvider.GetValueOrDefault(EmailProviderKind.Outlook),
                tokenProtector,
                settings.Outlook.IsOAuthAppReady,
                settings.Outlook.HasStaticCredentials,
                settings.Outlook.DisplayAddress),
            BuildAccountResponse(
                EmailProviderKind.Gmail,
                EmailProviderValue.Gmail,
                byProvider.GetValueOrDefault(EmailProviderKind.Gmail),
                tokenProtector,
                settings.Gmail.IsOAuthAppReady,
                settings.Gmail.HasStaticCredentials,
                settings.Gmail.DisplayAddress)
        };

        return new EmailAccountsListResponse(accounts);
    }

    public Task<StartEmailOAuthOperation> StartOAuthAsync(
        Guid userId,
        EmailProviderKind provider,
        Uri callbackBaseUri,
        CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var baseUri = !string.IsNullOrWhiteSpace(settings.RedirectBaseUrl)
            ? EnsureTrailingSlash(settings.RedirectBaseUrl)
            : EnsureTrailingSlash(callbackBaseUri.GetLeftPart(UriPartial.Authority));
        var providerSlug = provider.ToString().ToLowerInvariant();
        var redirectUri = new Uri(baseUri, $"api/v1/email/oauth/{providerSlug}/callback");

        var codeVerifier = EmailOAuthStateStore.Base64Url(RandomNumberGenerator.GetBytes(32));
        var codeChallenge = EmailOAuthStateStore.Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier)));
        var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();

        if (provider == EmailProviderKind.Outlook)
        {
            if (!settings.Outlook.IsOAuthAppReady)
            {
                return Task.FromResult(new StartEmailOAuthOperation(
                    Succeeded: false,
                    Error: "应用级 Outlook OAuth ClientId 尚未配置（后端配置 Email:Outlook:ClientId 后即可一键登录授权）。",
                    StatusCode: 503));
            }

            var state = stateStore.Create(userId, provider, codeVerifier, redirectUri, nowMs);
            var tenant = string.IsNullOrWhiteSpace(settings.Outlook.TenantId) ? "common" : settings.Outlook.TenantId.Trim();
            var authorizeEndpoint = new Uri(
                EnsureTrailingSlash(settings.Outlook.AuthorizeEndpointBaseUrl),
                $"{Uri.EscapeDataString(tenant)}/oauth2/v2.0/authorize");
            var query = BuildQuery(new Dictionary<string, string>
            {
                ["client_id"] = settings.Outlook.ClientId.Trim(),
                ["response_type"] = "code",
                ["redirect_uri"] = redirectUri.AbsoluteUri,
                ["response_mode"] = "query",
                ["scope"] = settings.Outlook.Scopes.Trim(),
                ["state"] = state,
                ["code_challenge"] = codeChallenge,
                ["code_challenge_method"] = "S256",
                ["prompt"] = "select_account"
            });

            return Task.FromResult(new StartEmailOAuthOperation(
                Succeeded: true,
                Value: new StartEmailOAuthResponse(
                    EmailProviderValue.Outlook,
                    $"{authorizeEndpoint.AbsoluteUri}?{query}",
                    state,
                    checked(nowMs + 10 * 60 * 1000))));
        }

        if (!settings.Gmail.IsOAuthAppReady)
        {
            return Task.FromResult(new StartEmailOAuthOperation(
                Succeeded: false,
                Error: "应用级 Gmail OAuth ClientId 尚未配置（后端配置 Email:Gmail:ClientId 与 ClientSecret 后即可一键登录授权）。",
                StatusCode: 503));
        }

        var gmailState = stateStore.Create(userId, provider, codeVerifier, redirectUri, nowMs);
        var gmailQuery = BuildQuery(new Dictionary<string, string>
        {
            ["client_id"] = settings.Gmail.ClientId.Trim(),
            ["response_type"] = "code",
            ["redirect_uri"] = redirectUri.AbsoluteUri,
            ["scope"] = settings.Gmail.Scopes.Trim(),
            ["access_type"] = "offline",
            ["include_granted_scopes"] = "true",
            ["prompt"] = "consent select_account",
            ["state"] = gmailState,
            ["code_challenge"] = codeChallenge,
            ["code_challenge_method"] = "S256"
        });

        return Task.FromResult(new StartEmailOAuthOperation(
            Succeeded: true,
            Value: new StartEmailOAuthResponse(
                EmailProviderValue.Gmail,
                $"{settings.Gmail.AuthorizeEndpoint.Trim()}?{gmailQuery}",
                gmailState,
                checked(nowMs + 10 * 60 * 1000))));
    }

    public async Task<CompleteEmailOAuthResult> CompleteCallbackAsync(
        EmailProviderKind provider,
        string? code,
        string? state,
        string? providerError,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(providerError))
        {
            return new CompleteEmailOAuthResult(false, provider, Error: "授权已被取消或被邮箱服务商拒绝。");
        }

        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(state))
        {
            return new CompleteEmailOAuthResult(false, provider, Error: "回调参数缺少授权码或状态标识。");
        }

        var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        var pending = stateStore.Consume(state, provider, nowMs);
        if (pending is null)
        {
            return new CompleteEmailOAuthResult(false, provider, Error: "授权会话已过期或无效，请返回 Jarvis 重新发起连接。");
        }

        try
        {
            var tokenResult = await ExchangeCodeAsync(provider, code.Trim(), pending, cancellationToken);
            if (string.IsNullOrWhiteSpace(tokenResult.RefreshToken))
            {
                return new CompleteEmailOAuthResult(
                    false,
                    provider,
                    Error: "邮箱服务商未返回 refresh_token，请确认已勾选离线访问权限后重试。");
            }

            if (!HasRequiredMailReadScope(provider, tokenResult.Scope))
            {
                var scopeHint = provider == EmailProviderKind.Gmail
                    ? "查看您的电子邮件及设置（gmail.readonly）"
                    : "读取邮件（Mail.Read）";
                return new CompleteEmailOAuthResult(
                    false,
                    provider,
                    Error: $"本次授权未包含邮件读取权限（{scopeHint}），请返回 Jarvis 重新点击连接并允许该权限。");
            }

            var displayAddress = await FetchDisplayAddressAsync(provider, tokenResult.AccessToken, cancellationToken);
            var protectedRefreshToken = tokenProtector.Protect(tokenResult.RefreshToken);
            await connectionStore.UpsertAsync(
                pending.UserId,
                provider,
                displayAddress,
                protectedRefreshToken,
                tokenResult.Scope,
                cancellationToken);

            tokenCache.SeedToken(
                CacheKey(pending.UserId, provider),
                tokenResult.AccessToken,
                tokenResult.ExpiresInSeconds);

            return new CompleteEmailOAuthResult(true, provider, DisplayAddress: displayAddress, UserId: pending.UserId);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return new CompleteEmailOAuthResult(
                false,
                provider,
                Error: "换取访问令牌或读取邮箱信息失败，请检查应用 OAuth 配置和网络后重试。");
        }
    }

    public async Task<DisconnectEmailAccountResponse> DisconnectAsync(
        Guid userId,
        EmailProviderKind provider,
        CancellationToken cancellationToken)
    {
        var disconnected = await connectionStore.DisconnectAsync(userId, provider, cancellationToken);
        tokenCache.Evict(CacheKey(userId, provider));
        return new DisconnectEmailAccountResponse(
            provider == EmailProviderKind.Outlook ? EmailProviderValue.Outlook : EmailProviderValue.Gmail,
            disconnected);
    }

    internal static string CacheKey(Guid userId, EmailProviderKind provider) =>
        $"email:{provider.ToString().ToLowerInvariant()}:{userId:D}";

    internal static bool HasRequiredMailReadScope(EmailProviderKind provider, string? scopeValue)
    {
        if (string.IsNullOrWhiteSpace(scopeValue))
        {
            return true;
        }

        var granted = scopeValue
            .Split([' ', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (granted.Length == 0)
        {
            return true;
        }

        if (provider == EmailProviderKind.Gmail)
        {
            return granted.Any(scope =>
                string.Equals(scope, "https://www.googleapis.com/auth/gmail.readonly", StringComparison.OrdinalIgnoreCase)
                || string.Equals(scope, "https://www.googleapis.com/auth/gmail.modify", StringComparison.OrdinalIgnoreCase)
                || string.Equals(scope, "https://mail.google.com/", StringComparison.OrdinalIgnoreCase));
        }

        return granted.Any(scope =>
            string.Equals(scope, "Mail.Read", StringComparison.OrdinalIgnoreCase)
            || string.Equals(scope, "https://graph.microsoft.com/Mail.Read", StringComparison.OrdinalIgnoreCase)
            || string.Equals(scope, "Mail.ReadWrite", StringComparison.OrdinalIgnoreCase)
            || string.Equals(scope, "https://graph.microsoft.com/Mail.ReadWrite", StringComparison.OrdinalIgnoreCase));
    }

    internal static bool HasMailWriteScope(EmailProviderKind provider, string? scopeValue)
    {
        if (string.IsNullOrWhiteSpace(scopeValue))
        {
            return true;
        }

        var granted = scopeValue
            .Split([' ', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (granted.Length == 0)
        {
            return true;
        }

        if (provider == EmailProviderKind.Gmail)
        {
            return granted.Any(scope =>
                string.Equals(scope, "https://www.googleapis.com/auth/gmail.modify", StringComparison.OrdinalIgnoreCase)
                || string.Equals(scope, "https://mail.google.com/", StringComparison.OrdinalIgnoreCase));
        }

        return granted.Any(scope =>
            string.Equals(scope, "Mail.ReadWrite", StringComparison.OrdinalIgnoreCase)
            || string.Equals(scope, "https://graph.microsoft.com/Mail.ReadWrite", StringComparison.OrdinalIgnoreCase));
    }

    internal static bool HasCalendarReadScope(EmailProviderKind provider, string? scopeValue)
    {
        if (string.IsNullOrWhiteSpace(scopeValue))
        {
            return true;
        }

        var granted = scopeValue
            .Split([' ', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (granted.Length == 0)
        {
            return true;
        }

        if (provider == EmailProviderKind.Gmail)
        {
            return granted.Any(scope =>
                scope.Contains("auth/calendar", StringComparison.OrdinalIgnoreCase));
        }

        return granted.Any(scope =>
            string.Equals(scope, "Calendars.Read", StringComparison.OrdinalIgnoreCase)
            || string.Equals(scope, "Calendars.ReadWrite", StringComparison.OrdinalIgnoreCase)
            || string.Equals(scope, "https://graph.microsoft.com/Calendars.Read", StringComparison.OrdinalIgnoreCase)
            || string.Equals(scope, "https://graph.microsoft.com/Calendars.ReadWrite", StringComparison.OrdinalIgnoreCase));
    }

    internal static bool HasCalendarWriteScope(EmailProviderKind provider, string? scopeValue)
    {
        if (string.IsNullOrWhiteSpace(scopeValue))
        {
            return true;
        }

        var granted = scopeValue
            .Split([' ', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (granted.Length == 0)
        {
            return true;
        }

        if (provider == EmailProviderKind.Gmail)
        {
            return granted.Any(scope =>
                string.Equals(scope, "https://www.googleapis.com/auth/calendar.events", StringComparison.OrdinalIgnoreCase)
                || string.Equals(scope, "https://www.googleapis.com/auth/calendar", StringComparison.OrdinalIgnoreCase));
        }

        return granted.Any(scope =>
            string.Equals(scope, "Calendars.ReadWrite", StringComparison.OrdinalIgnoreCase)
            || string.Equals(scope, "https://graph.microsoft.com/Calendars.ReadWrite", StringComparison.OrdinalIgnoreCase));
    }

    private async Task<TokenExchangeResult> ExchangeCodeAsync(
        EmailProviderKind provider,
        string code,
        EmailOAuthStateStore.PendingOAuthState pending,
        CancellationToken cancellationToken)
    {
        var settings = options.Value;
        Uri tokenEndpoint;
        Dictionary<string, string> form;
        string defaultScopes;

        if (provider == EmailProviderKind.Outlook)
        {
            var tenant = string.IsNullOrWhiteSpace(settings.Outlook.TenantId) ? "common" : settings.Outlook.TenantId.Trim();
            tokenEndpoint = new Uri(
                EnsureTrailingSlash(settings.Outlook.TokenEndpointBaseUrl),
                $"{Uri.EscapeDataString(tenant)}/oauth2/v2.0/token");
            defaultScopes = settings.Outlook.Scopes.Trim();
            form = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["client_id"] = settings.Outlook.ClientId.Trim(),
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = pending.RedirectUri.AbsoluteUri,
                ["code_verifier"] = pending.CodeVerifier,
                ["scope"] = defaultScopes
            };
            if (!string.IsNullOrWhiteSpace(settings.Outlook.ClientSecret))
            {
                form["client_secret"] = settings.Outlook.ClientSecret.Trim();
            }
        }
        else
        {
            tokenEndpoint = new Uri(settings.Gmail.TokenEndpoint.Trim(), UriKind.Absolute);
            defaultScopes = settings.Gmail.Scopes.Trim();
            form = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["client_id"] = settings.Gmail.ClientId.Trim(),
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = pending.RedirectUri.AbsoluteUri,
                ["code_verifier"] = pending.CodeVerifier
            };
            if (!string.IsNullOrWhiteSpace(settings.Gmail.ClientSecret))
            {
                form["client_secret"] = settings.Gmail.ClientSecret.Trim();
            }
        }

        using var client = httpClientFactory.CreateClient(OAuthAccessTokenCache.HttpClientName);
        using var content = new FormUrlEncodedContent(form);
        using var response = await client.PostAsync(tokenEndpoint, content, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"OAuth code exchange failed with HTTP {(int)response.StatusCode}.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var root = document.RootElement;
        var accessToken = GetString(root, "access_token");
        var refreshToken = GetString(root, "refresh_token");
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            throw new InvalidOperationException("OAuth token endpoint returned no access_token.");
        }

        var expiresIn = root.TryGetProperty("expires_in", out var expiresElement)
            && expiresElement.TryGetInt32(out var seconds)
            && seconds > 0
            ? seconds
            : 300;
        var scope = GetString(root, "scope") ?? defaultScopes;
        return new TokenExchangeResult(accessToken, refreshToken ?? string.Empty, expiresIn, scope);
    }

    private async Task<string> FetchDisplayAddressAsync(
        EmailProviderKind provider,
        string accessToken,
        CancellationToken cancellationToken)
    {
        var settings = options.Value;
        if (provider == EmailProviderKind.Outlook)
        {
            var profileUri = new Uri(EnsureTrailingSlash(settings.Outlook.GraphBaseUrl), "me?$select=mail,userPrincipalName");
            using var client = httpClientFactory.CreateClient(OutlookGraphEmailClient.HttpClientName);
            using var request = new HttpRequestMessage(HttpMethod.Get, profileUri);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var response = await client.SendAsync(request, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
                var address = GetString(document.RootElement, "mail")
                    ?? GetString(document.RootElement, "userPrincipalName");
                if (!string.IsNullOrWhiteSpace(address))
                {
                    return address.Trim();
                }
            }

            return "outlook-account";
        }

        var gmailProfileUri = new Uri(EnsureTrailingSlash(settings.Gmail.ApiBaseUrl), "users/me/profile");
        using var gmailClient = httpClientFactory.CreateClient(GmailApiEmailClient.HttpClientName);
        using var gmailRequest = new HttpRequestMessage(HttpMethod.Get, gmailProfileUri);
        gmailRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var gmailResponse = await gmailClient.SendAsync(gmailRequest, cancellationToken);
        if (gmailResponse.IsSuccessStatusCode)
        {
            await using var stream = await gmailResponse.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var address = GetString(document.RootElement, "emailAddress");
            if (!string.IsNullOrWhiteSpace(address))
            {
                return address.Trim();
            }
        }

        return "gmail-account";
    }

    private static EmailAccountConnectionResponse BuildAccountResponse(
        EmailProviderKind kind,
        EmailProviderValue value,
        StoredEmailConnection? stored,
        IEmailTokenProtector tokenProtector,
        bool oauthReady,
        bool hasStaticCredentials,
        string staticDisplayAddress)
    {
        if (stored is not null)
        {
            if (!tokenProtector.TryUnprotect(stored.ProtectedRefreshToken, out _))
            {
                return new EmailAccountConnectionResponse(
                    Provider: value,
                    Connected: false,
                    OAuthReady: oauthReady,
                    DisplayAddress: stored.DisplayAddress,
                    Scopes: stored.Scopes,
                    ConnectedAtMs: stored.ConnectedAtMs,
                    Detail: "已保存的 OAuth 凭据无法解密（可能因运行环境或密钥变更），请重新点击连接完成授权。");
            }

            var hasWriteScope = HasMailWriteScope(kind, stored.Scopes);
            return new EmailAccountConnectionResponse(
                Provider: value,
                Connected: true,
                OAuthReady: oauthReady,
                DisplayAddress: stored.DisplayAddress,
                Scopes: stored.Scopes,
                ConnectedAtMs: stored.ConnectedAtMs,
                Detail: hasWriteScope
                    ? "已通过 OAuth 接入（支持邮件整理与自动标已读）。"
                    : "已通过 OAuth 接入（当前仅只读权限；如需自动标已读，请先断开并重新连接授权）。");
        }

        if (hasStaticCredentials)
        {
            return new EmailAccountConnectionResponse(
                Provider: value,
                Connected: true,
                OAuthReady: oauthReady,
                DisplayAddress: string.IsNullOrWhiteSpace(staticDisplayAddress) ? $"{kind.ToString().ToLowerInvariant()}-configured" : staticDisplayAddress.Trim(),
                Scopes: null,
                ConnectedAtMs: null,
                Detail: "已通过后端凭据接入。");
        }

        return new EmailAccountConnectionResponse(
            Provider: value,
            Connected: false,
            OAuthReady: oauthReady,
            DisplayAddress: null,
            Scopes: null,
            ConnectedAtMs: null,
            Detail: oauthReady
                ? "点击“连接”即可在浏览器登录并接入你的邮箱。"
                : $"需先在后端应用配置一次 Email:{kind}:ClientId，之后所有桌面/手机端可直接一键连接。");
    }

    private static string BuildQuery(Dictionary<string, string> parameters) =>
        string.Join("&", parameters.Select(pair =>
            $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(pair.Value)}"));

    private static Uri EnsureTrailingSlash(string value)
    {
        var normalized = value.EndsWith('/') ? value : $"{value}/";
        return new Uri(normalized, UriKind.Absolute);
    }

    private static string? GetString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private sealed record TokenExchangeResult(
        string AccessToken,
        string RefreshToken,
        int ExpiresInSeconds,
        string Scope);
}
