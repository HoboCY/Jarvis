using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Jarvis.Infrastructure.Email;

/// <summary>
/// Process-local in-memory OAuth2 access-token cache. Refresh tokens and access tokens
/// stay strictly in memory and are never logged or written to disk.
/// </summary>
public sealed partial class OAuthAccessTokenCache(
    IHttpClientFactory httpClientFactory,
    TimeProvider timeProvider,
    ILogger<OAuthAccessTokenCache>? logger = null)
{
    public const string HttpClientName = "jarvis.email.oauth";

    private sealed record CachedToken(string AccessToken, DateTimeOffset ExpiresAtUtc);

    private readonly ConcurrentDictionary<string, CachedToken> cache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> locks = new(StringComparer.Ordinal);

    public void SeedToken(string cacheKey, string accessToken, int expiresInSeconds)
    {
        if (string.IsNullOrWhiteSpace(cacheKey) || string.IsNullOrWhiteSpace(accessToken))
        {
            return;
        }

        var safeExpires = expiresInSeconds > 0 ? expiresInSeconds : 300;
        cache[cacheKey] = new CachedToken(accessToken.Trim(), timeProvider.GetUtcNow().AddSeconds(safeExpires));
    }

    public void Evict(string cacheKey)
    {
        if (!string.IsNullOrWhiteSpace(cacheKey))
        {
            cache.TryRemove(cacheKey, out _);
        }
    }

    public async Task<string> GetOrRefreshAsync(
        string cacheKey,
        string? staticAccessToken,
        Uri tokenEndpoint,
        IReadOnlyDictionary<string, string> formFields,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(staticAccessToken))
        {
            return staticAccessToken.Trim();
        }

        var now = timeProvider.GetUtcNow();
        if (cache.TryGetValue(cacheKey, out var existing) && existing.ExpiresAtUtc > now.AddSeconds(60))
        {
            return existing.AccessToken;
        }

        var gate = locks.GetOrAdd(cacheKey, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            now = timeProvider.GetUtcNow();
            if (cache.TryGetValue(cacheKey, out existing) && existing.ExpiresAtUtc > now.AddSeconds(60))
            {
                return existing.AccessToken;
            }

            using var client = httpClientFactory.CreateClient(HttpClientName);
            using var content = new FormUrlEncodedContent(formFields);
            using var response = await client.PostAsync(tokenEndpoint, content, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                if (logger?.IsEnabled(LogLevel.Warning) == true)
                {
                    LogTokenRefreshFailed(logger, (int)response.StatusCode, tokenEndpoint.Host);
                }

                throw new InvalidOperationException($"OAuth token refresh failed with HTTP {(int)response.StatusCode}.");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var root = document.RootElement;
            var accessToken = root.TryGetProperty("access_token", out var tokenElement)
                ? tokenElement.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(accessToken))
            {
                throw new InvalidOperationException("OAuth token endpoint did not return an access_token.");
            }

            var expiresInSeconds = root.TryGetProperty("expires_in", out var expiresElement)
                && expiresElement.TryGetInt32(out var parsedSeconds)
                && parsedSeconds > 0
                ? parsedSeconds
                : 300;
            var refreshed = new CachedToken(accessToken, now.AddSeconds(expiresInSeconds));
            cache[cacheKey] = refreshed;
            return refreshed.AccessToken;
        }
        finally
        {
            gate.Release();
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "OAuth token refresh failed with HTTP {StatusCode} from {Host}.")]
    private static partial void LogTokenRefreshFailed(ILogger logger, int statusCode, string host);
}
