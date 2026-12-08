using System.ComponentModel;
using System.Text.Json;
using Jarvis.Application.Actions;
using Jarvis.Application.Skills;
using Jarvis.Contracts;
using Jarvis.Domain.Skills;
using Jarvis.Infrastructure.Actions;
using Microsoft.Extensions.AI;

namespace Jarvis.Infrastructure.Agent.Plugins;

public sealed class SkillToolsPlugin(
    SkillService skillService,
    SecretVaultService secretVaultService,
    ExternalActionService actionService) : IAgentToolPlugin
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public string Name => "skills";

    public IReadOnlyList<AITool> CreateTools(JarvisAgentTurnContext context)
    {
        var listSkills = AIFunctionFactory.Create(
            async (CancellationToken cancellationToken) =>
            {
                var list = await skillService.ListAsync(context.Request.UserId, cancellationToken);
                var items = list.Items.Select(s => new
                {
                    s.Id,
                    s.Slug,
                    s.Title,
                    s.Description,
                    s.RuntimeKind,
                    s.RequiredSecrets,
                    s.TrustMode,
                    s.Enabled,
                    s.LastRunAtMs,
                    s.LastRunError
                });
                context.RecordAction(new TextAgentActionResult("list_skills", true, Detail: $"Listed {list.Items.Count} skills."));
                return JsonSerializer.Serialize(new { items }, JsonOptions);
            },
            name: "list_skills",
            description: "List all user-installed or agent-created reusable skills.");

        var readSkill = AIFunctionFactory.Create(
            async (
                [Description("The skill slug to read full instructions and script for.")] string slug,
                CancellationToken cancellationToken) =>
            {
                var skill = await skillService.FindBySlugAsync(context.Request.UserId, slug, cancellationToken);
                if (skill is null)
                {
                    context.RecordAction(new TextAgentActionResult("read_skill", false, Detail: $"Skill '{slug}' not found."));
                    return JsonSerializer.Serialize(new { found = false, error = $"Skill '{slug}' was not found." }, JsonOptions);
                }

                context.RecordAction(new TextAgentActionResult("read_skill", true, Detail: $"Read skill '{skill.Slug}'."));
                return JsonSerializer.Serialize(new
                {
                    found = true,
                    skill = SkillService.MapToResponse(skill)
                }, JsonOptions);
            },
            name: "read_skill",
            description: "Read full instructionsMarkdown and scriptContent of a saved skill by slug.");

        var saveSkill = AIFunctionFactory.Create(
            async (
                [Description("Unique lowercase slug (e.g. 'invoice-summary', 2-64 chars: a-z, 0-9, -, _).")] string slug,
                [Description("Human-readable title.")] string title,
                [Description("Short summary of what the skill does and when to use it.")] string description,
                [Description("Markdown instructions explaining usage, inputs, and outputs.")] string instructionsMarkdown,
                [Description("Script runtime: 'none', 'python3', 'node', or 'bash'.")] string runtimeKind = "none",
                [Description("Optional script source code when runtimeKind is python3, node, or bash.")] string? scriptContent = null,
                [Description("Optional list of secret names from the Secret Vault (e.g. ['GITHUB_TOKEN']) injected as env vars.")] string[]? requiredSecrets = null,
                [Description("Whether the skill is enabled.")] bool enabled = true,
                CancellationToken cancellationToken = default) =>
            {
                var op = await skillService.SaveFromAgentAsync(
                    context.Request.UserId,
                    new UpsertSkillRequest(
                        Slug: slug,
                        Title: title,
                        Description: description,
                        InstructionsMarkdown: instructionsMarkdown,
                        RuntimeKind: runtimeKind,
                        ScriptContent: scriptContent,
                        RequiredSecrets: requiredSecrets,
                        Enabled: enabled),
                    cancellationToken);

                if (op.Status != SkillOperationStatus.Succeeded || op.Value is null)
                {
                    context.RecordAction(new TextAgentActionResult("save_skill", false, Detail: op.Detail));
                    return JsonSerializer.Serialize(new { saved = false, error = op.Detail }, JsonOptions);
                }

                context.RecordAction(new TextAgentActionResult("save_skill", true, Detail: $"Saved skill '{op.Value.Slug}' ({op.Value.TrustMode})."));
                return JsonSerializer.Serialize(new
                {
                    saved = true,
                    skill = new
                    {
                        op.Value.Id,
                        op.Value.Slug,
                        op.Value.Title,
                        op.Value.RuntimeKind,
                        op.Value.TrustMode,
                        op.Value.RequiredSecrets
                    }
                }, JsonOptions);
            },
            name: "save_skill",
            description: "Create or update a reusable skill with instructions and an optional Python/Node/Bash script.");

        var runSkill = AIFunctionFactory.Create(
            async (
                [Description("Slug of the saved skill to execute.")] string slug,
                [Description("Optional JSON string passed via stdin and JARVIS_SKILL_ARGS env var.")] string? argumentsJson = null,
                [Description("Optional working directory path.")] string? workingDirectory = null,
                CancellationToken cancellationToken = default) =>
            {
                var skill = await skillService.FindBySlugAsync(context.Request.UserId, slug, cancellationToken);
                if (skill is null)
                {
                    context.RecordAction(new TextAgentActionResult("run_skill", false, Detail: $"Skill '{slug}' not found."));
                    return JsonSerializer.Serialize(new { executed = false, error = $"Skill '{slug}' was not found." }, JsonOptions);
                }

                if (!skill.Enabled)
                {
                    context.RecordAction(new TextAgentActionResult("run_skill", false, Detail: $"Skill '{slug}' is disabled."));
                    return JsonSerializer.Serialize(new { executed = false, error = $"Skill '{slug}' is currently disabled." }, JsonOptions);
                }

                if (skill.RuntimeKind == SkillRuntimeKind.None || string.IsNullOrWhiteSpace(skill.ScriptContent))
                {
                    context.RecordAction(new TextAgentActionResult("run_skill", false, Detail: $"Skill '{slug}' has no script."));
                    return JsonSerializer.Serialize(new { executed = false, error = $"Skill '{slug}' has no executable script; follow its instructionsMarkdown directly." }, JsonOptions);
                }

                if (skill.TrustMode == SkillTrustMode.TrustedAutoRun)
                {
                    var runOp = await skillService.RunDirectAsync(
                        context.Request.UserId,
                        skill.Id,
                        new RunSkillRequest(argumentsJson, workingDirectory),
                        cancellationToken);
                    if (runOp.Status != SkillOperationStatus.Succeeded || runOp.Value is null)
                    {
                        context.RecordAction(new TextAgentActionResult("run_skill", false, Detail: runOp.Detail));
                        return JsonSerializer.Serialize(new { executed = false, error = runOp.Detail }, JsonOptions);
                    }

                    context.RecordAction(new TextAgentActionResult("run_skill", runOp.Value.Succeeded, Detail: $"Ran trusted skill '{skill.Slug}' (exit {runOp.Value.ExitCode})."));
                    return JsonSerializer.Serialize(new
                    {
                        executed = true,
                        approvalRequired = false,
                        result = runOp.Value
                    }, JsonOptions);
                }

                var payloadJson = JsonSerializer.Serialize(
                    new SkillRunActionPayload(skill.Id, skill.Slug, argumentsJson, workingDirectory),
                    JsonOptions);
                var proposal = await actionService.CreateProposalAsync(
                    context.Request.UserId,
                    context.Request.ConversationId,
                    "skill.run",
                    $"skill:{skill.Slug}",
                    $"运行技能「{skill.Title}」({SkillService.FormatRuntimeKind(skill.RuntimeKind)})",
                    payloadJson,
                    context.Request.TurnIdempotencyKey,
                    cancellationToken);

                context.RecordAction(new TextAgentActionResult("run_skill", true, Detail: $"Proposed skill.run {proposal.Id:D} for '{skill.Slug}'."));
                return JsonSerializer.Serialize(new
                {
                    executed = false,
                    approvalRequired = true,
                    actionId = proposal.Id,
                    status = proposal.Status,
                    message = $"Skill '{skill.Slug}' requires user approval before running. Present the pending action to the user."
                }, JsonOptions);
            },
            name: "run_skill",
            description: "Run an executable skill. Trusted skills run immediately; untrusted skills create an approval proposal.");

        var proposeScriptRun = AIFunctionFactory.Create(
            async (
                [Description("Runtime: 'python3', 'node', or 'bash'.")] string runtimeKind,
                [Description("Complete script source code to execute once approved.")] string scriptContent,
                [Description("Short summary explaining to the user what this script will do.")] string summary,
                [Description("Optional JSON string passed via stdin and JARVIS_SKILL_ARGS.")] string? argumentsJson = null,
                [Description("Optional working directory path.")] string? workingDirectory = null,
                [Description("Optional secret names from the Secret Vault to inject as environment variables.")] string[]? requiredSecrets = null,
                CancellationToken cancellationToken = default) =>
            {
                if (!SkillService.TryParseRuntimeKind(runtimeKind, out var parsedRuntime) || parsedRuntime == SkillRuntimeKind.None)
                {
                    context.RecordAction(new TextAgentActionResult("propose_script_run", false, Detail: "Invalid script runtime."));
                    return JsonSerializer.Serialize(new { proposed = false, error = "runtimeKind must be 'python3', 'node', or 'bash'." }, JsonOptions);
                }

                if (string.IsNullOrWhiteSpace(scriptContent) || scriptContent.Length > SkillService.MaxScriptLength)
                {
                    context.RecordAction(new TextAgentActionResult("propose_script_run", false, Detail: "Invalid script content."));
                    return JsonSerializer.Serialize(new { proposed = false, error = "scriptContent is required and must fit within size limits." }, JsonOptions);
                }

                var normalizedSecrets = (requiredSecrets ?? [])
                    .Where(SecretVaultService.IsValidSecretName)
                    .Select(s => s.Trim())
                    .Distinct(StringComparer.Ordinal)
                    .ToArray();

                var payloadJson = JsonSerializer.Serialize(
                    new AdHocScriptActionPayload(
                        SkillService.FormatRuntimeKind(parsedRuntime),
                        scriptContent,
                        argumentsJson,
                        workingDirectory,
                        normalizedSecrets),
                    JsonOptions);
                var cleanSummary = string.IsNullOrWhiteSpace(summary)
                    ? $"运行临时 {runtimeKind} 脚本"
                    : summary.Trim();

                var proposal = await actionService.CreateProposalAsync(
                    context.Request.UserId,
                    context.Request.ConversationId,
                    "script.run",
                    $"script:{SkillService.FormatRuntimeKind(parsedRuntime)}",
                    cleanSummary,
                    payloadJson,
                    context.Request.TurnIdempotencyKey,
                    cancellationToken);

                context.RecordAction(new TextAgentActionResult("propose_script_run", true, Detail: $"Proposed script.run {proposal.Id:D}."));
                return JsonSerializer.Serialize(new
                {
                    proposed = true,
                    approvalRequired = true,
                    actionId = proposal.Id,
                    status = proposal.Status,
                    summary = cleanSummary
                }, JsonOptions);
            },
            name: "propose_script_run",
            description: "Propose a one-off Python3, Node, or Bash script for user approval before execution.");

        var listAvailableSecrets = AIFunctionFactory.Create(
            async (CancellationToken cancellationToken) =>
            {
                var list = await secretVaultService.ListAsync(context.Request.UserId, cancellationToken);
                context.RecordAction(new TextAgentActionResult("list_available_secrets", true, Detail: $"Listed {list.Items.Count} secret names."));
                return JsonSerializer.Serialize(new { items = list.Items }, JsonOptions);
            },
            name: "list_available_secrets",
            description: "List secret names and descriptions stored in the encrypted Secret Vault (never returns secret values).");

        var proposeMcpServer = AIFunctionFactory.Create(
            async (
                [Description("Unique server name (letters, digits, '-', '_').")] string name,
                [Description("Transport kind: 'stdio' or 'http'.")] string transport,
                [Description("Short summary of what this MCP server adds.")] string summary,
                [Description("For stdio: executable command (e.g. 'npx', 'uvx', 'node').")] string? command = null,
                [Description("For stdio: command arguments array.")] string[]? args = null,
                [Description("For http: MCP HTTP endpoint URL.")] string? endpointUrl = null,
                [Description("Tool policy: 'readOnlyAutoApprove' (recommended) or 'allowAll'.")] string toolPolicy = "readOnlyAutoApprove",
                CancellationToken cancellationToken = default) =>
            {
                var request = new UpsertMcpServerRequest(
                    Name: name,
                    Transport: transport,
                    Enabled: true,
                    Command: command,
                    Args: args,
                    EndpointUrl: endpointUrl,
                    ToolPolicy: toolPolicy,
                    TimeoutSeconds: 30);
                var payloadJson = JsonSerializer.Serialize(request, JsonOptions);
                var cleanSummary = string.IsNullOrWhiteSpace(summary)
                    ? $"安装 MCP 服务「{name}」({transport})"
                    : summary.Trim();

                var proposal = await actionService.CreateProposalAsync(
                    context.Request.UserId,
                    context.Request.ConversationId,
                    "mcp.install_server",
                    $"mcp:{name.Trim()}",
                    cleanSummary,
                    payloadJson,
                    context.Request.TurnIdempotencyKey,
                    cancellationToken);

                context.RecordAction(new TextAgentActionResult("propose_mcp_server", true, Detail: $"Proposed mcp.install_server {proposal.Id:D}."));
                return JsonSerializer.Serialize(new
                {
                    proposed = true,
                    approvalRequired = true,
                    actionId = proposal.Id,
                    status = proposal.Status,
                    summary = cleanSummary
                }, JsonOptions);
            },
            name: "propose_mcp_server",
            description: "Propose installing a local stdio or remote HTTP MCP server so Jarvis gains new external tools once approved.");

        return
        [
            listSkills,
            readSkill,
            saveSkill,
            runSkill,
            proposeScriptRun,
            listAvailableSecrets,
            proposeMcpServer
        ];
    }
}
