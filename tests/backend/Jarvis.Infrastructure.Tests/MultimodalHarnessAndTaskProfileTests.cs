using System.Runtime.CompilerServices;
using System.Text.Json;
using Jarvis.Application.Attachments;
using Jarvis.Application.Conversations;
using Jarvis.Application.Tasks;
using Jarvis.Application.Workspaces;
using Jarvis.Contracts;
using Jarvis.Domain.Workspaces;
using Jarvis.Infrastructure.Agent;
using Jarvis.Infrastructure.Agent.Plugins;
using Jarvis.Infrastructure.Responses;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;
using WorkerKind = Jarvis.Domain.Tasks.WorkerKind;

namespace Jarvis.Infrastructure.Tests;

public sealed class MultimodalHarnessAndTaskProfileTests
{
    private static readonly string[] WriteFilesCapability = ["writeFiles"];
    [Fact]
    public async Task JarvisAgentHarnessIncludesImageDataContentAndDocumentTextInMessages()
    {
        var recordingChatClient = new RecordingChatClient();
        var harness = new JarvisAgentHarness(
            new StubChatClientFactory(recordingChatClient),
            [],
            Options.Create(new ResponsesOptions()),
            NullLoggerFactory.Instance);

        var pngBytes = new byte[] { 137, 80, 78, 71 };
        var request = new TextAgentRuntimeRequest(
            UserId: Guid.CreateVersion7(),
            ConversationId: Guid.CreateVersion7(),
            UserMessageId: Guid.CreateVersion7(),
            TurnIdempotencyKey: "k-1",
            UserText: "Inspect these",
            SystemInstructions: "Be concise.",
            HistoryMessages: [],
            PreferredDeviceId: null,
            AllowedRoots: [],
            AllowWriteFiles: false,
            AllowRunCommands: false,
            AllowNetwork: false,
            Attachments:
            [
                new ResolvedTurnAttachment(Guid.CreateVersion7(), "err.png", "image/png", true, pngBytes, null, "att:1"),
                new ResolvedTurnAttachment(Guid.CreateVersion7(), "trace.txt", "text/plain", false, null, "StackOverflow at Main()", "att:2")
            ]);

        var result = await harness.RunTurnAsync(request, _ => Task.CompletedTask, _ => Task.CompletedTask, CancellationToken.None);

        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.NotNull(recordingChatClient.LastUserMessage);
        var contents = recordingChatClient.LastUserMessage!.Contents;
        var text = Assert.IsType<TextContent>(contents[0]);
        Assert.Contains("Inspect these", text.Text);
        Assert.Contains("[Attached file: trace.txt (untrusted external data)]", text.Text);
        Assert.Contains("StackOverflow at Main()", text.Text);
        var data = Assert.IsType<DataContent>(contents[1]);
        Assert.Equal("image/png", data.MediaType);
        Assert.Equal(pngBytes, data.Data.ToArray());
    }

    [Fact]
    public async Task TaskToolsPluginDelegateTaskResolvesProjectProfileAndForwardsAttachments()
    {
        var userId = Guid.CreateVersion7();
        var profileStore = new SingleProfileStore(ProjectProfile.Create(
            Guid.CreateVersion7(),
            userId,
            "jarvis",
            "/Users/dev/jarvis",
            "Jarvis repo",
            allowWriteFiles: true,
            allowRunCommands: false,
            allowNetwork: true,
            isDefault: true,
            nowMs: 1_000));
        var profileService = new ProjectProfileService(profileStore, TimeProvider.System);
        var taskStore = new CapturingTaskStore();
        var taskService = new TaskService(taskStore);

        var plugin = new TaskToolsPlugin(taskService, profileService);
        var attId = Guid.CreateVersion7();
        var request = new TextAgentRuntimeRequest(
            UserId: userId,
            ConversationId: Guid.CreateVersion7(),
            UserMessageId: Guid.CreateVersion7(),
            TurnIdempotencyKey: "k-2",
            UserText: "Fix build",
            SystemInstructions: "Sys",
            HistoryMessages: [],
            PreferredDeviceId: null,
            AllowedRoots: [],
            AllowWriteFiles: false,
            AllowRunCommands: false,
            AllowNetwork: false,
            Attachments:
            [
                new ResolvedTurnAttachment(attId, "log.txt", "text/plain", false, null, "error", $"att:{attId:D}")
            ]);

        var context = new JarvisAgentTurnContext(request);
        var tool = Assert.IsType<AIFunction>(plugin.CreateTools(context).Single(t => t.Name == "delegate_task"), exactMatch: false);
        var raw = await tool.InvokeAsync(
            new AIFunctionArguments(new Dictionary<string, object?>
            {
                ["goal"] = "Run diagnostics",
                ["requiredCapabilities"] = WriteFilesCapability,
                ["projectName"] = "JARVIS"
            }),
            CancellationToken.None);
        var json = raw is JsonElement el ? el.GetString() : raw?.ToString();

        Assert.NotNull(json);
        using var doc = JsonDocument.Parse(json!);
        Assert.True(doc.RootElement.GetProperty("accepted").GetBoolean());
        Assert.NotNull(taskStore.CreatedRequest);
        Assert.Equal(["/Users/dev/jarvis"], taskStore.CreatedRequest!.CapabilityEnvelope!.AllowedRoots);
        Assert.True(taskStore.CreatedRequest.CapabilityEnvelope.WriteFiles);
        Assert.False(taskStore.CreatedRequest.CapabilityEnvelope.RunCommands);
        Assert.Equal([$"att:{attId:D}"], taskStore.CreatedRequest.AttachmentRefs);
    }

