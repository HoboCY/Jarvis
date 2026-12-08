namespace Jarvis.Contracts;

public sealed record ExternalActionResponse(
    Guid Id,
    Guid? ConversationId,
    string ActionKind,
    string Provider,
    string Summary,
    string Status,
    string? ResultSummary,
    string? ErrorMessage,
    long CreatedAtMs,
    long UpdatedAtMs,
    long? DecidedAtMs,
    long? ExecutedAtMs,
    string? PayloadJson = null);

public sealed record ExternalActionListResponse(IReadOnlyList<ExternalActionResponse> Items);

public sealed record ApproveExternalActionRequest(bool TrustSkill = false);
