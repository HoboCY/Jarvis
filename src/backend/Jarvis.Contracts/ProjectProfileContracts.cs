namespace Jarvis.Contracts;

public sealed record ProjectProfileResponse(
    Guid Id,
    string Name,
    string RootPath,
    string? Description,
    bool AllowWriteFiles,
    bool AllowRunCommands,
    bool AllowNetwork,
    bool IsDefault,
    long CreatedAtMs,
    long UpdatedAtMs);

public sealed record ProjectProfileListResponse(IReadOnlyList<ProjectProfileResponse> Items);

public sealed record UpsertProjectProfileRequest(
    string Name,
    string RootPath,
    string? Description = null,
    bool AllowWriteFiles = false,
    bool AllowRunCommands = false,
    bool AllowNetwork = false,
    bool IsDefault = false);
