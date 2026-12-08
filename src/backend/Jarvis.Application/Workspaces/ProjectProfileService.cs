using Jarvis.Contracts;
using Jarvis.Domain.Workspaces;

namespace Jarvis.Application.Workspaces;

public enum ProjectProfileOperationStatus
{
    Succeeded,
    NotFound,
    Conflict,
    Invalid
}

public sealed record ProjectProfileOperation<T>(
    ProjectProfileOperationStatus Status,
    T? Value = default,
    string? Detail = null);

public sealed class ProjectProfileService(
    IProjectProfileStore store,
    TimeProvider timeProvider)
{
    public async Task<ProjectProfileListResponse> ListAsync(Guid userId, CancellationToken cancellationToken)
    {
        var items = await store.ListAsync(userId, cancellationToken);
        return new ProjectProfileListResponse(items.Select(MapToResponse).ToArray());
    }

    public async Task<ProjectProfile?> ResolveByNameAsync(
        Guid userId,
        string? projectName,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(projectName))
        {
            return null;
        }

        var trimmed = projectName.Trim();
        var items = await store.ListAsync(userId, cancellationToken);
        return items.FirstOrDefault(p => string.Equals(p.Name, trimmed, StringComparison.OrdinalIgnoreCase));
    }

    public async Task<ProjectProfileOperation<ProjectProfileResponse>> CreateAsync(
        Guid userId,
        UpsertProjectProfileRequest? request,
        CancellationToken cancellationToken)
    {
        if (!TryValidateRequest(request, out var normalized, out var error))
        {
            return new(ProjectProfileOperationStatus.Invalid, Detail: error);
        }

        var existing = await store.FindByNameAsync(userId, normalized.Name, cancellationToken);
        if (existing is not null)
        {
            return new(ProjectProfileOperationStatus.Conflict, Detail: $"A project profile named '{normalized.Name}' already exists.");
        }

        var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        var id = Guid.CreateVersion7();
        if (normalized.IsDefault)
        {
            await store.ClearDefaultsAsync(userId, exceptProfileId: null, nowMs, cancellationToken);
        }

        var profile = ProjectProfile.Create(
            id,
            userId,
            normalized.Name,
            normalized.RootPath,
            normalized.Description,
            normalized.AllowWriteFiles,
            normalized.AllowRunCommands,
            normalized.AllowNetwork,
            normalized.IsDefault,
            nowMs);

        await store.AddAsync(profile, cancellationToken);
        return new(ProjectProfileOperationStatus.Succeeded, MapToResponse(profile));
    }

    public async Task<ProjectProfileOperation<ProjectProfileResponse>> UpdateAsync(
        Guid userId,
        Guid profileId,
        UpsertProjectProfileRequest? request,
        CancellationToken cancellationToken)
    {
        if (profileId == Guid.Empty)
        {
            return new(ProjectProfileOperationStatus.NotFound, Detail: "Project profile was not found.");
        }

        if (!TryValidateRequest(request, out var normalized, out var error))
        {
            return new(ProjectProfileOperationStatus.Invalid, Detail: error);
        }

        var existing = await store.GetAsync(userId, profileId, cancellationToken);
        if (existing is null)
        {
            return new(ProjectProfileOperationStatus.NotFound, Detail: "Project profile was not found.");
        }

        var duplicate = await store.FindByNameAsync(userId, normalized.Name, cancellationToken);
        if (duplicate is not null && duplicate.Id != existing.Id)
        {
            return new(ProjectProfileOperationStatus.Conflict, Detail: $"A project profile named '{normalized.Name}' already exists.");
        }

        var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        if (normalized.IsDefault)
        {
            await store.ClearDefaultsAsync(userId, existing.Id, nowMs, cancellationToken);
        }

        existing.Update(
            normalized.Name,
            normalized.RootPath,
            normalized.Description,
            normalized.AllowWriteFiles,
            normalized.AllowRunCommands,
            normalized.AllowNetwork,
            normalized.IsDefault,
            nowMs);

        await store.UpdateAsync(existing, cancellationToken);
        return new(ProjectProfileOperationStatus.Succeeded, MapToResponse(existing));
    }

    public Task<bool> DeleteAsync(Guid userId, Guid profileId, CancellationToken cancellationToken) =>
        profileId == Guid.Empty
            ? Task.FromResult(false)
            : store.DeleteAsync(userId, profileId, cancellationToken);

    internal static ProjectProfileResponse MapToResponse(ProjectProfile profile) => new(
        Id: profile.Id,
        Name: profile.Name,
        RootPath: profile.RootPath,
        Description: profile.Description,
        AllowWriteFiles: profile.AllowWriteFiles,
        AllowRunCommands: profile.AllowRunCommands,
        AllowNetwork: profile.AllowNetwork,
        IsDefault: profile.IsDefault,
        CreatedAtMs: profile.CreatedAtMs,
        UpdatedAtMs: profile.UpdatedAtMs);

    private static bool TryValidateRequest(
        UpsertProjectProfileRequest? request,
        out UpsertProjectProfileRequest normalized,
        out string error)
    {
        normalized = null!;
        error = string.Empty;
        if (request is null)
        {
            error = "Request body is required.";
            return false;
        }

        var name = request.Name?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(name) || name.Length > 64)
        {
            error = "Name is required and must be at most 64 characters.";
            return false;
        }

        var rootPath = request.RootPath?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(rootPath) || rootPath.Length > 1_000 || !Path.IsPathFullyQualified(rootPath))
        {
            error = "RootPath must be a non-empty absolute path of at most 1000 characters.";
            return false;
        }

        normalized = request with
        {
            Name = name,
            RootPath = rootPath,
            Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim()
        };
        return true;
    }
}