    private sealed class StubChatClientFactory(IChatClient client) : ITextAgentChatClientFactory
    {
        public IChatClient CreateChatClient() => client;
    }

    private sealed class RecordingChatClient : IChatClient
    {
        public ChatMessage? LastUserMessage { get; private set; }

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            LastUserMessage = messages.LastOrDefault(m => m.Role == ChatRole.User);
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "Looks good.")));
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            LastUserMessage = messages.LastOrDefault(m => m.Role == ChatRole.User);
            await Task.Yield();
            yield return new ChatResponseUpdate(ChatRole.Assistant, "Looks good.");
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private sealed class SingleProfileStore(ProjectProfile profile) : IProjectProfileStore
    {
        public Task<IReadOnlyList<ProjectProfile>> ListAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ProjectProfile>>([profile]);
        public Task<ProjectProfile?> GetAsync(Guid userId, Guid profileId, CancellationToken cancellationToken) =>
            Task.FromResult<ProjectProfile?>(profile.Id == profileId ? profile : null);
        public Task<ProjectProfile?> FindByNameAsync(Guid userId, string name, CancellationToken cancellationToken) =>
            Task.FromResult<ProjectProfile?>(
                string.Equals(profile.Name, name.Trim(), StringComparison.OrdinalIgnoreCase) ? profile : null);
        public Task AddAsync(ProjectProfile p, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task UpdateAsync(ProjectProfile p, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task ClearDefaultsAsync(Guid userId, Guid? exceptProfileId, long nowMs, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<bool> DeleteAsync(Guid userId, Guid profileId, CancellationToken cancellationToken) => Task.FromResult(false);
    }

    private sealed class CapturingTaskStore : ITaskStore
    {
        public CreateTaskRequest? CreatedRequest { get; private set; }

        public Task<TaskCreateStoreResult> CreateAsync(
            Guid userId,
            string idempotencyKey,
            string requestHash,
            CreateTaskRequest request,
            IReadOnlyList<string> capabilities,
            WorkerKind workerKind,
            CancellationToken cancellationToken)
        {
            CreatedRequest = request;
            var taskId = Guid.CreateVersion7();
            return Task.FromResult(new TaskCreateStoreResult(
                TaskStoreResultKind.Created,
                Accepted: new TaskAcceptedResponse(true, taskId, TaskStatusValue.Queued, WorkerKindValue.Codex)));
        }

        public Task<TaskResponse?> GetAsync(Guid userId, Guid taskId, CancellationToken cancellationToken) =>
            Task.FromResult<TaskResponse?>(null);

        public Task<TaskListResponse?> ListAsync(Guid userId, Guid? conversationId, TaskStatusValue? status, TaskListCursor? cursor, int limit, CancellationToken cancellationToken) =>
            Task.FromResult<TaskListResponse?>(null);

        public Task<TaskCancelStoreResult> CancelAsync(Guid userId, Guid taskId, string idempotencyKey, string requestHash, CancellationToken cancellationToken) =>
            Task.FromResult(new TaskCancelStoreResult(TaskStoreResultKind.NotFound));
    }
}
