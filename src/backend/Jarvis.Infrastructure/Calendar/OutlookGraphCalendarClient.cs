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

public sealed class OutlookGraphCalendarClient(
    IHttpClientFactory httpClientFactory,
    OAuthAccessTokenCache tokenCache,
    IEmailConnectionStore connectionStore,
    IEmailTokenProtector tokenProtector,
    IOptions<EmailOptions> options) : ICalendarProviderClient
{
    public const string HttpClientName = "jarvis.calendar.outlook";

    public EmailProviderKind Provider => EmailProviderKind.Outlook;

    public async Task<(IReadOnlyList<CalendarEventItem> Events, string? Warning)> ListEventsAsync(
        Guid userId,
        DateTimeOffset startUtc,
        DateTimeOffset endUtc,
        int maxResults,
        CancellationToken cancellationToken)
    {
        var stored = await connectionStore.GetActiveAsync(userId, EmailProviderKind.Outlook, cancellationToken);
        var settings = options.Value.Outlook;
        if (stored is null && !settings.HasStaticCredentials)
        {
            return ([], null);
        }

        if (stored is not null && !EmailOAuthService.HasCalendarReadScope(EmailProviderKind.Outlook, stored.Scopes))
        {
            return ([], "Outlook 尚未授予日历权限（Calendars.ReadWrite），请在设置页断开并重新连接 Outlook。");
        }

        var accessToken = await TryAcquireTokenAsync(userId, stored, settings, cancellationToken);
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            return ([], "Outlook 凭据已失效，请重新连接。");
        }

        var baseUri = EnsureTrailingSlash(settings.GraphBaseUrl);
        var startStr = Uri.EscapeDataString(startUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        var endStr = Uri.EscapeDataString(endUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        var url = $"me/calendarView?startDateTime={startStr}&endDateTime={endStr}&$orderby=start/dateTime&$top={Math.Clamp(maxResults, 1, 50)}&$select=id,subject,start,end,location,isAllDay,organizer,webLink,bodyPreview";

        using var client = httpClientFactory.CreateClient(HttpClientName);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUri, url));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.TryAddWithoutValidation("Prefer", "outlook.timezone=\"UTC\"");

        using var response = await client.SendAsync(request, cancellationToken);
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
        {
            return ([], $"Outlook 日历访问被拒绝（HTTP {(int)response.StatusCode}），请在设置页重新连接 Outlook 以授予日历权限。");
        }

        if (!response.IsSuccessStatusCode)
        {
            return ([], $"Outlook calendar returned HTTP {(int)response.StatusCode}.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        if (!doc.RootElement.TryGetProperty("value", out var valueEl) || valueEl.ValueKind != JsonValueKind.Array)
        {
            return ([], null);
        }

        var events = new List<CalendarEventItem>();
        foreach (var item in valueEl.EnumerateArray())
        {
            var id = item.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? string.Empty : string.Empty;
            var subject = item.TryGetProperty("subject", out var subEl) ? subEl.GetString() ?? "(无标题)" : "(无标题)";
            var isAllDay = item.TryGetProperty("isAllDay", out var allDayEl) && allDayEl.ValueKind == JsonValueKind.True;
            var start = ParseGraphDateTime(item, "start");
            var end = ParseGraphDateTime(item, "end");
            var location = item.TryGetProperty("location", out var locEl) && locEl.TryGetProperty("displayName", out var locName)
                ? locName.GetString()
                : null;
            var organizer = item.TryGetProperty("organizer", out var orgEl)
                && orgEl.TryGetProperty("emailAddress", out var orgAddr)
                && orgAddr.TryGetProperty("name", out var orgName)
                ? orgName.GetString()
                : null;
            var webLink = item.TryGetProperty("webLink", out var linkEl) ? linkEl.GetString() : null;
            var bodyPreview = item.TryGetProperty("bodyPreview", out var bodyEl) ? bodyEl.GetString() : null;

            if (!string.IsNullOrWhiteSpace(id) && start is not null && end is not null)
            {
                events.Add(new CalendarEventItem(
                    EmailProviderKind.Outlook,
                    id,
                    subject,
                    start.Value,
                    end.Value,
                    isAllDay,
                    string.IsNullOrWhiteSpace(location) ? null : location,
                    string.IsNullOrWhiteSpace(organizer) ? null : organizer,
                    webLink,
                    string.IsNullOrWhiteSpace(bodyPreview) ? null : bodyPreview));
            }
        }

        return (events, null);
    }

    public async Task<CalendarCreateResult> CreateEventAsync(
        Guid userId,
        CreateCalendarEventRequest request,
        CancellationToken cancellationToken)
    {
        var stored = await connectionStore.GetActiveAsync(userId, EmailProviderKind.Outlook, cancellationToken);
        var settings = options.Value.Outlook;
        if (stored is null && !settings.HasStaticCredentials)
        {
            return new CalendarCreateResult(false, null, null, string.Empty, "Outlook is not connected.");
        }

        if (stored is not null && !EmailOAuthService.HasCalendarWriteScope(EmailProviderKind.Outlook, stored.Scopes))
        {
            return new CalendarCreateResult(
                false,
                null,
                null,
                string.Empty,
                "Outlook 当前未授予 Calendars.ReadWrite 权限，请在设置页断开并重新连接 Outlook。");
        }

        var accessToken = await TryAcquireTokenAsync(userId, stored, settings, cancellationToken);
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            return new CalendarCreateResult(false, null, null, string.Empty, "Outlook 凭据已失效。");
        }

        var baseUri = EnsureTrailingSlash(settings.GraphBaseUrl);
        using var client = httpClientFactory.CreateClient(HttpClientName);
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, new Uri(baseUri, "me/events"));
        httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        var body = new
        {
            subject = request.Title,
            start = new
            {
                dateTime = request.StartUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
                timeZone = "UTC"
            },
            end = new
            {
                dateTime = request.EndUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
                timeZone = "UTC"
            },
            location = string.IsNullOrWhiteSpace(request.Location) ? null : new { displayName = request.Location },
            body = string.IsNullOrWhiteSpace(request.Description) ? null : new { contentType = "text", content = request.Description },
            attendees = request.Attendees?.Select(email => new { emailAddress = new { address = email }, type = "required" }).ToArray()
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
                    ? "Outlook 拒绝创建日程（HTTP 403），请重新授权 Calendars.ReadWrite。"
                    : $"Outlook create event returned HTTP {(int)response.StatusCode}.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var id = doc.RootElement.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
        var webLink = doc.RootElement.TryGetProperty("webLink", out var linkEl) ? linkEl.GetString() : null;

        return new CalendarCreateResult(
            true,
            id,
            webLink,
            $"[outlook] 已创建日程「{request.Title}」。");
    }

    private async Task<string?> TryAcquireTokenAsync(
        Guid userId,
        StoredEmailConnection? stored,
        OutlookEmailOptions settings,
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
            cacheKey = EmailOAuthService.CacheKey(userId, EmailProviderKind.Outlook);
        }
        else if (settings.HasStaticCredentials)
        {
            staticAccessToken = settings.AccessToken;
            refreshToken = settings.RefreshToken;
            cacheKey = $"outlook:{settings.ClientId}";
        }
        else
        {
            return null;
        }

        var tenant = string.IsNullOrWhiteSpace(settings.TenantId) ? "common" : settings.TenantId.Trim();
        var tokenEndpoint = new Uri(
            EnsureTrailingSlash(settings.TokenEndpointBaseUrl),
            $"{Uri.EscapeDataString(tenant)}/oauth2/v2.0/token");

        var form = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["client_id"] = settings.ClientId,
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
            ["scope"] = string.IsNullOrWhiteSpace(stored?.Scopes) ? settings.Scopes : stored.Scopes
        };
        if (!string.IsNullOrWhiteSpace(settings.ClientSecret))
        {
            form["client_secret"] = settings.ClientSecret;
        }

        return await tokenCache.GetOrRefreshAsync(cacheKey, staticAccessToken, tokenEndpoint, form, cancellationToken);
    }

    private static DateTimeOffset? ParseGraphDateTime(JsonElement item, string propertyName)
    {
        if (!item.TryGetProperty(propertyName, out var dtObj)
            || !dtObj.TryGetProperty("dateTime", out var dtVal)
            || dtVal.GetString() is not { } raw)
        {
            return null;
        }

        if (DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dto))
        {
            return dto;
        }

        return null;
    }

    private static Uri EnsureTrailingSlash(string rawUrl)
    {
        var normalized = rawUrl.TrimEnd('/') + "/";
        return new Uri(normalized, UriKind.Absolute);
    }
}
