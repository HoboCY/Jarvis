using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Jarvis.Application.Calendar;
using Jarvis.Application.Email;
using Jarvis.Infrastructure.Email;
using Microsoft.Extensions.Options;

namespace Jarvis.Infrastructure.Calendar;

public sealed class GoogleCalendarClient(
    IHttpClientFactory httpClientFactory,
    OAuthAccessTokenCache tokenCache,
    IEmailConnectionStore connectionStore,
    IEmailTokenProtector tokenProtector,
    IOptions<EmailOptions> options) : ICalendarProviderClient
{
    public const string HttpClientName = "jarvis.calendar.google";

    public EmailProviderKind Provider => EmailProviderKind.Gmail;

    public async Task<(IReadOnlyList<CalendarEventItem> Events, string? Warning)> ListEventsAsync(
        Guid userId,
        DateTimeOffset startUtc,
        DateTimeOffset endUtc,
        int maxResults,
        CancellationToken cancellationToken)
    {
        var stored = await connectionStore.GetActiveAsync(userId, EmailProviderKind.Gmail, cancellationToken);
        var settings = options.Value.Gmail;
        if (stored is null && !settings.HasStaticCredentials)
        {
            return ([], null);
        }

        if (stored is not null && !EmailOAuthService.HasCalendarReadScope(EmailProviderKind.Gmail, stored.Scopes))
        {
            return ([], "Google 账号尚未授予日历权限（calendar.events），请在设置页断开并重新连接 Gmail。");
        }

        var accessToken = await TryAcquireTokenAsync(userId, stored, settings, cancellationToken);
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            return ([], "Google 凭据已失效，请重新连接。");
        }

        var baseUri = EnsureTrailingSlash(settings.CalendarApiBaseUrl);
        var timeMin = Uri.EscapeDataString(startUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        var timeMax = Uri.EscapeDataString(endUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        var url = $"calendars/primary/events?timeMin={timeMin}&timeMax={timeMax}&singleEvents=true&orderBy=startTime&maxResults={Math.Clamp(maxResults, 1, 50)}";

        using var client = httpClientFactory.CreateClient(HttpClientName);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUri, url));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        using var response = await client.SendAsync(request, cancellationToken);
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
        {
            return ([], $"Google Calendar 访问被拒绝（HTTP {(int)response.StatusCode}），请在设置页重新连接 Gmail 以授予日历权限。");
        }

        if (!response.IsSuccessStatusCode)
        {
            return ([], $"Google Calendar returned HTTP {(int)response.StatusCode}.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        if (!doc.RootElement.TryGetProperty("items", out var itemsEl) || itemsEl.ValueKind != JsonValueKind.Array)
        {
            return ([], null);
        }

        var events = new List<CalendarEventItem>();
        foreach (var item in itemsEl.EnumerateArray())
        {
            var id = item.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? string.Empty : string.Empty;
            var summary = item.TryGetProperty("summary", out var sumEl) ? sumEl.GetString() ?? "(无标题)" : "(无标题)";
            var (start, isAllDayStart) = ParseGoogleDateTime(item, "start");
            var (end, _) = ParseGoogleDateTime(item, "end");
            var location = item.TryGetProperty("location", out var locEl) ? locEl.GetString() : null;
            var organizer = item.TryGetProperty("organizer", out var orgEl) && orgEl.TryGetProperty("email", out var orgEmail)
                ? orgEmail.GetString()
                : null;
            var htmlLink = item.TryGetProperty("htmlLink", out var linkEl) ? linkEl.GetString() : null;
            var description = item.TryGetProperty("description", out var descEl) ? descEl.GetString() : null;

            if (!string.IsNullOrWhiteSpace(id) && start is not null && end is not null)
            {
                events.Add(new CalendarEventItem(
                    EmailProviderKind.Gmail,
                    id,
                    summary,
                    start.Value,
                    end.Value,
                    isAllDayStart,
                    string.IsNullOrWhiteSpace(location) ? null : location,
                    string.IsNullOrWhiteSpace(organizer) ? null : organizer,
                    htmlLink,
                    string.IsNullOrWhiteSpace(description) ? null : description));
            }
        }

        return (events, null);
    }

    public async Task<CalendarCreateResult> CreateEventAsync(
        Guid userId,
        CreateCalendarEventRequest request,
        CancellationToken cancellationToken)
    {
        var stored = await connectionStore.GetActiveAsync(userId, EmailProviderKind.Gmail, cancellationToken);
        var settings = options.Value.Gmail;
        if (stored is null && !settings.HasStaticCredentials)
        {
            return new CalendarCreateResult(false, null, null, string.Empty, "Google account is not connected.");
        }

        if (stored is not null && !EmailOAuthService.HasCalendarWriteScope(EmailProviderKind.Gmail, stored.Scopes))
        {
            return new CalendarCreateResult(
                false,
                null,
                null,
                string.Empty,
                "Google 账号尚未授予 calendar.events 权限，请在设置页断开并重新连接 Gmail。");
        }

        var accessToken = await TryAcquireTokenAsync(userId, stored, settings, cancellationToken);
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            return new CalendarCreateResult(false, null, null, string.Empty, "Google 凭据已失效。");
        }

        var baseUri = EnsureTrailingSlash(settings.CalendarApiBaseUrl);
        using var client = httpClientFactory.CreateClient(HttpClientName);
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, new Uri(baseUri, "calendars/primary/events"));
        httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        var body = new
        {
            summary = request.Title,
            location = request.Location,
            description = request.Description,
            start = new { dateTime = request.StartUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) },
            end = new { dateTime = request.EndUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) },
            attendees = request.Attendees?.Select(email => new { email }).ToArray()
        };

        httpRequest.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var response = await client.SendAsync(httpRequest, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return new CalendarCreateResult(
                false,
                null,
                null,
                string.Empty,
                response.StatusCode == HttpStatusCode.Forbidden
                    ? "Google Calendar 拒绝创建日程（HTTP 403），请重新授权 calendar.events。"
                    : $"Google Calendar create event returned HTTP {(int)response.StatusCode}.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var id = doc.RootElement.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
        var htmlLink = doc.RootElement.TryGetProperty("htmlLink", out var linkEl) ? linkEl.GetString() : null;

        return new CalendarCreateResult(
            true,
            id,
            htmlLink,
            $"[gmail] 已创建 Google 日历事件「{request.Title}」。");
    }

    private async Task<string?> TryAcquireTokenAsync(
        Guid userId,
        StoredEmailConnection? stored,
        GmailEmailOptions settings,
        CancellationToken cancellationToken)
    {
        string? staticAccessToken = null;
        string? refreshToken = null;
        string cacheKey;

        if (stored is not null)
        {
            if (!tokenProtector.TryUnprotect(stored.ProtectedRefreshToken, out var unprotected))
            {
                return null;
            }

            refreshToken = unprotected;
            cacheKey = EmailOAuthService.CacheKey(userId, EmailProviderKind.Gmail);
        }
        else if (settings.HasStaticCredentials)
        {
            staticAccessToken = settings.AccessToken;
            refreshToken = settings.RefreshToken;
            cacheKey = $"gmail:{settings.ClientId}";
        }
        else
        {
            return null;
        }

        var form = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["client_id"] = settings.ClientId,
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken
        };
        if (!string.IsNullOrWhiteSpace(settings.ClientSecret))
        {
            form["client_secret"] = settings.ClientSecret;
        }

        return await tokenCache.GetOrRefreshAsync(
            cacheKey,
            staticAccessToken,
            new Uri(settings.TokenEndpoint, UriKind.Absolute),
            form,
            cancellationToken);
    }

    private static (DateTimeOffset? Value, bool IsAllDay) ParseGoogleDateTime(JsonElement item, string propertyName)
    {
        if (!item.TryGetProperty(propertyName, out var dtObj))
        {
            return (null, false);
        }

        if (dtObj.TryGetProperty("dateTime", out var dtVal)
            && dtVal.GetString() is { } dtStr
            && DateTimeOffset.TryParse(dtStr, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto))
        {
            return (dto.ToUniversalTime(), false);
        }

        if (dtObj.TryGetProperty("date", out var dateVal)
            && dateVal.GetString() is { } dateStr
            && DateOnly.TryParseExact(dateStr, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dateOnly))
        {
            return (new DateTimeOffset(dateOnly.Year, dateOnly.Month, dateOnly.Day, 0, 0, 0, TimeSpan.Zero), true);
        }

        return (null, false);
    }

    private static Uri EnsureTrailingSlash(string rawUrl)
    {
        var normalized = rawUrl.TrimEnd('/') + "/";
        return new Uri(normalized, UriKind.Absolute);
    }
}
