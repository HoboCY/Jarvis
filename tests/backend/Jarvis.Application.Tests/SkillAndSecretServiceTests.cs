using System.Text.Json;
using Jarvis.Application.Actions;
using Jarvis.Application.Calendar;
using Jarvis.Application.Email;
using Jarvis.Application.Reminders;
using Jarvis.Application.Routines;
using Jarvis.Application.Skills;
using Jarvis.Contracts;
using Jarvis.Domain.Actions;
using Jarvis.Domain.Notifications;
using Jarvis.Domain.Reminders;
using Jarvis.Domain.Routines;
using Jarvis.Domain.Skills;
using Xunit;

namespace Jarvis.Application.Tests;

public sealed class SkillAndSecretServiceTests
{
    [Fact]
    public async Task SecretVaultServiceEncryptsResolvesAndScrubsPlaintext()
    {
        var userId = Guid.CreateVersion7();
        var clock = new FixedTimeProvider(new DateTimeOffset(2030, 1, 10, 9, 0, 0, TimeSpan.Zero));
        var store = new InMemorySecretStore();
        var protector = new ReversingProtector();
        var vault = new SecretVaultService(store, protector, clock);

        var invalid = await vault.UpsertAsync(userId, "bad-name", new UpsertUserSecretRequest("val"), CancellationToken.None);
        Assert.Equal(SecretOperationStatus.Invalid, invalid.Status);

        var saved = await vault.UpsertAsync(
            userId,
            "GITHUB_TOKEN",
            new UpsertUserSecretRequest("ghp_super_secret_1234", "GH Token"),
            CancellationToken.None);
        Assert.Equal(SecretOperationStatus.Succeeded, saved.Status);
        Assert.Equal("GITHUB_TOKEN", saved.Value!.Name);

        var list = await vault.ListAsync(userId, CancellationToken.None);
        Assert.Single(list.Items);

        var (resolved, missing) = await vault.ResolvePlaintextAsync(
            userId,
            ["GITHUB_TOKEN", "MISSING_KEY"],
            CancellationToken.None);
        Assert.Equal("ghp_super_secret_1234", resolved["GITHUB_TOKEN"]);
        Assert.Equal(["MISSING_KEY"], missing);

        var scrubbed = SecretVaultService.ScrubSecrets("token=ghp_super_secret_1234 ok", resolved.Values);
        Assert.DoesNotContain("ghp_super_secret_1234", scrubbed);
        Assert.Contains("***REDACTED***", scrubbed);
    }

