using System.Text.Json;
using Jarvis.Application.Actions;
using Jarvis.Application.Conversations;
using Jarvis.Application.Skills;
using Jarvis.Contracts;
using Jarvis.Domain.Actions;
using Jarvis.Domain.Notifications;
using Jarvis.Domain.Skills;
using Jarvis.Infrastructure.Actions;
using Jarvis.Infrastructure.Agent;
using Jarvis.Infrastructure.Agent.Plugins;
using Jarvis.Infrastructure.Skills;
using Microsoft.Extensions.AI;
using Xunit;

namespace Jarvis.Infrastructure.Tests;

public sealed class SkillRunnerAndMcpStdioTests
{
    [Fact]
    public async Task ProcessSkillScriptRunnerExecutesBashScriptWithEnvAndStdinArgs()
    {
        var runner = new ProcessSkillScriptRunner();
        var result = await runner.RunAsync(
            new SkillScriptRunRequest(
                SkillRuntimeKind.Bash,
                "read -r stdin_val || true\necho \"env=$TEST_SECRET args=$JARVIS_SKILL_ARGS stdin=$stdin_val\"",
                "{\"ok\":true}",
                WorkingDirectory: null,
                EnvironmentVariables: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["TEST_SECRET"] = "val123"
                },
                TimeoutSeconds: 15),
            CancellationToken.None);

