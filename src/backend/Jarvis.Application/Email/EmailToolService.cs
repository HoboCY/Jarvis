using System.Net;
using System.Text.RegularExpressions;

namespace Jarvis.Application.Email;

public sealed partial class EmailToolService(IEnumerable<IEmailProviderClient> providers)
{
    public const int DefaultMaxResults = 15;
    public const int HardMaxResults = 25;
    public const int MaxSnippetLength = 300;
    public const int MaxBodyLength = 8_000;
    public const int MaxMessageIdLength = 256;
    public const int MaxQueryLength = 300;
    public const int MaxProposedMessageIds = 50;

    private static readonly HashSet<string> AllowedActionTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "archive",
        "mark_read",
        "move_folder",
        "apply_label",
        "create_draft_reply"
    };

    private readonly IEmailProviderClient[] providers = providers.ToArray();

    public async Task<IReadOnlyList<EmailAccountStatus>> ListAccountsAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        var results = new List<EmailAccountStatus>(providers.Length);
        foreach (var provider in providers)
        {
            results.Add(await provider.GetStatusAsync(userId, cancellationToken));
        }

        return results;
    }

    public async Task<EmailListResult> ListEmailsAsync(
        Guid userId,
        EmailSearchQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var boundedMax = Math.Clamp(query.MaxResults <= 0 ? DefaultMaxResults : query.MaxResults, 1, HardMaxResults);
        var normalizedQuery = string.IsNullOrWhiteSpace(query.Query)
            ? null
            : Truncate(query.Query.Trim(), MaxQueryLength);
        var normalizedFolder = string.IsNullOrWhiteSpace(query.Folder)
            ? null
            : Truncate(query.Folder.Trim(), 100);
        var effectiveQuery = query with
        {
            Query = normalizedQuery,
            Folder = normalizedFolder,
            MaxResults = boundedMax
        };

        var targets = providers
            .Where(provider => query.Provider is null || provider.Provider == query.Provider.Value)
            .ToArray();

        var messages = new List<EmailMessageSummary>();
        var warnings = new List<string>();
        var accounts = new List<EmailAccountStatus>(targets.Length);

        if (targets.Length == 0)
        {
            warnings.Add("No matching email provider plugin is registered.");
            return new EmailListResult(messages, warnings, accounts, 0);
        }

        var providerTasks = targets.Select(provider => FetchProviderAsync(provider)).ToArray();
        var providerResults = await Task.WhenAll(providerTasks);

        foreach (var result in providerResults)
        {
            accounts.Add(result.Status);
            if (result.Warning is not null)
            {
                warnings.Add(result.Warning);
            }

            messages.AddRange(result.Messages);
        }

        var filteredCount = 0;
        IEnumerable<EmailMessageSummary> filteredMessages = messages;
        if (effectiveQuery.ExcludePromotions)
        {
            var kept = new List<EmailMessageSummary>(messages.Count);
            foreach (var message in messages)
            {
                if (IsLowPriorityCategory(message))
                {
                    filteredCount++;
                }
                else
                {
                    kept.Add(message);
                }
            }

            filteredMessages = kept;
        }

        var sorted = filteredMessages
            .OrderByDescending(item => item.ReceivedAtUtc ?? string.Empty, StringComparer.Ordinal)
            .Take(boundedMax)
            .ToArray();

        return new EmailListResult(sorted, warnings, accounts, filteredCount);

        async Task<(EmailAccountStatus Status, IReadOnlyList<EmailMessageSummary> Messages, string? Warning)> FetchProviderAsync(
            IEmailProviderClient provider)
        {
            var status = await provider.GetStatusAsync(userId, cancellationToken);
            if (!status.Configured)
            {
                return (
                    status,
                    Array.Empty<EmailMessageSummary>(),
                    $"{provider.Provider} is not connected yet. Connect it from the Desktop or Mobile Email panel.");
            }

            try
            {
                var items = await provider.ListMessagesAsync(userId, effectiveQuery, cancellationToken);
                var sanitized = items.Take(boundedMax).Select(SanitizeSummary).ToArray();
                return (status, sanitized, null);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                return (
                    status,
                    Array.Empty<EmailMessageSummary>(),
                    $"Failed to fetch messages from {provider.Provider}; check mailbox connection or reconnect.");
            }
        }
    }

    private static bool IsLowPriorityCategory(EmailMessageSummary message) =>
        message.Labels.Any(label =>
            string.Equals(label, "CATEGORY_PROMOTIONS", StringComparison.OrdinalIgnoreCase)
            || string.Equals(label, "CATEGORY_SOCIAL", StringComparison.OrdinalIgnoreCase));

    public async Task<EmailMessageDetail?> ReadEmailAsync(
        Guid userId,
        EmailProviderKind providerKind,
        string messageId,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(messageId) || messageId.Trim().Length > MaxMessageIdLength)
        {
            throw new ArgumentException("messageId must be a non-empty identifier of at most 256 characters.", nameof(messageId));
        }

        var provider = providers.FirstOrDefault(candidate => candidate.Provider == providerKind);
        if (provider is null)
        {
            return null;
        }

        var status = await provider.GetStatusAsync(userId, cancellationToken);
        if (!status.Configured)
        {
            return null;
        }

        var detail = await provider.GetMessageAsync(userId, messageId.Trim(), cancellationToken);
        return detail is null ? null : SanitizeDetail(detail);
    }

    public async Task<EmailMarkReadResult> MarkEmailsReadAsync(
        Guid userId,
        EmailProviderKind providerKind,
        IReadOnlyList<string> messageIds,
        CancellationToken cancellationToken)
    {
        var ids = (messageIds ?? Array.Empty<string>())
            .Where(id => !string.IsNullOrWhiteSpace(id) && id.Trim().Length <= MaxMessageIdLength)
            .Select(id => id.Trim())
            .Distinct(StringComparer.Ordinal)
            .Take(MaxProposedMessageIds)
            .ToArray();
        if (ids.Length == 0)
        {
            return new EmailMarkReadResult(providerKind, 0, 0, Array.Empty<string>());
        }

        var provider = providers.FirstOrDefault(candidate => candidate.Provider == providerKind);
        if (provider is null)
        {
            return new EmailMarkReadResult(
                providerKind,
                ids.Length,
                0,
                ids,
                $"No matching email provider plugin is registered for {providerKind}.");
        }

        var status = await provider.GetStatusAsync(userId, cancellationToken);
        if (!status.Configured)
        {
            return new EmailMarkReadResult(
                providerKind,
                ids.Length,
                0,
                ids,
                $"{providerKind} is not connected yet. Connect it from the Desktop or Mobile Email panel.");
        }

        try
        {
            return await provider.MarkMessagesReadAsync(userId, ids, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return new EmailMarkReadResult(
                providerKind,
                ids.Length,
                0,
                ids,
                $"Failed to mark messages as read in {providerKind}; check mailbox connection or reconnect.");
        }
    }

    public async Task<EmailBatchMarkReadResult> MarkMessagesReadAcrossProvidersAsync(
        Guid userId,
        IReadOnlyList<EmailMessageSummary> messages,
        CancellationToken cancellationToken)
    {
        var unreadGroups = (messages ?? Array.Empty<EmailMessageSummary>())
            .Where(message => !message.IsRead && !string.IsNullOrWhiteSpace(message.MessageId))
            .GroupBy(message => message.Provider)
            .ToArray();
        if (unreadGroups.Length == 0)
        {
            return new EmailBatchMarkReadResult(0, 0, Array.Empty<string>());
        }

        var tasks = unreadGroups
            .Select(group => MarkEmailsReadAsync(
                userId,
                group.Key,
                group.Select(item => item.MessageId).ToArray(),
                cancellationToken))
            .ToArray();
        var results = await Task.WhenAll(tasks);

        var requested = results.Sum(result => result.RequestedCount);
        var marked = results.Sum(result => result.MarkedCount);
        var warnings = results
            .Select(result => result.Warning)
            .Where(warning => !string.IsNullOrWhiteSpace(warning))
            .Select(warning => warning!)
            .ToArray();

        return new EmailBatchMarkReadResult(requested, marked, warnings);
    }

    public static EmailActionProposalResult ProposeAction(EmailProposedAction proposal)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        var actionType = proposal.ActionType?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!AllowedActionTypes.Contains(actionType))
        {
            return new EmailActionProposalResult(
                Accepted: false,
                RequiresApproval: true,
                Summary: string.Empty,
                Error: "Unsupported email action. Allowed actions: archive, mark_read, move_folder, apply_label, create_draft_reply.");
        }

        var ids = (proposal.MessageIds ?? Array.Empty<string>())
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .Distinct(StringComparer.Ordinal)
            .Take(MaxProposedMessageIds)
            .ToArray();
        if (ids.Length == 0)
        {
            return new EmailActionProposalResult(
                Accepted: false,
                RequiresApproval: true,
                Summary: string.Empty,
                Error: "At least one messageId is required.");
        }

        if (actionType is "move_folder" or "apply_label" && string.IsNullOrWhiteSpace(proposal.TargetFolderOrLabel))
        {
            return new EmailActionProposalResult(
                Accepted: false,
                RequiresApproval: true,
                Summary: string.Empty,
                Error: $"{actionType} requires targetFolderOrLabel.");
        }

        var targetSuffix = string.IsNullOrWhiteSpace(proposal.TargetFolderOrLabel)
            ? string.Empty
            : $" -> {Truncate(proposal.TargetFolderOrLabel.Trim(), 100)}";
        var summary = $"待确认外部邮件操作（未执行）：[{proposal.Provider}] {actionType}{targetSuffix}，涉及 {ids.Length} 封邮件。请用户确认后再执行写入。";

        return new EmailActionProposalResult(
            Accepted: true,
            RequiresApproval: true,
            Summary: summary);
    }

    public async Task<EmailActionExecutionResult> ExecuteApprovedActionAsync(
        Guid userId,
        EmailProposedAction action,
        CancellationToken cancellationToken)
    {
        var validation = ProposeAction(action);
        if (!validation.Accepted)
        {
            return new EmailActionExecutionResult(false, string.Empty, validation.Error);
        }

        var client = providers.FirstOrDefault(p => p.Provider == action.Provider);
        if (client is null)
        {
            return new EmailActionExecutionResult(false, string.Empty, $"No email provider registered for {action.Provider}.");
        }

        return await client.ExecuteActionAsync(userId, action, cancellationToken);
    }

    public static string SanitizeEmailText(string? raw, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var withoutScripts = ScriptStyleRegex().Replace(raw, " ");
        var withoutTags = HtmlTagRegex().Replace(withoutScripts, " ");
        var decoded = WebUtility.HtmlDecode(withoutTags);
        var collapsed = WhitespaceRegex().Replace(decoded, " ").Trim();
        return Truncate(collapsed, maxLength);
    }

    public static string SanitizeHeaderText(string? raw, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var collapsed = WhitespaceRegex().Replace(raw, " ").Trim();
        return Truncate(collapsed, maxLength);
    }

    private static EmailMessageSummary SanitizeSummary(EmailMessageSummary item) => item with
    {
        Subject = SanitizeHeaderText(item.Subject, 300),
        From = SanitizeHeaderText(item.From, 200),
        Snippet = SanitizeEmailText(item.Snippet, MaxSnippetLength),
        Labels = (item.Labels ?? Array.Empty<string>())
            .Where(label => !string.IsNullOrWhiteSpace(label))
            .Select(label => Truncate(label.Trim(), 64))
            .Take(10)
            .ToArray()
    };

    private static EmailMessageDetail SanitizeDetail(EmailMessageDetail item) => item with
    {
        Subject = SanitizeHeaderText(item.Subject, 300),
        From = SanitizeHeaderText(item.From, 200),
        To = (item.To ?? Array.Empty<string>())
            .Where(address => !string.IsNullOrWhiteSpace(address))
            .Select(address => SanitizeHeaderText(address, 200))
            .Take(20)
            .ToArray(),
        Labels = (item.Labels ?? Array.Empty<string>())
            .Where(label => !string.IsNullOrWhiteSpace(label))
            .Select(label => Truncate(label.Trim(), 64))
            .Take(10)
            .ToArray(),
        BodyText = SanitizeEmailText(item.BodyText, MaxBodyLength)
    };

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : $"{value[..maxLength]}…";

    [GeneratedRegex(@"<(script|style)\b[^>]*>[\s\S]*?</\1>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ScriptStyleRegex();

    [GeneratedRegex(@"<[^>]+>", RegexOptions.CultureInvariant)]
    private static partial Regex HtmlTagRegex();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceRegex();
}