    [Fact]
    public async Task SkillServiceSavesFromAgentRunsWithSecretScrubbingAndReportsMissingSecrets()
    {
        var userId = Guid.CreateVersion7();
        var clock = new FixedTimeProvider(new DateTimeOffset(2030, 1, 10, 9, 0, 0, TimeSpan.Zero));
        var secretStore = new InMemorySecretStore();
        var vault = new SecretVaultService(secretStore, new ReversingProtector(), clock);
        var skillStore = new InMemorySkillStore();
        var runner = new FakeSkillRunner();
        var service = new SkillService(skillStore, vault, runner, clock);

        var created = await service.SaveFromAgentAsync(
            userId,
            new UpsertSkillRequest(
                Slug: "gh-summary",
                Title: "GitHub Summary",
                Description: "Fetch PRs",
                InstructionsMarkdown: "Run script",
                RuntimeKind: "python3",
                ScriptContent: "print('ok')",
                RequiredSecrets: ["GITHUB_TOKEN"]),
            CancellationToken.None);
        Assert.Equal(SkillOperationStatus.Succeeded, created.Status);
        Assert.Equal("requireApproval", created.Value!.TrustMode);

        // Missing secret returns clear error without invoking runner.
        var missingRun = await service.RunDirectAsync(userId, created.Value.Id, new RunSkillRequest(), CancellationToken.None);
        Assert.Equal(SkillOperationStatus.Succeeded, missingRun.Status);
        Assert.False(missingRun.Value!.Succeeded);
        Assert.Contains("GITHUB_TOKEN", missingRun.Value.Error);
        Assert.Equal(0, runner.CallCount);

        // Add secret and run again -> secret is injected and scrubbed from output.
        await vault.UpsertAsync(userId, "GITHUB_TOKEN", new UpsertUserSecretRequest("secret_token_999"), CancellationToken.None);
        var okRun = await service.RunDirectAsync(userId, created.Value.Id, new RunSkillRequest("{\"repo\":\"jarvis\"}"), CancellationToken.None);
        Assert.Equal(SkillOperationStatus.Succeeded, okRun.Status);
        Assert.True(okRun.Value!.Succeeded);
        Assert.DoesNotContain("secret_token_999", okRun.Value.Stdout);
        Assert.Contains("***REDACTED***", okRun.Value.Stdout);
        Assert.Equal(1, runner.CallCount);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class ReversingProtector : ISkillSecretProtector
    {
        public string Protect(string plaintext) => $"enc:{plaintext}";
        public string? Unprotect(string? protectedText) =>
            protectedText is not null && protectedText.StartsWith("enc:", StringComparison.Ordinal)
                ? protectedText[4..]
                : null;
    }

    private sealed class InMemorySecretStore : IUserSecretStore
    {
        private readonly List<UserSecret> items = [];

        public Task<IReadOnlyList<UserSecret>> ListAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<UserSecret>>(items.Where(x => x.UserId == userId).ToArray());

        public Task<UserSecret?> FindByNameAsync(Guid userId, string name, CancellationToken cancellationToken) =>
            Task.FromResult(items.FirstOrDefault(x => x.UserId == userId && x.Name == name));

        public Task<IReadOnlyList<UserSecret>> GetManyByNamesAsync(Guid userId, IReadOnlyList<string> names, CancellationToken cancellationToken)
        {
            var set = names.ToHashSet(StringComparer.Ordinal);
            return Task.FromResult<IReadOnlyList<UserSecret>>(items.Where(x => x.UserId == userId && set.Contains(x.Name)).ToArray());
        }

        public Task AddAsync(UserSecret secret, CancellationToken cancellationToken)
        {
            items.Add(secret);
            return Task.CompletedTask;
        }

        public Task UpdateAsync(UserSecret secret, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<bool> DeleteAsync(Guid userId, string name, CancellationToken cancellationToken) =>
            Task.FromResult(items.RemoveAll(x => x.UserId == userId && x.Name == name) > 0);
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

        public Task AddAsync(AgentSkill skill, CancellationToken cancellationToken)
        {
            items.Add(skill);
            return Task.CompletedTask;
        }

        public Task UpdateAsync(AgentSkill skill, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<bool> DeleteAsync(Guid userId, Guid skillId, CancellationToken cancellationToken) =>
            Task.FromResult(items.RemoveAll(x => x.UserId == userId && x.Id == skillId) > 0);
    }

    private sealed class FakeSkillRunner : ISkillScriptRunner
    {
        public int CallCount { get; private set; }

        public Task<SkillScriptRunResult> RunAsync(SkillScriptRunRequest request, CancellationToken cancellationToken)
        {
            CallCount++;
            var secretEcho = request.EnvironmentVariables.TryGetValue("GITHUB_TOKEN", out var val) ? val : "";
            return Task.FromResult(new SkillScriptRunResult(true, 0, $"ran with {secretEcho}", string.Empty, 12));
        }
    }

    [Fact]
    public async Task ApproveAndExecuteWithTrustSkillPromotesSkillAndEnablesZeroTokenRoutine()
    {
        var userId = Guid.CreateVersion7();
        var clock = new FixedTimeProvider(new DateTimeOffset(2030, 1, 10, 9, 0, 0, TimeSpan.Zero));
        var skillStore = new InMemorySkillStore();
        var vault = new SecretVaultService(new InMemorySecretStore(), new ReversingProtector(), clock);
        var runner = new FakeSkillRunner();
        var skillService = new SkillService(skillStore, vault, runner, clock);

        var created = await skillService.SaveFromAgentAsync(
            userId,
            new UpsertSkillRequest("nightly-audit", "Nightly Audit", "Audit", "Run", "bash", "echo audit"),
            CancellationToken.None);
        var skillId = created.Value!.Id;

        var actionStore = new InMemoryActionStore();
        var actionService = new ExternalActionService(
            actionStore,
            [new FakeSkillExecutor(skillService)],
            clock,
            skillService);

        var proposal = await actionService.CreateProposalAsync(
            userId,
            null,
            "skill.run",
            "skill:nightly-audit",
            "Run nightly audit",
            JsonSerializer.Serialize(new { skillId, slug = "nightly-audit" }),
            "turn-1",
            CancellationToken.None);

        var routineStore = new InMemoryRoutineStore();
        var promptExec = new CountingPromptExecutor();
        var routineService = new RoutineService(
            routineStore,
            new CalendarToolService([], clock),
            new ReminderService(new EmptyReminderStore(), clock),
            new EmailToolService([]),
            actionService,
            promptExec,
            clock,
            skillService);

        // Untrusted skill cannot be scheduled.
        var rejected = await routineService.CreateAsync(
            userId,
            new UpsertScheduledRoutineRequest("Audit", "skill", "daily", SkillId: skillId),
            CancellationToken.None);
        Assert.Equal(RoutineOperationStatus.Invalid, rejected.Status);

        // Approve with trustSkill=true promotes the skill.
        var approved = await actionService.ApproveAndExecuteAsync(userId, proposal.Id, "turn-2", CancellationToken.None, trustSkill: true);
        Assert.Equal(ExternalActionOperationStatus.Succeeded, approved.Status);
        Assert.Equal(SkillTrustMode.TrustedAutoRun, (await skillStore.GetAsync(userId, skillId, CancellationToken.None))!.TrustMode);

        // Now scheduling & running the skill routine works with 0 LLM prompt calls.
        var scheduled = await routineService.CreateAsync(
            userId,
            new UpsertScheduledRoutineRequest("Audit", "skill", "daily", SkillSlug: "nightly-audit"),
            CancellationToken.None);
        Assert.Equal(RoutineOperationStatus.Succeeded, scheduled.Status);

        var runNow = await routineService.RunNowAsync(userId, scheduled.Value!.Id, CancellationToken.None);
        Assert.Equal(RoutineOperationStatus.Succeeded, runNow.Status);
        Assert.True(runNow.Value!.Succeeded);
        Assert.Equal(0, promptExec.Calls);
        Assert.Equal(2, runner.CallCount);
    }

    private sealed class FakeSkillExecutor(SkillService skillService) : IExternalActionExecutor
    {
        public bool CanExecute(string actionKind) => actionKind == "skill.run";
        public async Task<ExternalActionExecutionResult> ExecuteAsync(ExternalActionProposal proposal, CancellationToken ct)
        {
            using var doc = JsonDocument.Parse(proposal.PayloadJson);
            var id = doc.RootElement.GetProperty("skillId").GetGuid();
            var op = await skillService.RunDirectAsync(proposal.UserId, id, new RunSkillRequest(), ct);
            return new ExternalActionExecutionResult(op.Value!.Succeeded, op.Value.Stdout, op.Value.Error);
        }
    }

    private sealed class InMemoryActionStore : IExternalActionStore
    {
        private readonly List<ExternalActionProposal> items = [];
        public Task<IReadOnlyList<ExternalActionProposal>> ListAsync(Guid userId, ExternalActionStatus? status, int limit, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ExternalActionProposal>>(items.Where(i => status is null || i.Status == status).ToArray());
        public Task<ExternalActionProposal?> GetAsync(Guid userId, Guid actionId, CancellationToken ct) =>
            Task.FromResult(items.FirstOrDefault(i => i.Id == actionId));
        public Task AddWithNotificationAsync(ExternalActionProposal p, Notification n, CancellationToken ct) { items.Add(p); return Task.CompletedTask; }
        public Task UpdateAsync(ExternalActionProposal p, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class InMemoryRoutineStore : IRoutineStore
    {
        private readonly List<ScheduledRoutine> items = [];
        public Task<IReadOnlyList<ScheduledRoutine>> ListAsync(Guid userId, CancellationToken ct) => Task.FromResult<IReadOnlyList<ScheduledRoutine>>(items);
        public Task<ScheduledRoutine?> GetAsync(Guid userId, Guid id, CancellationToken ct) => Task.FromResult(items.FirstOrDefault(i => i.Id == id));
        public Task<ScheduledRoutine?> FindByNameAsync(Guid userId, string name, CancellationToken ct) => Task.FromResult(items.FirstOrDefault(i => i.Name == name));
        public Task<IReadOnlyList<ScheduledRoutine>> ListDueEnabledAsync(long nowMs, int limit, CancellationToken ct) => Task.FromResult<IReadOnlyList<ScheduledRoutine>>([]);
        public Task AddAsync(ScheduledRoutine r, CancellationToken ct) { items.Add(r); return Task.CompletedTask; }
        public Task UpdateAsync(ScheduledRoutine r, CancellationToken ct) => Task.CompletedTask;
        public Task RecordRunWithNotificationAsync(ScheduledRoutine r, Notification? n, CancellationToken ct) => Task.CompletedTask;
        public Task<bool> DeleteAsync(Guid userId, Guid id, CancellationToken ct) => Task.FromResult(items.RemoveAll(i => i.Id == id) > 0);
    }

    private sealed class EmptyReminderStore : IReminderStore
    {
        public Task<string?> GetUserTimeZoneAsync(Guid userId, CancellationToken ct) => Task.FromResult<string?>("Asia/Shanghai");
        public Task<Jarvis.Domain.Reminders.Reminder?> FindByIdAsync(Guid userId, Guid reminderId, CancellationToken ct) => Task.FromResult<Jarvis.Domain.Reminders.Reminder?>(null);
        public Task<Jarvis.Domain.Reminders.Reminder?> FindBySourceRefAsync(Guid userId, string sourceRef, CancellationToken ct) => Task.FromResult<Jarvis.Domain.Reminders.Reminder?>(null);
        public Task<IReadOnlyList<Jarvis.Domain.Reminders.Reminder>> ListAsync(Guid u, bool inc, int lim, CancellationToken ct) => Task.FromResult<IReadOnlyList<Jarvis.Domain.Reminders.Reminder>>([]);
        public Task SaveAsync(Jarvis.Domain.Reminders.Reminder r, bool isNew, CancellationToken ct) => Task.CompletedTask;
        public Task<IReadOnlyList<Jarvis.Domain.Reminders.Reminder>> ListPendingWithDueDateAsync(int lim, CancellationToken ct) => Task.FromResult<IReadOnlyList<Jarvis.Domain.Reminders.Reminder>>([]);
        public Task<bool> RecordDueNotificationAsync(Guid reminderId, ReminderStage stage, NotificationSeverity severity, string title, string body, string dedupKey, long nowMs, CancellationToken ct) => Task.FromResult(false);
    }

    private sealed class CountingPromptExecutor : IRoutinePromptExecutor
    {
        public int Calls { get; private set; }
        public Task<(bool Succeeded, string Output, string? Error)> ExecutePromptAsync(Guid u, Guid? c, string p, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult<(bool, string, string?)>((true, "prompt", null));
        }
    }
}
