namespace Jarvis.Application.Email;

public enum EmailProviderKind
{
    Outlook,
    Gmail
}

public sealed record EmailAccountStatus(
    EmailProviderKind Provider,
    string AccountId,
    bool Configured,
    string? DisplayAddress = null,
    string? Detail = null);

public sealed record EmailSearchQuery(
    EmailProviderKind? Provider = null,
    string? Query = null,
    string? Folder = null,
    bool UnreadOnly = true,
    int MaxResults = 15,
    bool ExcludePromotions = false);

public sealed record EmailMessageSummary(
    EmailProviderKind Provider,
    string MessageId,
    string? ThreadId,
    string Subject,
    string From,
    string? ReceivedAtUtc,
    bool IsRead,
    IReadOnlyList<string> Labels,
    string Snippet);

public sealed record EmailMessageDetail(
    EmailProviderKind Provider,
    string MessageId,
    string? ThreadId,
    string Subject,
    string From,
    IReadOnlyList<string> To,
    string? ReceivedAtUtc,
    bool IsRead,
    IReadOnlyList<string> Labels,
    string BodyText);

public sealed record EmailListResult(
    IReadOnlyList<EmailMessageSummary> Messages,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<EmailAccountStatus>? Accounts = null,
    int FilteredLowPriorityCount = 0);

public sealed record EmailProposedAction(
    EmailProviderKind Provider,
    string ActionType,
    IReadOnlyList<string> MessageIds,
    string? TargetFolderOrLabel = null,
    string? DraftSubject = null,
    string? DraftBodyPreview = null,
    string Reason = "");

public sealed record EmailActionProposalResult(
    bool Accepted,
    bool RequiresApproval,
    string Summary,
    string? Error = null);

public sealed record EmailMarkReadResult(
    EmailProviderKind Provider,
    int RequestedCount,
    int MarkedCount,
    IReadOnlyList<string> FailedMessageIds,
    string? Warning = null);

public sealed record EmailBatchMarkReadResult(
    int RequestedCount,
    int MarkedCount,
    IReadOnlyList<string> Warnings);

public sealed record EmailActionExecutionResult(
    bool Succeeded,
    string Summary,
    string? Warning = null,
    string? CreatedDraftId = null);

/// <summary>
/// Provider-specific read connector for a configured mailbox (Outlook via Microsoft Graph or Gmail REST API).
/// Mutating mailbox operations must remain gated by explicit user approval rather than silent tool execution.
/// </summary>
public interface IEmailProviderClient
{
    EmailProviderKind Provider { get; }

    Task<EmailAccountStatus> GetStatusAsync(
        Guid userId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<EmailMessageSummary>> ListMessagesAsync(
        Guid userId,
        EmailSearchQuery query,
        CancellationToken cancellationToken);

    Task<EmailMessageDetail?> GetMessageAsync(
        Guid userId,
        string messageId,
        CancellationToken cancellationToken);

    Task<EmailMarkReadResult> MarkMessagesReadAsync(
        Guid userId,
        IReadOnlyList<string> messageIds,
        CancellationToken cancellationToken);

    Task<EmailActionExecutionResult> ExecuteActionAsync(
        Guid userId,
        EmailProposedAction action,
        CancellationToken cancellationToken) =>
        Task.FromResult(new EmailActionExecutionResult(false, string.Empty, "ExecuteActionAsync is not implemented for this provider."));
}
