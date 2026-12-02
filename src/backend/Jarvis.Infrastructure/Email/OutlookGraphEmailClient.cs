using System.Net.Http.Headers;
using System.Text.Json;
using Jarvis.Application.Email;
using Microsoft.Extensions.Options;

namespace Jarvis.Infrastructure.Email;

/// <summary>
/// Read-only Microsoft Graph REST connector for Outlook / Microsoft 365 mailboxes.
/// </summary>
public sealed class OutlookGraphEmailClient(
    IHttpClientFactory httpClientFactory,
    OAuthAccessTokenCache tokenCache,
    IEmailConnectionStore connectionStore,
    IEmailTokenProtector tokenProtector,
    IOptions<EmailOptions> options) : IEmailProviderClient
{
    public const string HttpClientName = "jarvis.email.outlook";

    public EmailProviderKind Provider => EmailProviderKind.Outlook;

    public async Task<EmailAccountStatus> GetStatusAsync(Guid userId, CancellationToken cancellationToken)
    {
        var stored = await connectionStore.GetActiveAsync(userId, EmailProviderKind.Outlook, cancellationToken);
        if (stored is not null)
        {
            return new EmailAccountStatus(
                Provider: EmailProviderKind.Outlook,
                AccountId: stored.Id.ToString("D"),
                Configured: true,
                DisplayAddress: stored.DisplayAddress,
                Detail: "Connected via user OAuth (read-only triage; writes require approval).");
        }

        var settings = options.Value.Outlook;
        return new EmailAccountStatus(
            Provider: EmailProviderKind.Outlook,
            AccountId: "outlook-default",
            Configured: settings.HasStaticCredentials,
            DisplayAddress: string.IsNullOrWhiteSpace(settings.DisplayAddress) ? null : settings.DisplayAddress.Trim(),
            Detail: settings.HasStaticCredentials
                ? "Microsoft Graph mailbox connector ready (read-only triage; writes require approval)."
                : "Not connected yet. Connect your Outlook account from Desktop or Mobile.");
    }

    public async Task<IReadOnlyList<EmailMessageSummary>> ListMessagesAsync(
        Guid userId,
        EmailSearchQuery query,
        CancellationToken cancellationToken)
    {
        var settings = options.Value.Outlook;
        var accessToken = await TryAcquireTokenAsync(userId, settings, cancellationToken);
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            return Array.Empty<EmailMessageSummary>();
        }
        var baseUri = EnsureTrailingSlash(settings.GraphBaseUrl);
        var folderSegment = string.IsNullOrWhiteSpace(query.Folder)
            ? "me/messages"
            : $"me/mailFolders/{Uri.EscapeDataString(NormalizeWellKnownFolder(query.Folder))}/messages";

        var queryParts = new List<string>
        {
            "$select=id,conversationId,subject,from,receivedDateTime,isRead,categories,bodyPreview",
            $"$top={Math.Clamp(query.MaxResults, 1, EmailToolService.HardMaxResults)}"
        };
        var hasSearch = !string.IsNullOrWhiteSpace(query.Query);
        if (hasSearch)
        {
            var sanitizedSearch = query.Query!.Replace("\"", string.Empty, StringComparison.Ordinal).Trim();
            queryParts.Add($"$search={Uri.EscapeDataString($"\"{sanitizedSearch}\"")}");
        }
        else
        {
            queryParts.Add("$orderby=receivedDateTime desc");
            if (query.UnreadOnly)
            {
                queryParts.Add("$filter=isRead eq false");
            }
        }

        var requestUri = new Uri(baseUri, $"{folderSegment}?{string.Join("&", queryParts)}");
        using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        if (hasSearch)
        {
            request.Headers.TryAddWithoutValidation("ConsistencyLevel", "eventual");
        }

        using var client = httpClientFactory.CreateClient(HttpClientName);
        using var response = await client.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Microsoft Graph list messages returned HTTP {(int)response.StatusCode}.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        if (!document.RootElement.TryGetProperty("value", out var valueElement)
            || valueElement.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<EmailMessageSummary>();
        }

        var results = new List<EmailMessageSummary>();
        foreach (var item in valueElement.EnumerateArray())
        {
            var isRead = item.TryGetProperty("isRead", out var readElement) && readElement.ValueKind == JsonValueKind.True;
            if (query.UnreadOnly && isRead)
            {
                continue;
            }

            var id = GetString(item, "id");
            if (string.IsNullOrWhiteSpace(id))
            {
                continue;
            }

            results.Add(new EmailMessageSummary(
                Provider: EmailProviderKind.Outlook,
                MessageId: id,
                ThreadId: GetString(item, "conversationId"),
                Subject: GetString(item, "subject") ?? "(无主题)",
                From: ExtractGraphAddress(item, "from"),
                ReceivedAtUtc: GetString(item, "receivedDateTime"),
                IsRead: isRead,
                Labels: ExtractStringArray(item, "categories"),
                Snippet: GetString(item, "bodyPreview") ?? string.Empty));
        }

        return results;
    }

    public async Task<EmailMessageDetail?> GetMessageAsync(
        Guid userId,
        string messageId,
        CancellationToken cancellationToken)
    {
        var settings = options.Value.Outlook;
        var accessToken = await TryAcquireTokenAsync(userId, settings, cancellationToken);
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            return null;
        }
        var baseUri = EnsureTrailingSlash(settings.GraphBaseUrl);
        var requestUri = new Uri(
            baseUri,
            $"me/messages/{Uri.EscapeDataString(messageId)}?$select=id,conversationId,subject,from,toRecipients,receivedDateTime,isRead,categories,body,bodyPreview");

        using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.TryAddWithoutValidation("Prefer", "outlook.body-content-type=\"text\"");

        using var client = httpClientFactory.CreateClient(HttpClientName);
        using var response = await client.SendAsync(request, cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Microsoft Graph get message returned HTTP {(int)response.StatusCode}.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var item = document.RootElement;
        var id = GetString(item, "id") ?? messageId;
        var bodyContent = item.TryGetProperty("body", out var bodyElement) && bodyElement.ValueKind == JsonValueKind.Object
            ? GetString(bodyElement, "content")
            : null;
        var fallbackPreview = GetString(item, "bodyPreview");
        var toRecipients = ExtractGraphRecipientList(item, "toRecipients");

        return new EmailMessageDetail(
            Provider: EmailProviderKind.Outlook,
            MessageId: id,
            ThreadId: GetString(item, "conversationId"),
            Subject: GetString(item, "subject") ?? "(无主题)",
            From: ExtractGraphAddress(item, "from"),
            To: toRecipients,
            ReceivedAtUtc: GetString(item, "receivedDateTime"),
            IsRead: item.TryGetProperty("isRead", out var readElement) && readElement.ValueKind == JsonValueKind.True,
            Labels: ExtractStringArray(item, "categories"),
            BodyText: bodyContent ?? fallbackPreview ?? string.Empty);
    }

    private async Task<string?> TryAcquireTokenAsync(
        Guid userId,
        OutlookEmailOptions settings,
        CancellationToken cancellationToken)
    {
        var stored = await connectionStore.GetActiveAsync(userId, EmailProviderKind.Outlook, cancellationToken);
        string? staticAccessToken = null;
        string? refreshToken = null;
        string cacheKey;

        if (stored is not null)
        {
            refreshToken = tokenProtector.Unprotect(stored.ProtectedRefreshToken);
            cacheKey = EmailOAuthService.CacheKey(userId, EmailProviderKind.Outlook);
        }
        else if (settings.HasStaticCredentials)
        {
            staticAccessToken = settings.AccessToken;
            refreshToken = settings.RefreshToken;
            cacheKey = "email:outlook:static";
        }
        else
        {
            return null;
        }

        var tenant = string.IsNullOrWhiteSpace(settings.TenantId) ? "common" : settings.TenantId.Trim();
        var tokenUri = new Uri(
            EnsureTrailingSlash(settings.TokenEndpointBaseUrl),
            $"{Uri.EscapeDataString(tenant)}/oauth2/v2.0/token");

        var form = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["client_id"] = settings.ClientId.Trim(),
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken?.Trim() ?? string.Empty,
            ["scope"] = string.IsNullOrWhiteSpace(settings.Scopes)
                ? "https://graph.microsoft.com/Mail.Read offline_access"
                : settings.Scopes.Trim()
        };
        if (!string.IsNullOrWhiteSpace(settings.ClientSecret))
        {
            form["client_secret"] = settings.ClientSecret.Trim();
        }

        return await tokenCache.GetOrRefreshAsync(
            cacheKey: cacheKey,
            staticAccessToken: staticAccessToken,
            tokenEndpoint: tokenUri,
            formFields: form,
            cancellationToken: cancellationToken);
    }

    private static Uri EnsureTrailingSlash(string value)
    {
        var trimmed = value.Trim();
        var normalized = trimmed.EndsWith('/') ? trimmed : $"{trimmed}/";
        return new Uri(normalized, UriKind.Absolute);
    }

    private static string? GetString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string ExtractGraphAddress(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var recipient) || recipient.ValueKind != JsonValueKind.Object)
        {
            return "unknown";
        }

        if (!recipient.TryGetProperty("emailAddress", out var addressObj) || addressObj.ValueKind != JsonValueKind.Object)
        {
            return "unknown";
        }

        var name = GetString(addressObj, "name");
        var address = GetString(addressObj, "address");
        if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(address))
        {
            return $"{name} <{address}>";
        }

        return address ?? name ?? "unknown";
    }

    private static IReadOnlyList<string> ExtractGraphRecipientList(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<string>();
        }

        var list = new List<string>();
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object
                && item.TryGetProperty("emailAddress", out var addressObj)
                && addressObj.ValueKind == JsonValueKind.Object)
            {
                var address = GetString(addressObj, "address") ?? GetString(addressObj, "name");
                if (!string.IsNullOrWhiteSpace(address))
                {
                    list.Add(address);
                }
            }
        }

        return list;
    }

    private static IReadOnlyList<string> ExtractStringArray(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<string>();
        }

        var list = new List<string>();
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                var value = item.GetString();
                if (!string.IsNullOrWhiteSpace(value))
                {
                    list.Add(value);
                }
            }
        }

        return list;
    }

    private static string NormalizeWellKnownFolder(string folder)
    {
        var trimmed = folder.Trim();
        return trimmed.ToLowerInvariant() switch
        {
            "inbox" or "收件箱" => "inbox",
            "junk" or "junk email" or "junkemail" or "spam" or "垃圾邮件" => "junkemail",
            "sent" or "sent items" or "sentitems" or "已发送" => "sentitems",
            "deleted" or "deleted items" or "deleteditems" or "trash" or "已删除" => "deleteditems",
            "drafts" or "草稿" or "草稿箱" => "drafts",
            "archive" or "归档" => "archive",
            _ => trimmed
        };
    }
}
