using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Jarvis.Application.Email;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Jarvis.Infrastructure.Email;

/// <summary>
/// Read-only Gmail REST API v1 connector.
/// </summary>
public sealed partial class GmailApiEmailClient(
    IHttpClientFactory httpClientFactory,
    OAuthAccessTokenCache tokenCache,
    IEmailConnectionStore connectionStore,
    IEmailTokenProtector tokenProtector,
    IOptions<EmailOptions> options,
    ILogger<GmailApiEmailClient>? logger = null) : IEmailProviderClient
{
    public const string HttpClientName = "jarvis.email.gmail";
    private const int MaxMetadataConcurrency = 6;

    public EmailProviderKind Provider => EmailProviderKind.Gmail;

    public async Task<EmailAccountStatus> GetStatusAsync(Guid userId, CancellationToken cancellationToken)
    {
        var stored = await connectionStore.GetActiveAsync(userId, EmailProviderKind.Gmail, cancellationToken);
        if (stored is not null)
        {
            if (!tokenProtector.TryUnprotect(stored.ProtectedRefreshToken, out _))
            {
                return new EmailAccountStatus(
                    Provider: EmailProviderKind.Gmail,
                    AccountId: stored.Id.ToString("D"),
                    Configured: false,
                    DisplayAddress: stored.DisplayAddress,
                    Detail: "Stored Gmail OAuth refresh token cannot be decrypted; reconnect your Gmail account.");
            }

            return new EmailAccountStatus(
                Provider: EmailProviderKind.Gmail,
                AccountId: stored.Id.ToString("D"),
                Configured: true,
                DisplayAddress: stored.DisplayAddress,
                Detail: "Connected via user OAuth (read-only triage; writes require approval).");
        }

        var settings = options.Value.Gmail;
        return new EmailAccountStatus(
            Provider: EmailProviderKind.Gmail,
            AccountId: "gmail-default",
            Configured: settings.HasStaticCredentials,
            DisplayAddress: string.IsNullOrWhiteSpace(settings.DisplayAddress) ? null : settings.DisplayAddress.Trim(),
            Detail: settings.HasStaticCredentials
                ? "Gmail REST API connector ready (read-only triage; writes require approval)."
                : "Not connected yet. Connect your Gmail account from Desktop or Mobile.");
    }

    public async Task<IReadOnlyList<EmailMessageSummary>> ListMessagesAsync(
        Guid userId,
        EmailSearchQuery query,
        CancellationToken cancellationToken)
    {
        var settings = options.Value.Gmail;
        var accessToken = await TryAcquireTokenAsync(userId, settings, cancellationToken);
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            return Array.Empty<EmailMessageSummary>();
        }
        var baseUri = EnsureTrailingSlash(settings.ApiBaseUrl);
        var queryTokens = new List<string>();
        if (query.UnreadOnly)
        {
            queryTokens.Add("is:unread");
        }

        if (!string.IsNullOrWhiteSpace(query.Folder))
        {
            queryTokens.Add($"label:{query.Folder.Trim()}");
        }

        if (query.ExcludePromotions)
        {
            queryTokens.Add("-category:promotions");
            queryTokens.Add("-category:social");
        }

        if (!string.IsNullOrWhiteSpace(query.Query))
        {
            queryTokens.Add(query.Query.Trim());
        }

        var maxResults = Math.Clamp(query.MaxResults, 1, EmailToolService.HardMaxResults);
        var queryString = queryTokens.Count > 0
            ? $"maxResults={maxResults}&q={Uri.EscapeDataString(string.Join(" ", queryTokens))}"
            : $"maxResults={maxResults}";

        var listUri = new Uri(baseUri, $"users/me/messages?{queryString}");
        using var client = httpClientFactory.CreateClient(HttpClientName);
        using var listRequest = CreateBearerGet(listUri, accessToken);
        using var listResponse = await client.SendAsync(listRequest, cancellationToken);
        if (!listResponse.IsSuccessStatusCode)
        {
            if (logger?.IsEnabled(LogLevel.Warning) == true)
            {
                LogGmailRequestFailed(logger, "list_messages", (int)listResponse.StatusCode);
            }

            throw new InvalidOperationException($"Gmail list messages returned HTTP {(int)listResponse.StatusCode}.");
        }

        await using var listStream = await listResponse.Content.ReadAsStreamAsync(cancellationToken);
        using var listDocument = await JsonDocument.ParseAsync(listStream, cancellationToken: cancellationToken);
        if (!listDocument.RootElement.TryGetProperty("messages", out var messagesElement)
            || messagesElement.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<EmailMessageSummary>();
        }

        var ids = new List<string>();
        foreach (var entry in messagesElement.EnumerateArray())
        {
            var id = GetString(entry, "id");
            if (!string.IsNullOrWhiteSpace(id))
            {
                ids.Add(id);
            }
        }

        var targetIds = ids.Take(maxResults).ToArray();
        if (targetIds.Length == 0)
        {
            return Array.Empty<EmailMessageSummary>();
        }

        var ordered = new EmailMessageSummary?[targetIds.Length];
        using var semaphore = new SemaphoreSlim(MaxMetadataConcurrency, MaxMetadataConcurrency);
        var tasks = new Task[targetIds.Length];

        for (var i = 0; i < targetIds.Length; i++)
        {
            var index = i;
            var id = targetIds[index];
            tasks[index] = FetchMetadataAsync(index, id);
        }

        await Task.WhenAll(tasks);

        return ordered
            .Where(item => item is not null)
            .Select(item => item!)
            .ToArray();

        async Task FetchMetadataAsync(int index, string id)
        {
            await semaphore.WaitAsync(cancellationToken);
            try
            {
                var metadataUri = new Uri(
                    baseUri,
                    $"users/me/messages/{Uri.EscapeDataString(id)}?format=metadata&metadataHeaders=Subject&metadataHeaders=From&metadataHeaders=Date");
                using var msgRequest = CreateBearerGet(metadataUri, accessToken);
                using var msgResponse = await client.SendAsync(msgRequest, cancellationToken);
                if (!msgResponse.IsSuccessStatusCode)
                {
                    return;
                }

                await using var msgStream = await msgResponse.Content.ReadAsStreamAsync(cancellationToken);
                using var msgDoc = await JsonDocument.ParseAsync(msgStream, cancellationToken: cancellationToken);
                ordered[index] = ParseSummary(msgDoc.RootElement, id);
            }
            finally
            {
                semaphore.Release();
            }
        }
    }

    public async Task<EmailMessageDetail?> GetMessageAsync(
        Guid userId,
        string messageId,
        CancellationToken cancellationToken)
    {
        var settings = options.Value.Gmail;
        var accessToken = await TryAcquireTokenAsync(userId, settings, cancellationToken);
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            return null;
        }
        var baseUri = EnsureTrailingSlash(settings.ApiBaseUrl);
        var requestUri = new Uri(baseUri, $"users/me/messages/{Uri.EscapeDataString(messageId)}?format=full");

        using var client = httpClientFactory.CreateClient(HttpClientName);
        using var request = CreateBearerGet(requestUri, accessToken);
        using var response = await client.SendAsync(request, cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }

        if (!response.IsSuccessStatusCode)
        {
            if (logger?.IsEnabled(LogLevel.Warning) == true)
            {
                LogGmailRequestFailed(logger, "get_message", (int)response.StatusCode);
            }

            throw new InvalidOperationException($"Gmail get message returned HTTP {(int)response.StatusCode}.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var root = document.RootElement;
        var headers = ExtractHeaders(root);
        var labels = ExtractStringArray(root, "labelIds");
        var bodyText = ExtractBodyText(root) ?? GetString(root, "snippet") ?? string.Empty;
        var toHeader = headers.TryGetValue("To", out var rawTo) ? rawTo : string.Empty;
        var toAddresses = toHeader
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        return new EmailMessageDetail(
            Provider: EmailProviderKind.Gmail,
            MessageId: GetString(root, "id") ?? messageId,
            ThreadId: GetString(root, "threadId"),
            Subject: headers.TryGetValue("Subject", out var subject) && !string.IsNullOrWhiteSpace(subject)
                ? subject
                : "(无主题)",
            From: headers.TryGetValue("From", out var from) && !string.IsNullOrWhiteSpace(from)
                ? from
                : "unknown",
            To: toAddresses,
            ReceivedAtUtc: FormatInternalDate(root) ?? (headers.TryGetValue("Date", out var date) ? date : null),
            IsRead: !labels.Contains("UNREAD", StringComparer.OrdinalIgnoreCase),
            Labels: labels,
            BodyText: bodyText);
    }

    public async Task<EmailMarkReadResult> MarkMessagesReadAsync(
        Guid userId,
        IReadOnlyList<string> messageIds,
        CancellationToken cancellationToken)
    {
        var ids = (messageIds ?? Array.Empty<string>())
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .Distinct(StringComparer.Ordinal)
            .Take(EmailToolService.MaxProposedMessageIds)
            .ToArray();
        if (ids.Length == 0)
        {
            return new EmailMarkReadResult(EmailProviderKind.Gmail, 0, 0, Array.Empty<string>());
        }

        var stored = await connectionStore.GetActiveAsync(userId, EmailProviderKind.Gmail, cancellationToken);
        if (stored is not null && !EmailOAuthService.HasMailWriteScope(EmailProviderKind.Gmail, stored.Scopes))
        {
            return new EmailMarkReadResult(
                EmailProviderKind.Gmail,
                ids.Length,
                0,
                ids,
                "Gmail 当前仅授予只读权限，未能自动标为已读；请在设置页断开并重新连接 Gmail 以授予 gmail.modify 权限。");
        }

        var settings = options.Value.Gmail;
        var accessToken = await TryAcquireTokenAsync(userId, settings, cancellationToken);
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            return new EmailMarkReadResult(
                EmailProviderKind.Gmail,
                ids.Length,
                0,
                ids,
                "Gmail is not connected.");
        }

        var baseUri = EnsureTrailingSlash(settings.ApiBaseUrl);
        var requestUri = new Uri(baseUri, "users/me/messages/batchModify");
        using var client = httpClientFactory.CreateClient(HttpClientName);
        using var request = new HttpRequestMessage(HttpMethod.Post, requestUri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Content = new StringContent(
            JsonSerializer.Serialize(new { ids, removeLabelIds = new[] { "UNREAD" } }),
            Encoding.UTF8,
            "application/json");

        using var response = await client.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            if (logger?.IsEnabled(LogLevel.Warning) == true)
            {
                LogGmailRequestFailed(logger, "batch_modify_mark_read", (int)response.StatusCode);
            }

            var warning = response.StatusCode == HttpStatusCode.Forbidden
                ? "Gmail 拒绝标为已读（HTTP 403），请在设置页断开并重新连接 Gmail 以授予 gmail.modify 权限。"
                : $"Gmail batch mark-read returned HTTP {(int)response.StatusCode}.";
            return new EmailMarkReadResult(EmailProviderKind.Gmail, ids.Length, 0, ids, warning);
        }

        return new EmailMarkReadResult(EmailProviderKind.Gmail, ids.Length, ids.Length, Array.Empty<string>());
    }

    public async Task<EmailActionExecutionResult> ExecuteActionAsync(
        Guid userId,
        EmailProposedAction action,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        var actionType = action.ActionType.Trim().ToLowerInvariant();
        if (actionType == "mark_read")
        {
            var markResult = await MarkMessagesReadAsync(userId, action.MessageIds, cancellationToken);
            return new EmailActionExecutionResult(
                Succeeded: markResult.Warning is null && markResult.FailedMessageIds.Count == 0,
                Summary: $"[gmail] 已将 {markResult.MarkedCount}/{markResult.RequestedCount} 封邮件标为已读。",
                Warning: markResult.Warning);
        }

        var stored = await connectionStore.GetActiveAsync(userId, EmailProviderKind.Gmail, cancellationToken);
        if (stored is not null && !EmailOAuthService.HasMailWriteScope(EmailProviderKind.Gmail, stored.Scopes))
        {
            return new EmailActionExecutionResult(
                false,
                string.Empty,
                "Gmail 当前仅授予只读权限，请在设置页断开并重新连接 Gmail 以授予 gmail.modify 权限。");
        }

        var settings = options.Value.Gmail;
        var accessToken = await TryAcquireTokenAsync(userId, settings, cancellationToken);
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            return new EmailActionExecutionResult(false, string.Empty, "Gmail is not connected.");
        }

        var baseUri = EnsureTrailingSlash(settings.ApiBaseUrl);
        using var client = httpClientFactory.CreateClient(HttpClientName);

        if (actionType == "create_draft_reply")
        {
            var targetId = action.MessageIds.Count > 0 ? action.MessageIds[0] : null;
            if (string.IsNullOrWhiteSpace(targetId))
            {
                return new EmailActionExecutionResult(false, string.Empty, "create_draft_reply requires a messageId.");
            }

            var metaUri = new Uri(baseUri, $"users/me/messages/{Uri.EscapeDataString(targetId)}?format=metadata&metadataHeaders=Subject&metadataHeaders=From&metadataHeaders=Message-ID");
            using var metaReq = new HttpRequestMessage(HttpMethod.Get, metaUri);
            metaReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var metaResp = await client.SendAsync(metaReq, cancellationToken);
            if (!metaResp.IsSuccessStatusCode)
            {
                return new EmailActionExecutionResult(false, string.Empty, $"Gmail failed to read target message metadata (HTTP {(int)metaResp.StatusCode}).");
            }

            await using var metaStream = await metaResp.Content.ReadAsStreamAsync(cancellationToken);
            using var metaDoc = await JsonDocument.ParseAsync(metaStream, cancellationToken: cancellationToken);
            var threadId = metaDoc.RootElement.TryGetProperty("threadId", out var tEl) ? tEl.GetString() : null;
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (metaDoc.RootElement.TryGetProperty("payload", out var payloadEl)
                && payloadEl.TryGetProperty("headers", out var headersEl)
                && headersEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var h in headersEl.EnumerateArray())
                {
                    var name = h.TryGetProperty("name", out var nEl) ? nEl.GetString() : null;
                    var val = h.TryGetProperty("value", out var vEl) ? vEl.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(name) && val is not null)
                    {
                        headers[name] = val;
                    }
                }
            }

            var to = headers.GetValueOrDefault("From") ?? string.Empty;
            var origSubject = headers.GetValueOrDefault("Subject") ?? string.Empty;
            var subject = !string.IsNullOrWhiteSpace(action.DraftSubject)
                ? action.DraftSubject.Trim()
                : origSubject.StartsWith("Re:", StringComparison.OrdinalIgnoreCase)
                    ? origSubject
                    : $"Re: {origSubject}";
            var msgIdHeader = headers.GetValueOrDefault("Message-ID");

            var rfc = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(to))
            {
                rfc.AppendLine(CultureInfo.InvariantCulture, $"To: {to}");
            }
            rfc.AppendLine(CultureInfo.InvariantCulture, $"Subject: {subject}");
            if (!string.IsNullOrWhiteSpace(msgIdHeader))
            {
                rfc.AppendLine(CultureInfo.InvariantCulture, $"In-Reply-To: {msgIdHeader}");
                rfc.AppendLine(CultureInfo.InvariantCulture, $"References: {msgIdHeader}");
            }
            rfc.AppendLine("Content-Type: text/plain; charset=utf-8");
            rfc.AppendLine();
            rfc.Append(action.DraftBodyPreview ?? string.Empty);

            var rawBase64Url = Convert.ToBase64String(Encoding.UTF8.GetBytes(rfc.ToString()))
                .Replace('+', '-')
                .Replace('/', '_')
                .TrimEnd('=');

            var draftUri = new Uri(baseUri, "users/me/drafts");
            using var draftReq = new HttpRequestMessage(HttpMethod.Post, draftUri);
            draftReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            draftReq.Content = new StringContent(
                JsonSerializer.Serialize(new { message = new { threadId, raw = rawBase64Url } }),
                Encoding.UTF8,
                "application/json");
            using var draftResp = await client.SendAsync(draftReq, cancellationToken);
            if (!draftResp.IsSuccessStatusCode)
            {
                return new EmailActionExecutionResult(
                    false,
                    string.Empty,
                    draftResp.StatusCode == HttpStatusCode.Forbidden
                        ? "Gmail 拒绝创建草稿（HTTP 403），请重新授权 gmail.modify。"
                        : $"Gmail create draft returned HTTP {(int)draftResp.StatusCode}.");
            }

            string? draftId = null;
            await using var draftStream = await draftResp.Content.ReadAsStreamAsync(cancellationToken);
            using var draftDoc = await JsonDocument.ParseAsync(draftStream, cancellationToken: cancellationToken);
            if (draftDoc.RootElement.TryGetProperty("id", out var idEl))
            {
                draftId = idEl.GetString();
            }

            return new EmailActionExecutionResult(true, "[gmail] 已创建回复草稿（未发送，可在 Gmail 草稿箱查看）。", CreatedDraftId: draftId);
        }

        if (actionType == "archive")
        {
            var modUri = new Uri(baseUri, "users/me/messages/batchModify");
            using var modReq = new HttpRequestMessage(HttpMethod.Post, modUri);
            modReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            modReq.Content = new StringContent(
                JsonSerializer.Serialize(new { ids = action.MessageIds, removeLabelIds = new[] { "INBOX" } }),
                Encoding.UTF8,
                "application/json");
            using var modResp = await client.SendAsync(modReq, cancellationToken);
            if (!modResp.IsSuccessStatusCode)
            {
                return new EmailActionExecutionResult(false, string.Empty, $"Gmail archive returned HTTP {(int)modResp.StatusCode}.");
            }

            return new EmailActionExecutionResult(true, $"[gmail] 已归档 {action.MessageIds.Count} 封邮件。");
        }

        if (actionType is "apply_label" or "move_folder")
        {
            var labelId = await ResolveGmailLabelIdAsync(client, baseUri, accessToken, action.TargetFolderOrLabel!, cancellationToken);
            if (string.IsNullOrWhiteSpace(labelId))
            {
                return new EmailActionExecutionResult(false, string.Empty, $"未找到 Gmail 标签 '{action.TargetFolderOrLabel}'。");
            }

            var modUri = new Uri(baseUri, "users/me/messages/batchModify");
            using var modReq = new HttpRequestMessage(HttpMethod.Post, modUri);
            modReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            object payload = actionType == "move_folder"
                ? new { ids = action.MessageIds, addLabelIds = new[] { labelId }, removeLabelIds = new[] { "INBOX" } }
                : new { ids = action.MessageIds, addLabelIds = new[] { labelId } };
            modReq.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            using var modResp = await client.SendAsync(modReq, cancellationToken);
            if (!modResp.IsSuccessStatusCode)
            {
                return new EmailActionExecutionResult(false, string.Empty, $"Gmail {actionType} returned HTTP {(int)modResp.StatusCode}.");
            }

            return new EmailActionExecutionResult(
                true,
                $"[gmail] 已为 {action.MessageIds.Count} 封邮件应用标签 '{action.TargetFolderOrLabel}'。");
        }

        return new EmailActionExecutionResult(false, string.Empty, $"Unsupported email action '{action.ActionType}'.");
    }

    private static async Task<string?> ResolveGmailLabelIdAsync(
        HttpClient client,
        Uri baseUri,
        string accessToken,
        string labelName,
        CancellationToken cancellationToken)
    {
        var trimmed = labelName.Trim();
        var uri = new Uri(baseUri, "users/me/labels");
        using var req = new HttpRequestMessage(HttpMethod.Get, uri);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var resp = await client.SendAsync(req, cancellationToken);
        if (!resp.IsSuccessStatusCode)
        {
            return null;
        }

        await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        if (!doc.RootElement.TryGetProperty("labels", out var labelsEl) || labelsEl.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var label in labelsEl.EnumerateArray())
        {
            var id = label.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
            var name = label.TryGetProperty("name", out var nameEl) ? nameEl.GetString() : null;
            if (!string.IsNullOrWhiteSpace(id)
                && (string.Equals(id, trimmed, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(name, trimmed, StringComparison.OrdinalIgnoreCase)))
            {
                return id;
            }
        }

        return null;
    }

    private async Task<string?> TryAcquireTokenAsync(
        Guid userId,
        GmailEmailOptions settings,
        CancellationToken cancellationToken)
    {
        var stored = await connectionStore.GetActiveAsync(userId, EmailProviderKind.Gmail, cancellationToken);
        string? staticAccessToken = null;
        string? refreshToken = null;
        string cacheKey;

        if (stored is not null)
        {
            if (!tokenProtector.TryUnprotect(stored.ProtectedRefreshToken, out var unprotected))
            {
                if (logger?.IsEnabled(LogLevel.Warning) == true)
                {
                    LogRefreshTokenUnprotectFailed(logger);
                }

                throw new InvalidOperationException("Stored Gmail OAuth refresh token cannot be decrypted; reconnect required.");
            }

            refreshToken = unprotected;
            cacheKey = EmailOAuthService.CacheKey(userId, EmailProviderKind.Gmail);
        }
        else if (settings.HasStaticCredentials)
        {
            staticAccessToken = settings.AccessToken;
            refreshToken = settings.RefreshToken;
            cacheKey = "email:gmail:static";
        }
        else
        {
            return null;
        }

        var form = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["client_id"] = settings.ClientId.Trim(),
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken?.Trim() ?? string.Empty
        };
        if (!string.IsNullOrWhiteSpace(settings.ClientSecret))
        {
            form["client_secret"] = settings.ClientSecret.Trim();
        }

        return await tokenCache.GetOrRefreshAsync(
            cacheKey: cacheKey,
            staticAccessToken: staticAccessToken,
            tokenEndpoint: new Uri(settings.TokenEndpoint.Trim(), UriKind.Absolute),
            formFields: form,
            cancellationToken: cancellationToken);
    }

    private static HttpRequestMessage CreateBearerGet(Uri uri, string accessToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return request;
    }

    private static EmailMessageSummary ParseSummary(JsonElement root, string fallbackId)
    {
        var headers = ExtractHeaders(root);
        var labels = ExtractStringArray(root, "labelIds");
        return new EmailMessageSummary(
            Provider: EmailProviderKind.Gmail,
            MessageId: GetString(root, "id") ?? fallbackId,
            ThreadId: GetString(root, "threadId"),
            Subject: headers.TryGetValue("Subject", out var subject) && !string.IsNullOrWhiteSpace(subject)
                ? subject
                : "(无主题)",
            From: headers.TryGetValue("From", out var from) && !string.IsNullOrWhiteSpace(from)
                ? from
                : "unknown",
            ReceivedAtUtc: FormatInternalDate(root) ?? (headers.TryGetValue("Date", out var date) ? date : null),
            IsRead: !labels.Contains("UNREAD", StringComparer.OrdinalIgnoreCase),
            Labels: labels,
            Snippet: GetString(root, "snippet") ?? string.Empty);
    }

    private static Dictionary<string, string> ExtractHeaders(JsonElement root)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!root.TryGetProperty("payload", out var payload)
            || payload.ValueKind != JsonValueKind.Object
            || !payload.TryGetProperty("headers", out var headers)
            || headers.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var header in headers.EnumerateArray())
        {
            var name = GetString(header, "name");
            var value = GetString(header, "value");
            if (!string.IsNullOrWhiteSpace(name) && value is not null)
            {
                result[name] = value;
            }
        }

        return result;
    }

    private static string? ExtractBodyText(JsonElement root)
    {
        if (!root.TryGetProperty("payload", out var payload) || payload.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return FindBodyByMime(payload, "text/plain")
            ?? FindBodyByMime(payload, "text/html")
            ?? DecodePartBody(payload);
    }

    private static string? FindBodyByMime(JsonElement part, string mimeType)
    {
        var currentMime = GetString(part, "mimeType");
        if (string.Equals(currentMime, mimeType, StringComparison.OrdinalIgnoreCase))
        {
            var decoded = DecodePartBody(part);
            if (!string.IsNullOrWhiteSpace(decoded))
            {
                return decoded;
            }
        }

        if (part.TryGetProperty("parts", out var parts) && parts.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in parts.EnumerateArray())
            {
                var found = FindBodyByMime(child, mimeType);
                if (!string.IsNullOrWhiteSpace(found))
                {
                    return found;
                }
            }
        }

        return null;
    }

    private static string? DecodePartBody(JsonElement part)
    {
        if (!part.TryGetProperty("body", out var body) || body.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var data = GetString(body, "data");
        if (string.IsNullOrWhiteSpace(data))
        {
            return null;
        }

        try
        {
            var base64 = data.Replace('-', '+').Replace('_', '/');
            var padding = base64.Length % 4;
            if (padding > 0)
            {
                base64 = base64.PadRight(base64.Length + (4 - padding), '=');
            }

            var bytes = Convert.FromBase64String(base64);
            return Encoding.UTF8.GetString(bytes);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static string? FormatInternalDate(JsonElement root)
    {
        var raw = GetString(root, "internalDate");
        if (long.TryParse(raw, out var ms) && ms > 0)
        {
            return DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime.ToString("O");
        }

        return null;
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

    [LoggerMessage(EventId = 3621, Level = LogLevel.Warning, Message = "Stored Gmail OAuth refresh token cannot be decrypted; reconnect required.")]
    private static partial void LogRefreshTokenUnprotectFailed(ILogger logger);

    [LoggerMessage(EventId = 3622, Level = LogLevel.Warning, Message = "Gmail API {Operation} returned HTTP {StatusCode}.")]
    private static partial void LogGmailRequestFailed(ILogger logger, string operation, int statusCode);
}
