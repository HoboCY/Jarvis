using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Jarvis.Contracts;
using Jarvis.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using DomainTask = Jarvis.Domain.Tasks.Task;
using DomainTaskExecution = Jarvis.Domain.Tasks.TaskExecution;
using DomainTaskInputStatus = Jarvis.Domain.Tasks.TaskUserInputRequestStatus;
using DomainTaskStatus = Jarvis.Domain.Tasks.TaskStatus;
using DomainExecutionStatus = Jarvis.Domain.Tasks.TaskExecutionStatus;

namespace Jarvis.Api.IntegrationTests;

public sealed class DeviceCodexContinuationTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task AnsweredInputStartsOneContinuationAndPersistsAnIdentifierOnlyIntent()
    {
        using var factory = new TestApplicationFactory();
        var prepared = await PrepareAsync(factory);
        using var node = CreateDeviceClient(factory, prepared);

        using (var inputResponse = await GetUserInputAsync(node, prepared))
        {
            Assert.Equal(HttpStatusCode.OK, inputResponse.StatusCode);
            var answeredInput = await inputResponse.Content.ReadFromJsonAsync<DeviceTaskUserInputResponse>(JsonOptions);
            Assert.Equal(TaskUserInputStatusValue.Answered, answeredInput!.Status);
            Assert.Equal(prepared.InputId, answeredInput.ContinuationInputId);
        }

        using (var recovery = await AppendAsync(node, prepared, new DeviceTaskEventRequest(
            "continuation-supervisor-recovery",
            prepared.ExecutionId,
            "task.recovering"), "continuation-supervisor-recovery-key"))
        {
            Assert.Equal(HttpStatusCode.OK, recovery.StatusCode);
            var response = await recovery.Content.ReadFromJsonAsync<DeviceTaskEventResponse>(JsonOptions);
            Assert.Equal(TaskStatusValue.Running, response!.Status);
            Assert.Equal(TaskExecutionStatusValue.Running, response.ExecutionStatus);
        }

        var versionBeforeIntent = await ReadExecutionVersionAsync(factory, prepared.ExecutionId);
        var starting = StartingEvent(prepared);
        using (var response = await AppendAsync(node, prepared, starting, "continuation-start-key"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var accepted = await response.Content.ReadFromJsonAsync<DeviceTaskEventResponse>(JsonOptions);
            Assert.True(accepted!.Accepted);
            Assert.False(accepted.Deduplicated);
        }

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<JarvisDbContext>();
            var execution = await db.TaskExecutions.SingleAsync(item => item.Id == prepared.ExecutionId);
            Assert.Equal(prepared.ThreadId, execution.CodexThreadId);
            Assert.Null(execution.CodexTurnId);
            Assert.NotNull(execution.CodexTurnStartRequestedAtMs);
            Assert.True(execution.Version > versionBeforeIntent);

            var intent = await db.TaskEvents.SingleAsync(item =>
                item.TaskId == prepared.TaskId && item.EventType == "codex.turn.starting");
            var audit = JsonSerializer.Deserialize<ContinuationAudit>(intent.PayloadJson, JsonOptions);
            Assert.Equal(prepared.InputId, audit!.ContinuationInputId);
            Assert.Equal(prepared.ThreadId, audit.ThreadId);
            Assert.Equal(prepared.TurnId, audit.PreviousTurnId);
            Assert.DoesNotContain("alpha", intent.PayloadJson, StringComparison.Ordinal);
            Assert.DoesNotContain("Which mode", intent.PayloadJson, StringComparison.Ordinal);
        }

        using (var taskResponse = await node.GetAsync($"/api/v1/device-tasks/{prepared.TaskId:D}"))
        {
            Assert.Equal(HttpStatusCode.OK, taskResponse.StatusCode);
            var task = await taskResponse.Content.ReadFromJsonAsync<TaskResponse>(JsonOptions);
            Assert.Null(task!.PendingUserInput);
        }

        using (var inputResponse = await GetUserInputAsync(node, prepared))
        {
            Assert.Equal(HttpStatusCode.Conflict, inputResponse.StatusCode);
        }

        using (var unboundStarted = await AppendAsync(node, prepared, new DeviceTaskEventRequest(
                   "unbound-continuation-started",
                   prepared.ExecutionId,
                   "codex.turn.started",
                   CodexThreadId: prepared.ThreadId,
                   CodexTurnId: "unbound-turn"), "unbound-continuation-started-key"))
        {
            Assert.Equal(HttpStatusCode.Conflict, unboundStarted.StatusCode);
        }

        var started = StartedEvent(prepared, prepared.InputId, "next-turn");
        using (var mismatched = await AppendAsync(node, prepared,
                   StartedEvent(prepared, Guid.CreateVersion7(), "forged-turn"),
                   "continuation-started-forged-key"))
        {
            Assert.Equal(HttpStatusCode.Conflict, mismatched.StatusCode);
        }

        using (var sameTurn = await AppendAsync(node, prepared,
                   StartedEvent(prepared, prepared.InputId, prepared.TurnId),
                   "continuation-started-same-turn-key"))
        {
            Assert.Equal(HttpStatusCode.Conflict, sameTurn.StatusCode);
        }

        using (var response = await AppendAsync(node, prepared, started, "continuation-started-key"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var accepted = await response.Content.ReadFromJsonAsync<DeviceTaskEventResponse>(JsonOptions);
            Assert.True(accepted!.Accepted);
            Assert.False(accepted.Deduplicated);
        }

        using (var changedTurn = await AppendAsync(node, prepared, new DeviceTaskEventRequest(
                   "ordinary-changed-turn-after-continuation",
                   prepared.ExecutionId,
                   "codex.turn.started",
                   CodexThreadId: prepared.ThreadId,
                   CodexTurnId: "unrelated-turn"), "ordinary-changed-turn-after-continuation-key"))
        {
            Assert.Equal(HttpStatusCode.Conflict, changedTurn.StatusCode);
        }

        using (var sameTurn = await AppendAsync(node, prepared, new DeviceTaskEventRequest(
                   "ordinary-same-turn-after-continuation",
                   prepared.ExecutionId,
                   "codex.turn.started",
                   CodexThreadId: prepared.ThreadId,
                   CodexTurnId: "next-turn"), "ordinary-same-turn-after-continuation-key"))
        {
            Assert.Equal(HttpStatusCode.OK, sameTurn.StatusCode);
        }

        foreach (var forged in new[]
        {
            started with { ContinuationInputId = Guid.CreateVersion7() },
            started with { CodexThreadId = "forged-thread" },
            started with { CodexTurnId = "forged-turn" }
        })
        {
            using var changed = await AppendAsync(node, prepared, forged, $"continuation-started-changed-{Guid.CreateVersion7():N}");
            Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
        }

        using (var sameKeyReplay = await AppendAsync(node, prepared, started, "continuation-started-key"))
        {
            Assert.Equal(HttpStatusCode.OK, sameKeyReplay.StatusCode);
        }

        using (var replay = await AppendAsync(node, prepared, started, "continuation-started-replay-key"))
        {
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            var replayed = await replay.Content.ReadFromJsonAsync<DeviceTaskEventResponse>(JsonOptions);
            Assert.True(replayed!.Accepted);
            Assert.True(replayed.Deduplicated);
        }

        using (var recovered = await node.GetAsync($"/api/v1/device-tasks/{prepared.TaskId:D}"))
        {
            Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
            var task = await recovered.Content.ReadFromJsonAsync<TaskResponse>(JsonOptions);
            Assert.Null(task!.PendingUserInput);
            Assert.Equal("next-turn", task.Execution!.CodexTurnId);
        }

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<JarvisDbContext>();
            var execution = await db.TaskExecutions.SingleAsync(item => item.Id == prepared.ExecutionId);
            Assert.Equal("next-turn", execution.CodexTurnId);
            var lifecycleEvents = await db.TaskEvents
                .Where(item => item.TaskId == prepared.TaskId
                    && (item.EventType == "codex.turn.starting" || item.ClientEventId == started.ClientEventId))
                .OrderBy(item => item.Sequence)
                .ToListAsync();
            Assert.Equal(2, lifecycleEvents.Count);
            var completion = JsonSerializer.Deserialize<ContinuationAudit>(lifecycleEvents[1].PayloadJson, JsonOptions);
            Assert.Equal(prepared.InputId, completion!.ContinuationInputId);
            Assert.Equal(prepared.TurnId, completion.PreviousTurnId);
            Assert.Equal("next-turn", completion.NewTurnId);
            Assert.DoesNotContain("alpha", lifecycleEvents[1].PayloadJson, StringComparison.Ordinal);
            Assert.DoesNotContain("Which mode", lifecycleEvents[1].PayloadJson, StringComparison.Ordinal);
            Assert.Equal(DomainTaskInputStatus.Answered,
                await db.TaskUserInputRequests.Where(item => item.Id == prepared.InputId).Select(item => item.Status).SingleAsync());
        }
    }

    [Fact]
    public async Task ContinuationStartingRejectsSameKeyAndNewKeyReplays()
    {
        using var factory = new TestApplicationFactory();
        var prepared = await PrepareAsync(factory);
        using var node = CreateDeviceClient(factory, prepared);
        var request = StartingEvent(prepared);

        using (var first = await AppendAsync(node, prepared, request, "continuation-one-shot-key"))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        }

        using (var sameKey = await AppendAsync(node, prepared, request, "continuation-one-shot-key"))
        {
            Assert.Equal(HttpStatusCode.Conflict, sameKey.StatusCode);
        }

        using (var newKey = await AppendAsync(node, prepared, request, "continuation-one-shot-new-key"))
        {
            Assert.Equal(HttpStatusCode.Conflict, newKey.StatusCode);
        }

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<JarvisDbContext>();
        Assert.Equal(1, await db.TaskEvents.CountAsync(item => item.TaskId == prepared.TaskId && item.EventType == "codex.turn.starting"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ContinuationStartingRejectsAnotherPendingOrAnsweredInputOnTheSameTurn(bool answerSecondInput)
    {
        using var factory = new TestApplicationFactory();
        var prepared = await PrepareAsync(factory);
        using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<JarvisDbContext>();
            var createdAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var secondInput = Jarvis.Domain.Tasks.TaskUserInputRequest.Create(
                Guid.CreateVersion7(),
                prepared.TaskId,
                prepared.ExecutionId,
                prepared.DeviceId,
                "another-codex-input",
                true,
                "another-item",
                prepared.ThreadId,
                prepared.TurnId,
                "[]",
                createdAtMs,
                null);
            if (answerSecondInput)
            {
                Assert.True(secondInput.Answer("{\"choice\":{\"answers\":[\"beta\"]}}", createdAtMs + 1));
            }

            db.TaskUserInputRequests.Add(secondInput);
            await db.SaveChangesAsync();
        }

        using var node = CreateDeviceClient(factory, prepared);
        using var response = await AppendAsync(
            node,
            prepared,
            StartingEvent(prepared),
            $"continuation-ambiguous-{answerSecondInput}-key");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        await using var verifyScope = factory.Services.CreateAsyncScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<JarvisDbContext>();
        Assert.Empty(await verifyDb.TaskEvents.Where(item => item.TaskId == prepared.TaskId && item.EventType == "codex.turn.starting").ToListAsync());
        Assert.Equal(prepared.TurnId,
            await verifyDb.TaskExecutions.Where(item => item.Id == prepared.ExecutionId).Select(item => item.CodexTurnId).SingleAsync());
    }

    [Theory]
    [InlineData("missing-input")]
    [InlineData("wrong-thread")]
    [InlineData("wrong-turn")]
    [InlineData("writeFiles")]
    [InlineData("runCommands")]
    [InlineData("network")]
    [InlineData("expired-lease")]
    [InlineData("pending")]
    public async Task ContinuationStartingFailsClosedWhenItsGrantIsNotEligible(string failure)
    {
        using var factory = new TestApplicationFactory();
        var prepared = await PrepareAsync(
            factory,
            answered: failure != "pending",
            forbiddenCapability: failure is "writeFiles" or "runCommands" or "network" ? failure : null,
            leaseExpired: failure == "expired-lease",
            inputTurnId: failure == "wrong-turn" ? "different-turn" : null);
        using var node = CreateDeviceClient(factory, prepared);
        var inputId = failure == "missing-input" ? Guid.CreateVersion7() : prepared.InputId;
        var threadId = failure == "wrong-thread" ? "different-thread" : prepared.ThreadId;

        using var response = await AppendAsync(
            node,
            prepared,
            StartingEvent(prepared, inputId, threadId),
            $"continuation-invalid-{failure}-key");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<JarvisDbContext>();
        Assert.Empty(await db.TaskEvents.Where(item => item.TaskId == prepared.TaskId && item.EventType == "codex.turn.starting").ToListAsync());
    }

    [Fact]
    public async Task ContinuationStartingRejectsCallerPayloadAndNondeterministicClientEventId()
    {
        using var factory = new TestApplicationFactory();
        var prepared = await PrepareAsync(factory);
        using var node = CreateDeviceClient(factory, prepared);

        using (var payload = await AppendAsync(node, prepared,
                   StartingEvent(prepared) with { PayloadJson = "{\"answer\":\"alpha\"}" },
                   "continuation-payload-key"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, payload.StatusCode);
        }

        using (var clientId = await AppendAsync(node, prepared,
                   StartingEvent(prepared) with { ClientEventId = "continuation-random-start-id" },
                   "continuation-random-id-key"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, clientId.StatusCode);
        }

        var malformedLifecycleEvents = new[]
        {
            StartingEvent(prepared) with { ProgressSummary = "progress" },
            StartingEvent(prepared) with { ResultSummary = "result" },
            StartingEvent(prepared) with { ResultPayloadJson = "{}" },
            StartingEvent(prepared) with { Artifacts = [new ArtifactManifestEntry("/tmp/result", 1, new string('a', 64))] },
            StartingEvent(prepared) with { ErrorCode = "failure" },
            StartingEvent(prepared) with { ErrorMessage = "failure" }
        };
        foreach (var malformed in malformedLifecycleEvents)
        {
            using var response = await AppendAsync(node, prepared, malformed, $"continuation-metadata-{Guid.CreateVersion7():N}");
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
    }

    [Fact]
    public async Task MatchingLateTurnStartSurvivesCancellationRace()
    {
        using var factory = new TestApplicationFactory();
        var prepared = await PrepareAsync(factory);
        using var node = CreateDeviceClient(factory, prepared);

        using (var starting = await AppendAsync(node, prepared, StartingEvent(prepared), "continuation-cancel-start-key"))
        {
            Assert.Equal(HttpStatusCode.OK, starting.StatusCode);
        }

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<JarvisDbContext>();
            var task = await db.Tasks.SingleAsync(item => item.Id == prepared.TaskId);
            Assert.True(task.RequestCancellation(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
            await db.SaveChangesAsync();
        }

        using (var completed = await AppendAsync(node, prepared,
                   StartedEvent(prepared, prepared.InputId, "late-turn"),
                   "continuation-cancel-completed-key"))
        {
            Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
            var response = await completed.Content.ReadFromJsonAsync<DeviceTaskEventResponse>(JsonOptions);
            Assert.Equal(TaskStatusValue.CancellationRequested, response!.Status);
            Assert.Equal(TaskExecutionStatusValue.Running, response.ExecutionStatus);
        }

        await using var verification = factory.Services.CreateAsyncScope();
        var database = verification.ServiceProvider.GetRequiredService<JarvisDbContext>();
        Assert.Equal("late-turn", await database.TaskExecutions.Where(item => item.Id == prepared.ExecutionId).Select(item => item.CodexTurnId).SingleAsync());
    }

    [Fact]
    public async Task RecoveringPendingInputRemainsAnswerableAndCanThenAuthorizeContinuation()
    {
        using var factory = new TestApplicationFactory();
        var prepared = await PrepareAsync(factory, answered: false);
        using var node = CreateDeviceClient(factory, prepared);

        using (var recovery = await AppendAsync(node, prepared, new DeviceTaskEventRequest(
            "continuation-pending-recovery",
            prepared.ExecutionId,
            "task.recovering"), "continuation-pending-recovery-key"))
        {
            Assert.Equal(HttpStatusCode.OK, recovery.StatusCode);
            var response = await recovery.Content.ReadFromJsonAsync<DeviceTaskEventResponse>(JsonOptions);
            Assert.Equal(TaskStatusValue.WaitingForUserInput, response!.Status);
            Assert.Equal(TaskExecutionStatusValue.WaitingForUserInput, response.ExecutionStatus);
        }

        using (var ui = factory.CreateClient())
        {
            ui.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", factory.Token);
            using var submission = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/tasks/{prepared.TaskId:D}/user-input")
            {
                Content = JsonContent.Create(new TaskUserInputSubmissionRequest(
                    "codex-input",
                    new Dictionary<string, TaskUserInputAnswer>
                    {
                        ["choice"] = new(["alpha"])
                    }))
            };
            submission.Headers.Add("Idempotency-Key", "continuation-recovered-answer-key");
            using var response = await ui.SendAsync(submission);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        using (var response = await AppendAsync(node, prepared, StartingEvent(prepared), "continuation-after-answer-key"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }

    private static async Task<PreparedContinuation> PrepareAsync(
        TestApplicationFactory factory,
        bool answered = true,
        string? forbiddenCapability = null,
        bool leaseExpired = false,
        string? inputTurnId = null)
    {
        using var owner = factory.CreateClient();
        owner.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", factory.Token);
        using var registrationRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/devices/register")
        {
            Content = JsonContent.Create(new DeviceRegistrationRequest(
                "Continuation test node",
                DeviceTypeValue.Desktop,
                "macos",
                ["localFiles", "writeFiles", "runCommands", "network"],
                [Path.GetTempPath()]))
        };
        registrationRequest.Headers.Add("Idempotency-Key", $"continuation-register-{Guid.CreateVersion7():N}");
        using var registrationResponse = await owner.SendAsync(registrationRequest);
        registrationResponse.EnsureSuccessStatusCode();
        var device = (await registrationResponse.Content.ReadFromJsonAsync<DeviceRegistrationResponse>(JsonOptions))!;

        var taskId = Guid.CreateVersion7();
        var executionId = Guid.CreateVersion7();
        var inputId = Guid.CreateVersion7();
        const string leaseOwner = "continuation-owner";
        const string threadId = "continuation-thread";
        const string turnId = "previous-turn";
        var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var capabilityEnvelope = new CapabilityEnvelopeContract(
            ReadFiles: true,
            WriteFiles: forbiddenCapability == "writeFiles",
            RunCommands: forbiddenCapability == "runCommands",
            Network: forbiddenCapability == "network",
            AllowedRoots: [Path.GetTempPath()]);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<JarvisDbContext>();
            var conversation = Jarvis.Domain.Conversations.Conversation.Create(
                Guid.CreateVersion7(), device.UserId, "Continuation test", nowMs);
            var task = DomainTask.Create(
                taskId,
                device.UserId,
                conversation.Id,
                "Resume a read-only Codex interaction",
                null,
                "[\"localFiles\"]",
                "[]",
                device.DeviceId,
                Jarvis.Domain.Tasks.WorkerKind.Codex,
                0,
                nowMs,
                capabilityEnvelopeJson: JsonSerializer.Serialize(capabilityEnvelope, JsonOptions));
            task.Assign(leaseOwner, leaseExpired ? nowMs - 1 : nowMs + 60_000, nowMs, device.DeviceId);
            task.Start(nowMs);
            task.WaitForUserInput(nowMs);

            var execution = DomainTaskExecution.Create(
                executionId,
                taskId,
                device.DeviceId,
                Jarvis.Domain.Tasks.WorkerKind.Codex,
                nowMs);
            execution.Start(nowMs);
            execution.MarkCodexTurnStarting(threadId, nowMs);
            execution.SetCodexTurn(threadId, turnId);
            execution.WaitForUserInput(nowMs);
            execution.SetMetadata(JsonSerializer.Serialize(capabilityEnvelope, JsonOptions));

            var input = Jarvis.Domain.Tasks.TaskUserInputRequest.Create(
                inputId,
                taskId,
                executionId,
                device.DeviceId,
                "codex-input",
                true,
                "input-item",
                threadId,
                inputTurnId ?? turnId,
                JsonSerializer.Serialize(new[] { new TaskUserInputQuestion("Mode", "choice", "Which mode should Codex use?") }, JsonOptions),
                nowMs,
                null);
            if (answered)
            {
                input.Answer("{\"choice\":{\"answers\":[\"alpha\"]}}", nowMs + 1);
                task.Resume(nowMs + 1);
                execution.Resume(nowMs + 1);
            }

            db.AddRange(conversation, task, execution, input);
            await db.SaveChangesAsync();
        }

        return new PreparedContinuation(
            device.DeviceId,
            device.DeviceCredential,
            taskId,
            executionId,
            inputId,
            leaseOwner,
            threadId,
            turnId);
    }

    private static DeviceTaskEventRequest StartingEvent(
        PreparedContinuation prepared,
        Guid? inputId = null,
        string? threadId = null) => new(
        $"codex-continuation-starting:{(inputId ?? prepared.InputId):N}",
        prepared.ExecutionId,
        "codex.turn.starting",
        CodexThreadId: threadId ?? prepared.ThreadId,
        ContinuationInputId: inputId ?? prepared.InputId);

    private static DeviceTaskEventRequest StartedEvent(
        PreparedContinuation prepared,
        Guid inputId,
        string turnId,
        string? clientEventId = null) => new(
        clientEventId ?? $"codex-continuation-started:{inputId:N}",
        prepared.ExecutionId,
        "codex.turn.started",
        CodexThreadId: prepared.ThreadId,
        CodexTurnId: turnId,
        ContinuationInputId: inputId);

    private static HttpClient CreateDeviceClient(TestApplicationFactory factory, PreparedContinuation prepared)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", prepared.DeviceCredential);
        return client;
    }

    private static async Task<HttpResponseMessage> AppendAsync(
        HttpClient client,
        PreparedContinuation prepared,
        DeviceTaskEventRequest request,
        string idempotencyKey)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/device-tasks/{prepared.TaskId:D}/events")
        {
            Content = JsonContent.Create(request, options: JsonOptions)
        };
        message.Headers.Add("X-Lease-Owner", prepared.LeaseOwner);
        message.Headers.Add("Idempotency-Key", idempotencyKey);
        return await client.SendAsync(message);
    }

    private static async Task<HttpResponseMessage> GetUserInputAsync(HttpClient client, PreparedContinuation prepared)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"/api/v1/device-tasks/{prepared.TaskId:D}/user-input/codex-input?executionId={prepared.ExecutionId:D}&requestIdIsString=true");
        request.Headers.Add("X-Lease-Owner", prepared.LeaseOwner);
        return await client.SendAsync(request);
    }

    private static async Task<long> ReadExecutionVersionAsync(TestApplicationFactory factory, Guid executionId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<JarvisDbContext>()
            .TaskExecutions.Where(item => item.Id == executionId).Select(item => item.Version).SingleAsync();
    }

    private sealed record PreparedContinuation(
        Guid DeviceId,
        string DeviceCredential,
        Guid TaskId,
        Guid ExecutionId,
        Guid InputId,
        string LeaseOwner,
        string ThreadId,
        string TurnId);

    private sealed record ContinuationAudit(
        Guid ContinuationInputId,
        string ThreadId,
        string PreviousTurnId,
        string? NewTurnId = null);
}
