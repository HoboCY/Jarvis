using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Jarvis.Application.Actions;
using Jarvis.Contracts;
using Jarvis.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jarvis.Api.IntegrationTests;

public sealed class SkillsAndSecretsApiTests : IClassFixture<TestApplicationFactory>
{
    private readonly TestApplicationFactory _factory;

    public SkillsAndSecretsApiTests(TestApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task SkillsAndSecretsCrudAndDirectRunEndpointsWork()
    {
        using var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _factory.Token);

        var secretPut = await client.PutAsJsonAsync("/api/v1/secrets/DEMO_API_KEY", new UpsertUserSecretRequest("super-secret-value-123", "Demo key"));
        Assert.Equal(HttpStatusCode.OK, secretPut.StatusCode);
        var secretResp = (await secretPut.Content.ReadFromJsonAsync<UserSecretResponse>())!;
        Assert.Equal("DEMO_API_KEY", secretResp.Name);

        var secretList = await client.GetFromJsonAsync<UserSecretListResponse>("/api/v1/secrets");
        Assert.NotNull(secretList);
        Assert.Contains(secretList.Items, s => s.Name == "DEMO_API_KEY");

        var createResp = await client.PostAsJsonAsync("/api/v1/skills", new UpsertSkillRequest(
            Slug: "echo-demo",
            Title: "Echo Demo",
            Description: "Echo test",
            InstructionsMarkdown: "Run bash script",
            RuntimeKind: "bash",
            ScriptContent: "echo \"secret=$DEMO_API_KEY ok\"",
            RequiredSecrets: ["DEMO_API_KEY"],
            TrustMode: "requireApproval",
            Enabled: true));
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        var skill = (await createResp.Content.ReadFromJsonAsync<SkillResponse>())!;
        Assert.Equal("echo-demo", skill.Slug);

        var runResp = await client.PostAsJsonAsync($"/api/v1/skills/{skill.Id}/run", new RunSkillRequest());
        Assert.Equal(HttpStatusCode.OK, runResp.StatusCode);
        var run = (await runResp.Content.ReadFromJsonAsync<RunSkillResponse>())!;
        Assert.True(run.Succeeded, run.Error ?? run.Stderr);
        Assert.DoesNotContain("super-secret-value-123", run.Stdout);
        Assert.Contains("***REDACTED***", run.Stdout);

        var updateResp = await client.PutAsJsonAsync($"/api/v1/skills/{skill.Id}", new UpsertSkillRequest(
            Slug: "echo-demo",
            Title: "Echo Demo Updated",
            Description: "Echo test",
            InstructionsMarkdown: "Run bash script",
            RuntimeKind: "bash",
            ScriptContent: "echo \"updated\"",
            RequiredSecrets: [],
            TrustMode: "trustedAutoRun",
            Enabled: true));
        Assert.Equal(HttpStatusCode.OK, updateResp.StatusCode);
        var updated = (await updateResp.Content.ReadFromJsonAsync<SkillResponse>())!;
        Assert.Equal("trustedAutoRun", updated.TrustMode);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/v1/skills/{skill.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/api/v1/secrets/DEMO_API_KEY")).StatusCode);
    }

    [Fact]
    public async Task ApprovedAdHocScriptAndMcpInstallProposalsExecuteThroughActionQueue()
    {
        using var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _factory.Token);

        Guid userId;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<JarvisDbContext>();
            var user = await db.Users.FirstAsync();
            userId = user.Id;
            var actionService = scope.ServiceProvider.GetRequiredService<ExternalActionService>();

            var scriptProposal = await actionService.CreateProposalAsync(
                userId,
                null,
                "script.run",
                "script:bash",
                "Run quick echo script",
                JsonSerializer.Serialize(new { runtimeKind = "bash", scriptContent = "echo 'approved-script-ran'" }),
                "turn-a",
                CancellationToken.None);

            var approveScript = await client.PostAsync($"/api/v1/actions/{scriptProposal.Id}/approve", null);
            Assert.Equal(HttpStatusCode.OK, approveScript.StatusCode);
            var scriptApproved = (await approveScript.Content.ReadFromJsonAsync<ExternalActionResponse>())!;
            Assert.Equal("succeeded", scriptApproved.Status);
            Assert.Contains("approved-script-ran", scriptApproved.ResultSummary);

            var mcpProposal = await actionService.CreateProposalAsync(
                userId,
                null,
                "mcp.install_server",
                "mcp:demo-stdio",
                "Install demo stdio MCP",
                JsonSerializer.Serialize(new UpsertMcpServerRequest(
                    Name: "demo-stdio",
                    Transport: "stdio",
                    Enabled: true,
                    Command: "echo",
                    Args: ["hello"])),
                "turn-b",
                CancellationToken.None);

            var approveMcp = await client.PostAsync($"/api/v1/actions/{mcpProposal.Id}/approve", null);
            Assert.Equal(HttpStatusCode.OK, approveMcp.StatusCode);
            var mcpApproved = (await approveMcp.Content.ReadFromJsonAsync<ExternalActionResponse>())!;
            Assert.Equal("succeeded", mcpApproved.Status);
            Assert.Contains("demo-stdio", mcpApproved.ResultSummary);
            Assert.NotNull(mcpApproved.PayloadJson);

            // Create skill -> approve with trustSkill: true -> schedule as zero-token skill routine -> run-now
            var skillResp = await client.PostAsJsonAsync("/api/v1/skills", new UpsertSkillRequest(
                Slug: "routine-demo-skill",
                Title: "Routine Demo Skill",
                Description: "Runs on schedule",
                InstructionsMarkdown: "Echo scheduled",
                RuntimeKind: "bash",
                ScriptContent: "echo 'routine-skill-ok'",
                TrustMode: "requireApproval",
                Enabled: true));
            Assert.Equal(HttpStatusCode.Created, skillResp.StatusCode);
            var skill = (await skillResp.Content.ReadFromJsonAsync<SkillResponse>())!;

            var skillProposal = await actionService.CreateProposalAsync(
                userId,
                null,
                "skill.run",
                "skill:routine-demo-skill",
                "Run skill and trust",
                JsonSerializer.Serialize(new { skillId = skill.Id, slug = skill.Slug }),
                "turn-c",
                CancellationToken.None);

            var approveAndTrust = await client.PostAsJsonAsync(
                $"/api/v1/actions/{skillProposal.Id}/approve",
                new ApproveExternalActionRequest(TrustSkill: true));
            Assert.Equal(HttpStatusCode.OK, approveAndTrust.StatusCode);

            var routineCreate = await client.PostAsJsonAsync("/api/v1/routines", new UpsertScheduledRoutineRequest(
                Name: "Scheduled Skill Check",
                ActionKind: "skill",
                ScheduleKind: "daily",
                SkillId: skill.Id));
            Assert.Equal(HttpStatusCode.Created, routineCreate.StatusCode);
            var routine = (await routineCreate.Content.ReadFromJsonAsync<ScheduledRoutineResponse>())!;
            Assert.Equal("skill", routine.ActionKind);
            Assert.Equal(skill.Id, routine.SkillId);

            var runRoutine = await client.PostAsync($"/api/v1/routines/{routine.Id}/run-now", null);
            Assert.Equal(HttpStatusCode.OK, runRoutine.StatusCode);
            var runResult = (await runRoutine.Content.ReadFromJsonAsync<RunRoutineResponse>())!;
            Assert.True(runResult.Succeeded);
            Assert.Contains("routine-skill-ok", runResult.Summary);
        }
    }
}
