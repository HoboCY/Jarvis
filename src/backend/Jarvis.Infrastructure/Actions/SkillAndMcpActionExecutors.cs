using System.Text.Json;
using Jarvis.Application.Actions;
using Jarvis.Application.Mcp;
using Jarvis.Application.Skills;
using Jarvis.Contracts;
using Jarvis.Domain.Actions;

namespace Jarvis.Infrastructure.Actions;

public sealed record SkillRunActionPayload(
    Guid SkillId,
    string Slug,
    string? ArgumentsJson = null,
    string? WorkingDirectory = null);

public sealed record AdHocScriptActionPayload(
    string RuntimeKind,
    string ScriptContent,
    string? ArgumentsJson = null,
    string? WorkingDirectory = null,
    string[]? RequiredSecrets = null);

public sealed class SkillRunExternalActionExecutor(SkillService skillService) : IExternalActionExecutor
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public bool CanExecute(string actionKind) =>
        string.Equals(actionKind, "skill.run", StringComparison.OrdinalIgnoreCase);

    public async Task<ExternalActionExecutionResult> ExecuteAsync(
        ExternalActionProposal proposal,
        CancellationToken cancellationToken)
    {
        SkillRunActionPayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<SkillRunActionPayload>(proposal.PayloadJson, JsonOptions);
        }
        catch (JsonException ex)
        {
            return new ExternalActionExecutionResult(false, string.Empty, $"Invalid skill.run payload: {ex.Message}");
        }

        if (payload is null || payload.SkillId == Guid.Empty)
        {
            return new ExternalActionExecutionResult(false, string.Empty, "SkillId is required.");
        }

        var op = await skillService.RunDirectAsync(
            proposal.UserId,
            payload.SkillId,
            new RunSkillRequest(payload.ArgumentsJson, payload.WorkingDirectory),
            cancellationToken);
        if (op.Status != SkillOperationStatus.Succeeded || op.Value is null)
        {
            return new ExternalActionExecutionResult(false, string.Empty, op.Detail ?? "Skill execution failed.");
        }

        var run = op.Value;
        var summary = string.IsNullOrWhiteSpace(run.Stdout)
            ? $"Skill '{payload.Slug}' exited with {run.ExitCode} in {run.DurationMs}ms."
            : run.Stdout;
        return new ExternalActionExecutionResult(
            run.Succeeded,
            summary,
            run.Succeeded ? null : (run.Error ?? run.Stderr));
    }
}

public sealed class AdHocScriptExternalActionExecutor(SkillService skillService) : IExternalActionExecutor
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public bool CanExecute(string actionKind) =>
        string.Equals(actionKind, "script.run", StringComparison.OrdinalIgnoreCase);

    public async Task<ExternalActionExecutionResult> ExecuteAsync(
        ExternalActionProposal proposal,
        CancellationToken cancellationToken)
    {
        AdHocScriptActionPayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<AdHocScriptActionPayload>(proposal.PayloadJson, JsonOptions);
        }
        catch (JsonException ex)
        {
            return new ExternalActionExecutionResult(false, string.Empty, $"Invalid script.run payload: {ex.Message}");
        }

        if (payload is null || !SkillService.TryParseRuntimeKind(payload.RuntimeKind, out var runtimeKind))
        {
            return new ExternalActionExecutionResult(false, string.Empty, "Unsupported or missing script runtime.");
        }

        var run = await skillService.RunAdHocApprovedAsync(
            proposal.UserId,
            runtimeKind,
            payload.ScriptContent,
            payload.ArgumentsJson,
            payload.WorkingDirectory,
            payload.RequiredSecrets ?? [],
            cancellationToken);
        var summary = string.IsNullOrWhiteSpace(run.Stdout)
            ? $"Script ({payload.RuntimeKind}) exited with {run.ExitCode} in {run.DurationMs}ms."
            : run.Stdout;
        return new ExternalActionExecutionResult(
            run.Succeeded,
            summary,
            run.Succeeded ? null : (run.Error ?? run.Stderr));
    }
}

public sealed class McpInstallExternalActionExecutor(McpServerService mcpServerService) : IExternalActionExecutor
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public bool CanExecute(string actionKind) =>
        string.Equals(actionKind, "mcp.install_server", StringComparison.OrdinalIgnoreCase);

    public async Task<ExternalActionExecutionResult> ExecuteAsync(
        ExternalActionProposal proposal,
        CancellationToken cancellationToken)
    {
        UpsertMcpServerRequest? request;
        try
        {
            request = JsonSerializer.Deserialize<UpsertMcpServerRequest>(proposal.PayloadJson, JsonOptions);
        }
        catch (JsonException ex)
        {
            return new ExternalActionExecutionResult(false, string.Empty, $"Invalid mcp.install_server payload: {ex.Message}");
        }

        if (request is null)
        {
            return new ExternalActionExecutionResult(false, string.Empty, "MCP server installation payload is empty.");
        }

        var created = await mcpServerService.CreateAsync(proposal.UserId, request, cancellationToken);
        if (created.Status != McpOperationStatus.Succeeded || created.Value is null)
        {
            return new ExternalActionExecutionResult(false, string.Empty, created.Detail ?? "Failed to install MCP server.");
        }

        return new ExternalActionExecutionResult(
            true,
            $"Installed MCP server '{created.Value.Name}' ({created.Value.Transport}).",
            null);
    }
}