        Assert.True(result.Succeeded, result.Error ?? result.Stderr);
        Assert.Equal(0, result.ExitCode);
        Assert.Contains("env=val123", result.Stdout);
        Assert.Contains("args={\"ok\":true}", result.Stdout);
        Assert.Contains("stdin={\"ok\":true}", result.Stdout);
    }

    [Fact]
    public async Task SkillToolsPluginRequiresApprovalForUntrustedSkillAndRunsTrustedSkillDirectly()
    {
        var userId = Guid.CreateVersion7();
        var skillStore = new InMemorySkillStore();
        var secretStore = new EmptySecretStore();
        var vault = new SecretVaultService(secretStore, new NoopProtector(), TimeProvider.System);
        var runner = new ProcessSkillScriptRunner();
        var skillService = new SkillService(skillStore, vault, runner, TimeProvider.System);
        var actionStore = new CapturingActionStore();
        var actionService = new ExternalActionService(actionStore, [], TimeProvider.System);

        var plugin = new SkillToolsPlugin(skillService, vault, actionService);
        var context = new JarvisAgentTurnContext(new TextAgentRuntimeRequest(
            UserId: userId,
            ConversationId: Guid.CreateVersion7(),
            UserMessageId: Guid.CreateVersion7(),
            TurnIdempotencyKey: "turn-skill-1",
            UserText: "Run hello skill",
            SystemInstructions: "Sys",
            HistoryMessages: [],
            PreferredDeviceId: null,
            AllowedRoots: [],
            AllowWriteFiles: false,
            AllowRunCommands: false,
            AllowNetwork: false));

        var tools = plugin.CreateTools(context);
        var saveTool = Assert.IsType<AIFunction>(tools.Single(t => t.Name == "save_skill"), exactMatch: false);
        var runTool = Assert.IsType<AIFunction>(tools.Single(t => t.Name == "run_skill"), exactMatch: false);

        var saveRaw = await saveTool.InvokeAsync(
            new AIFunctionArguments(new Dictionary<string, object?>
            {
                ["slug"] = "echo-hello",
                ["title"] = "Echo Hello",
                ["description"] = "Prints hello",
                ["instructionsMarkdown"] = "Echo hello",
                ["runtimeKind"] = "bash",
                ["scriptContent"] = "echo \"hello-from-skill\""
            }),
            CancellationToken.None);
        var saveJson = saveRaw is JsonElement elSave ? elSave.GetString() : saveRaw?.ToString();
        using (var saveDoc = JsonDocument.Parse(saveJson!))
        {
            Assert.True(saveDoc.RootElement.GetProperty("saved").GetBoolean());
            Assert.Equal("requireApproval", saveDoc.RootElement.GetProperty("skill").GetProperty("trustMode").GetString());
        }

        // Untrusted skill must create an ExternalActionProposal instead of executing.
        var untrustedRunRaw = await runTool.InvokeAsync(
            new AIFunctionArguments(new Dictionary<string, object?> { ["slug"] = "echo-hello" }),
            CancellationToken.None);
        var untrustedRunJson = untrustedRunRaw is JsonElement elRun1 ? elRun1.GetString() : untrustedRunRaw?.ToString();
        using (var runDoc = JsonDocument.Parse(untrustedRunJson!))
        {
            Assert.False(runDoc.RootElement.GetProperty("executed").GetBoolean());
            Assert.True(runDoc.RootElement.GetProperty("approvalRequired").GetBoolean());
        }
        Assert.Single(actionStore.Proposals);
        Assert.Equal("skill.run", actionStore.Proposals[0].ActionKind);

        // Mark skill trusted and run again -> executes immediately.
        var savedEntity = await skillStore.FindBySlugAsync(userId, "echo-hello", CancellationToken.None);
        savedEntity!.SetTrustMode(SkillTrustMode.TrustedAutoRun, 9_999);

        var trustedRunRaw = await runTool.InvokeAsync(
            new AIFunctionArguments(new Dictionary<string, object?> { ["slug"] = "echo-hello" }),
            CancellationToken.None);
        var trustedRunJson = trustedRunRaw is JsonElement elRun2 ? elRun2.GetString() : trustedRunRaw?.ToString();
        using (var trustedDoc = JsonDocument.Parse(trustedRunJson!))
        {
            Assert.True(trustedDoc.RootElement.GetProperty("executed").GetBoolean());
            Assert.False(trustedDoc.RootElement.GetProperty("approvalRequired").GetBoolean());
            Assert.Contains("hello-from-skill", trustedDoc.RootElement.GetProperty("result").GetProperty("stdout").GetString());
        }
    }

    [Fact]
    public async Task ActionToolsPluginApprovePendingActionWithTrustSkillPromotesSkillInFollowUpTurn()
    {
        var userId = Guid.CreateVersion7();
        var skillStore = new InMemorySkillStore();
        var vault = new SecretVaultService(new EmptySecretStore(), new NoopProtector(), TimeProvider.System);
        var runner = new ProcessSkillScriptRunner();
        var skillService = new SkillService(skillStore, vault, runner, TimeProvider.System);

        var created = await skillService.SaveFromAgentAsync(
            userId,
            new UpsertSkillRequest("voice-trust-test", "Voice Trust", "Test", "Run", "bash", "echo 'trusted-via-voice'"),
            CancellationToken.None);
        var skillId = created.Value!.Id;

        var actionStore = new CapturingActionStore();
        var actionService = new ExternalActionService(
            actionStore,
            [new SkillRunExternalActionExecutor(skillService)],
            TimeProvider.System,
            skillService);

        var proposal = await actionService.CreateProposalAsync(
            userId,
            null,
            "skill.run",
            "skill:voice-trust-test",
            "Run voice-trust-test",
            JsonSerializer.Serialize(new { skillId, slug = "voice-trust-test" }),
            "turn-proposal",
            CancellationToken.None);

        var actionPlugin = new ActionToolsPlugin(actionService);
        var followUpContext = new JarvisAgentTurnContext(new TextAgentRuntimeRequest(
            UserId: userId,
            ConversationId: Guid.CreateVersion7(),
            UserMessageId: Guid.CreateVersion7(),
            TurnIdempotencyKey: "turn-approve",
            UserText: "批准并信任这个技能",
            SystemInstructions: "Sys",
            HistoryMessages: [],
            PreferredDeviceId: null,
            AllowedRoots: [],
            AllowWriteFiles: false,
            AllowRunCommands: false,
            AllowNetwork: false));

        var approveTool = Assert.IsType<AIFunction>(
            actionPlugin.CreateTools(followUpContext).Single(t => t.Name == "approve_pending_action"),
            exactMatch: false);

        var raw = await approveTool.InvokeAsync(
            new AIFunctionArguments(new Dictionary<string, object?>
            {
                ["actionId"] = proposal.Id.ToString("D"),
                ["trustSkill"] = true
            }),
            CancellationToken.None);
        var json = raw is JsonElement el ? el.GetString() : raw?.ToString();
        using var doc = JsonDocument.Parse(json!);
        Assert.True(doc.RootElement.GetProperty("executed").GetBoolean());

        var updatedSkill = await skillStore.GetAsync(userId, skillId, CancellationToken.None);
        Assert.Equal(SkillTrustMode.TrustedAutoRun, updatedSkill!.TrustMode);
    }

    private sealed class NoopProtector : ISkillSecretProtector
    {
        public string Protect(string plaintext) => plaintext;
        public string? Unprotect(string? protectedText) => protectedText;
    }

    private sealed class EmptySecretStore : IUserSecretStore
    {
        public Task<IReadOnlyList<UserSecret>> ListAsync(Guid userId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<UserSecret>>([]);
        public Task<UserSecret?> FindByNameAsync(Guid userId, string name, CancellationToken cancellationToken) => Task.FromResult<UserSecret?>(null);
        public Task<IReadOnlyList<UserSecret>> GetManyByNamesAsync(Guid userId, IReadOnlyList<string> names, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<UserSecret>>([]);
        public Task AddAsync(UserSecret secret, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task UpdateAsync(UserSecret secret, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<bool> DeleteAsync(Guid userId, string name, CancellationToken cancellationToken) => Task.FromResult(false);
    }

    private sealed class InMemorySkillStore : ISkillStore
    {
        private readonly List<AgentSkill> items = [];

        public Task<IReadOnlyList<AgentSkill>> ListAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<AgentSkill>>(items.Where(x => x.UserId == userId).ToArray());
        public Task<AgentSkill?> GetAsync(Guid userId, Guid skillId, CancellationToken cancellationToken) =>
            Task.FromResult(items.FirstOrDefault(x => x.UserId == userId && x.Id == skillId));
        public Task<AgentSkill?> FindBySlugAsync(Guid userId, string slug, CancellationToken cancellationToken) =>
            Task.FromResult(items.FirstOrDefault(x => x.UserId == userId && x.Slug == slug));
        public Task AddAsync(AgentSkill skill, CancellationToken cancellationToken) { items.Add(skill); return Task.CompletedTask; }
        public Task UpdateAsync(AgentSkill skill, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<bool> DeleteAsync(Guid userId, Guid skillId, CancellationToken cancellationToken) =>
            Task.FromResult(items.RemoveAll(x => x.UserId == userId && x.Id == skillId) > 0);
    }

    private sealed class CapturingActionStore : IExternalActionStore
    {
        public List<ExternalActionProposal> Proposals { get; } = [];

        public Task<IReadOnlyList<ExternalActionProposal>> ListAsync(Guid userId, ExternalActionStatus? status, int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ExternalActionProposal>>(Proposals);
        public Task<ExternalActionProposal?> GetAsync(Guid userId, Guid actionId, CancellationToken cancellationToken) =>
            Task.FromResult(Proposals.FirstOrDefault(p => p.Id == actionId));
        public Task AddWithNotificationAsync(ExternalActionProposal proposal, Notification notification, CancellationToken cancellationToken)
        {
            Proposals.Add(proposal);
            return Task.CompletedTask;
        }
        public Task UpdateAsync(ExternalActionProposal proposal, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
