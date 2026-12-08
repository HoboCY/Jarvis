using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Jarvis.Application.Email;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Jarvis.Infrastructure.Email;

/// <summary>
/// Microsoft Graph REST connector for Outlook / Microsoft 365 mailboxes.
/// </summary>
public sealed partial class OutlookGraphEmailClient(
    IHttpClientFactory httpClientFactory,
    OAuthAccessTokenCache tokenCache,
    IEmailConnectionStore connectionStore,
    IEmailTokenProtector tokenProtector,
    IOptions<EmailOptions> options,
    ILogger<OutlookGraphEmailClient>? logger = null) : IEmailProviderClient
{
    public const string HttpClientName = "jarvis.email.outlook";
    private const int MaxWriteConcurrency = 6;

    public EmailProviderKind Provider => EmailProviderKind.Outlook;

    public async Task<EmailAccountStatus> GetStatusAsync(Guid userId, CancellationToken cancellationToken)
    {
        var stored = await connectionStore.GetActiveAsync(userId, EmailProviderKind.Outlook, cancellationToken);
        if (stored is not null)
        {
            if (!tokenProtector.TryUnprotect(stored.ProtectedRefreshToken, out _))
            {
                return new EmailAccountStatus(
                    Provider: EmailProviderKind.Outlook,
                    AccountId: stored.Id.ToString("D"),
                    Configured: false,
                    DisplayAddress: stored.DisplayAddress,
                    Detail: "Stored Outlook OAuth refresh token cannot be decrypted; reconnect your Outlook account.");
            }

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
            if (logger?.IsEnabled(LogLevel.Warning) == true)
            {
                LogGraphRequestFailed(logger, "list_messages", (int)response.StatusCode);
            }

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
            if (logger?.IsEnabled(LogLevel.Warning) == true)
            {
                LogGraphRequestFailed(logger, "get_message", (int)response.StatusCode);
            }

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
            return new EmailMarkReadResult(EmailProviderKind.Outlook, 0, 0, Array.Empty<string>());
        }

        var stored = await connectionStore.GetActiveAsync(userId, EmailProviderKind.Outlook, cancellationToken);
        if (stored is not null && !EmailOAuthService.HasMailWriteScope(EmailProviderKind.Outlook, stored.Scopes))
        {
            return new EmailMarkReadResult(
                EmailProviderKind.Outlook,
                ids.Length,
                0,
                ids,
                "Outlook 当前仅授予只读权限，未能自动标为已读；请在设置页断开并重新连接 Outlook 以授予 Mail.ReadWrite 权限。");
        }

        var settings = options.Value.Outlook;
        var accessToken = await TryAcquireTokenAsync(userId, settings, cancellationToken);
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            return new EmailMarkReadResult(
                EmailProviderKind.Outlook,
                ids.Length,
                0,
                ids,
                "Outlook is not connected.");
        }

        var baseUri = EnsureTrailingSlash(settings.GraphBaseUrl);
        using var client = httpClientFactory.CreateClient(HttpClientName);
        using var semaphore = new SemaphoreSlim(MaxWriteConcurrency, MaxWriteConcurrency);
        var failedFlags = new bool[ids.Length];
        var forbiddenFlags = new bool[ids.Length];

        var tasks = new Task[ids.Length];
        for (var i = 0; i < ids.Length; i++)
        {
            var index = i;
            var id = ids[index];
            tasks[index] = PatchReadAsync(index, id);
        }

        await Task.WhenAll(tasks);

        var failedIds = new List<string>();
        var anyForbidden = false;
        for (var i = 0; i < ids.Length; i++)
        {
            if (failedFlags[i])
            {
                failedIds.Add(ids[i]);
                if (forbiddenFlags[i])
                {
                    anyForbidden = true;
                }
            }
        }

        var markedCount = ids.Length - failedIds.Count;
        string? warning = null;
        if (anyForbidden)
        {
            warning = "Outlook 拒绝标为已读（HTTP 403），请在设置页断开并重新连接 Outlook 以授予 Mail.ReadWrite 权限。";
        }
        else if (failedIds.Count > 0)
        {
            warning = $"Failed to mark {failedIds.Count}/{ids.Length} Outlook message(s) as read.";
        }

        return new EmailMarkReadResult(
            EmailProviderKind.Outlook,
            ids.Length,
            markedCount,
            failedIds,
            warning);

        async Task PatchReadAsync(int index, string id)
        {
            await semaphore.WaitAsync(cancellationToken);
            try
            {
                var requestUri = new Uri(baseUri, $"me/messages/{Uri.EscapeDataString(id)}");
                using var request = new HttpRequestMessage(HttpMethod.Patch, requestUri);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                request.Content = new StringContent("""{"isRead":true}""", Encoding.UTF8, "application/json");
                using var response = await client.SendAsync(request, cancellationToken);
                if (!response.IsSuccessStatusCode)
                {
                    failedFlags[index] = true;
                    forbiddenFlags[index] = response.StatusCode == HttpStatusCode.Forbidden;
                    if (logger?.IsEnabled(LogLevel.Warning) == true)
                    {
                        LogGraphRequestFailed(logger, "mark_read", (int)response.StatusCode);
                    }
                }
            }
            finally
            {
                semaphore.Release();
            }
        }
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
                Summary: $"[outlook] 已将 {markResult.MarkedCount}/{markResult.RequestedCount} 封邮件标为已读。",
                Warning: markResult.Warning);
        }

        var stored = await connectionStore.GetActiveAsync(userId, EmailProviderKind.Outlook, cancellationToken);
        if (stored is not null && !EmailOAuthService.HasMailWriteScope(EmailProviderKind.Outlook, stored.Scopes))
        {
            return new EmailActionExecutionResult(
                false,
                string.Empty,
                "Outlook 当前仅授予只读权限，请在设置页断开并重新连接 Outlook 以授予 Mail.ReadWrite 权限。");
        }

        var settings = options.Value.Outlook;
        var accessToken = await TryAcquireTokenAsync(userId, settings, cancellationToken);
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            return new EmailActionExecutionResult(false, string.Empty, "Outlook is not connected.");
        }

        var baseUri = EnsureTrailingSlash(settings.GraphBaseUrl);
        using var client = httpClientFactory.CreateClient(HttpClientName);

        if (actionType == "create_draft_reply")
        {
            var targetId = action.MessageIds.Count > 0 ? action.MessageIds[0] : null;
            if (string.IsNullOrWhiteSpace(targetId))
            {
                return new EmailActionExecutionResult(false, string.Empty, "create_draft_reply requires a messageId.");
            }

            var draftUri = new Uri(baseUri, $"me/messages/{Uri.EscapeDataString(targetId)}/createReply");
            using var draftReq = new HttpRequestMessage(HttpMethod.Post, draftUri);
            draftReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            draftReq.Content = new StringContent(
                JsonSerializer.Serialize(new { comment = action.DraftBodyPreview ?? string.Empty }),
                Encoding.UTF8,
                "application/json");
            using var draftResp = await client.SendAsync(draftReq, cancellationToken);
            if (!draftResp.IsSuccessStatusCode)
            {
                return new EmailActionExecutionResult(
                    false,
                    string.Empty,
                    draftResp.StatusCode == HttpStatusCode.Forbidden
                        ? "Outlook 拒绝创建草稿（HTTP 403），请重新授权 Mail.ReadWrite。"
                        : $"Outlook createReply returned HTTP {(int)draftResp.StatusCode}.");
            }

            string? draftId = null;
            await using var draftStream = await draftResp.Content.ReadAsStreamAsync(cancellationToken);
            using var draftDoc = await JsonDocument.ParseAsync(draftStream, cancellationToken: cancellationToken);
            if (draftDoc.RootElement.TryGetProperty("id", out var idEl))
            {
                draftId = idEl.GetString();
            }

            return new EmailActionExecutionResult(true, "[outlook] 已创建回复草稿（未发送，可在邮箱草稿箱查看）。", CreatedDraftId: draftId);
        }

        if (actionType is "archive" or "move_folder")
        {
            var destination = actionType == "archive"
                ? "archive"
                : await ResolveOutlookFolderIdAsync(client, baseUri, accessToken, action.TargetFolderOrLabel!, cancellationToken);
            if (string.IsNullOrWhiteSpace(destination))
            {
                return new EmailActionExecutionResult(false, string.Empty, $"未找到 Outlook 文件夹 '{action.TargetFolderOrLabel}'。");
            }

            var succeeded = 0;
            foreach (var messageId in action.MessageIds)
            {
                var moveUri = new Uri(baseUri, $"me/messages/{Uri.EscapeDataString(messageId)}/move");
                using var moveReq = new HttpRequestMessage(HttpMethod.Post, moveUri);
                moveReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                moveReq.Content = new StringContent(
                    JsonSerializer.Serialize(new { destinationId = destination }),
                    Encoding.UTF8,
                    "application/json");
                using var moveResp = await client.SendAsync(moveReq, cancellationToken);
                if (moveResp.IsSuccessStatusCode)
                {
                    succeeded++;
                }
            }

            return succeeded == action.MessageIds.Count
                ? new EmailActionExecutionResult(true, $"[outlook] 已{(actionType == "archive" ? "归档" : $"移动至 {action.TargetFolderOrLabel}")} {succeeded} 封邮件。")
                : new EmailActionExecutionResult(false, string.Empty, $"Outlook {actionType} 仅成功 {succeeded}/{action.MessageIds.Count} 封。");
        }

        if (actionType == "apply_label")
        {
            var category = action.TargetFolderOrLabel!.Trim();
            var succeeded = 0;
            foreach (var messageId in action.MessageIds)
            {
                var patchUri = new Uri(baseUri, $"me/messages/{Uri.EscapeDataString(messageId)}");
                using var patchReq = new HttpRequestMessage(HttpMethod.Patch, patchUri);
                patchReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                patchReq.Content = new StringContent(
                    JsonSerializer.Serialize(new { categories = new[] { category } }),
                    Encoding.UTF8,
                    "application/json");
                using var patchResp = await client.SendAsync(patchReq, cancellationToken);
                if (patchResp.IsSuccessStatusCode)
                {
                    succeeded++;
                }
            }

            return succeeded == action.MessageIds.Count
                ? new EmailActionExecutionResult(true, $"[outlook] 已为 {succeeded} 封邮件添加分类 '{category}'。")
                : new EmailActionExecutionResult(false, string.Empty, $"Outlook apply_label 仅成功 {succeeded}/{action.MessageIds.Count} 封。");
        }

        return new EmailActionExecutionResult(false, string.Empty, $"Unsupported email action '{action.ActionType}'.");
    }

    private static async Task<string?> ResolveOutlookFolderIdAsync(
        HttpClient client,
        Uri baseUri,
        string accessToken,
        string folderName,
        CancellationToken cancellationToken)
    {
        var trimmed = folderName.Trim();
        var wellKnown = NormalizeWellKnownFolder(trimmed);
        if (!string.Equals(wellKnown, trimmed, StringComparison.Ordinal))
        {
            return wellKnown;
        }

        var uri = new Uri(baseUri, "me/mailFolders?$top=50&$select=id,displayName");
        using var req = new HttpRequestMessage(HttpMethod.Get, uri);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var resp = await client.SendAsync(req, cancellationToken);
        if (!resp.IsSuccessStatusCode)
        {
            return null;
        }

        await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        if (!doc.RootElement.TryGetProperty("value", out var folders) || folders.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var folder in folders.EnumerateArray())
        {
            var displayName = folder.TryGetProperty("displayName", out var nameEl) ? nameEl.GetString() : null;
            var id = folder.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
            if (!string.IsNullOrWhiteSpace(id) && string.Equals(displayName, trimmed, StringComparison.OrdinalIgnoreCase))
            {
                return id;
            }
        }

        return null;
    }

    private static string ResolveRefreshScope(string? storedScopes, string configuredScopes)
    {
        var raw = !string.IsNullOrWhiteSpace(storedScopes)
            ? storedScopes
            : !string.IsNullOrWhiteSpace(configuredScopes)
                ? configuredScopes
                : "https://graph.microsoft.com/Mail.ReadWrite offline_access";

        var tokens = raw
            .Split([' ', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
        if (!tokens.Any(token => string.Equals(token, "offline_access", StringComparison.OrdinalIgnoreCase)))
        {
            tokens.Add("offline_access");
        }

        return string.Join(' ', tokens);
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
            if (!tokenProtector.TryUnprotect(stored.ProtectedRefreshToken, out var unprotected))
            {
                if (logger?.IsEnabled(LogLevel.Warning) == true)
                {
                    LogRefreshTokenUnprotectFailed(logger);
                }

                throw new InvalidOperationException("Stored Outlook OAuth refresh token cannot be decrypted; reconnect required.");
            }

            refreshToken = unprotected;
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

        var refreshScope = ResolveRefreshScope(stored?.Scopes, settings.Scopes);
        var form = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["client_id"] = settings.ClientId.Trim(),
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken?.Trim() ?? string.Empty,
            ["scope"] = refreshScope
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

    [LoggerMessage(EventId = 3611, Level = LogLevel.Warning, Message = "Stored Outlook OAuth refresh token cannot be decrypted; reconnect required.")]
    private static partial void LogRefreshTokenUnprotectFailed(ILogger logger);

    [LoggerMessage(EventId = 3612, Level = LogLevel.Warning, Message = "Microsoft Graph {Operation} returned HTTP {StatusCode}.")]
    private static partial void LogGraphRequestFailed(ILogger logger, string operation, int statusCode);
}
