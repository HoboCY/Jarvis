namespace Jarvis.Domain.Tasks;

public enum TaskExecutionStatus
{
    Assigned,
    Running,
    WaitingForApproval,
    Recovering,
    Succeeded,
    Failed,
    Cancelled,
    WaitingForUserInput
}

public sealed class TaskExecution
{
    private TaskExecution()
    {
    }

    private TaskExecution(Guid id, Guid taskId, Guid? deviceId, WorkerKind workerKind, long startedAtMs)
    {
        Id = id;
        TaskId = taskId;
        DeviceId = deviceId;
        WorkerKind = workerKind;
        Status = TaskExecutionStatus.Assigned;
        StartedAtMs = startedAtMs;
    }

    public Guid Id { get; private set; }

    public Guid TaskId { get; private set; }

    public Guid? DeviceId { get; private set; }

    public WorkerKind WorkerKind { get; private set; }

    public string? ExternalExecutionId { get; private set; }

    public string? CodexThreadId { get; private set; }

    public string? CodexTurnId { get; private set; }

    public long? CodexTurnStartRequestedAtMs { get; private set; }

    public TaskExecutionStatus Status { get; private set; }

    public long StartedAtMs { get; private set; }

    public long? EndedAtMs { get; private set; }

    public string MetadataJson { get; private set; } = "{}";

    public string? ResultPayloadJson { get; private set; }

    public string ArtifactManifestJson { get; private set; } = "[]";

    public long Version { get; private set; }

    public static TaskExecution Create(
        Guid id,
        Guid taskId,
        Guid? deviceId,
        WorkerKind workerKind,
        long startedAtMs)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(id, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(taskId, Guid.Empty);
        if (deviceId is Guid emptyDeviceId && emptyDeviceId == Guid.Empty)
        {
            throw new ArgumentOutOfRangeException(nameof(deviceId));
        }

        if (workerKind == WorkerKind.Codex && deviceId is null)
        {
            throw new InvalidOperationException("Codex executions require a device.");
        }

        if (workerKind == WorkerKind.Responses && deviceId is not null)
        {
            throw new InvalidOperationException("Responses executions cannot be assigned to a device.");
        }

        ArgumentOutOfRangeException.ThrowIfNegative(startedAtMs);
        return new TaskExecution(id, taskId, deviceId, workerKind, startedAtMs);
    }

    public static TaskExecution Create(
        Guid id,
        Guid taskId,
        WorkerKind workerKind,
        long startedAtMs) => Create(id, taskId, null, workerKind, startedAtMs);

    public bool Start(long nowMs)
    {
        if (Status == TaskExecutionStatus.Running)
        {
            return false;
        }

        if (Status != TaskExecutionStatus.Assigned)
        {
            throw new InvalidOperationException($"Execution in {Status} cannot start.");
        }

        Status = TaskExecutionStatus.Running;
        StartedAtMs = Math.Min(StartedAtMs, nowMs);
        Version++;
        return true;
    }

    public bool SetCodexTurn(string threadId, string turnId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(threadId);
        ArgumentException.ThrowIfNullOrWhiteSpace(turnId);
        if (Status is TaskExecutionStatus.Succeeded or TaskExecutionStatus.Failed or TaskExecutionStatus.Cancelled)
        {
            return false;
        }

        var normalizedThreadId = threadId.Trim();
        if (CodexThreadId is not null && !string.Equals(CodexThreadId, normalizedThreadId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("An execution cannot switch to a different Codex thread.");
        }

        var normalizedTurnId = turnId.Trim();
        if (CodexTurnId is not null && !string.Equals(CodexTurnId, normalizedTurnId, StringComparison.Ordinal))
        {
            return false;
        }

        CodexThreadId = normalizedThreadId;
        CodexTurnId = normalizedTurnId;
        Version++;
        return true;
    }

    public bool MarkCodexTurnStarting(string threadId, long nowMs)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(threadId);
        ArgumentOutOfRangeException.ThrowIfNegative(nowMs);
        EnsureActive();
        var normalizedThreadId = threadId.Trim();
        if (CodexThreadId is not null && !string.Equals(CodexThreadId, normalizedThreadId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("An execution cannot switch to a different Codex thread.");
        }

        if (CodexTurnId is not null || CodexTurnStartRequestedAtMs is not null)
        {
            return false;
        }

        CodexThreadId = normalizedThreadId;
        CodexTurnStartRequestedAtMs = nowMs;
        Version++;
        return true;
    }

    public bool MarkCodexContinuationStarting(string threadId, string previousTurnId, long nowMs)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(threadId);
        ArgumentException.ThrowIfNullOrWhiteSpace(previousTurnId);
        ArgumentOutOfRangeException.ThrowIfNegative(nowMs);
        if (Status != TaskExecutionStatus.Running)
        {
            throw new InvalidOperationException("A Codex continuation requires a running execution.");
        }

        var normalizedThreadId = threadId.Trim();
        if (!string.Equals(CodexThreadId, normalizedThreadId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("A Codex continuation cannot switch to a different thread.");
        }

        if (!string.Equals(CodexTurnId, previousTurnId.Trim(), StringComparison.Ordinal))
        {
            return false;
        }

        CodexTurnId = null;
        CodexTurnStartRequestedAtMs = nowMs;
        Version++;
        return true;
    }

    public bool SetMetadata(string metadataJson)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(metadataJson);
        EnsureActive();
        if (string.Equals(MetadataJson, metadataJson, StringComparison.Ordinal))
        {
            return false;
        }

        MetadataJson = metadataJson;
        Version++;
        return true;
    }

    public bool SetExternalExecutionId(string externalExecutionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(externalExecutionId);
        EnsureActive();
        var normalized = externalExecutionId.Trim();
        if (ExternalExecutionId is not null
            && !string.Equals(ExternalExecutionId, normalized, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("An execution cannot switch to a different external execution.");
        }

        if (ExternalExecutionId is not null)
        {
            return false;
        }

        ExternalExecutionId = normalized;
        Version++;
        return true;
    }

    public bool WaitForApproval(long nowMs)
    {
        EnsureCanPause();
        Status = TaskExecutionStatus.WaitingForApproval;
        Version++;
        return true;
    }

    public bool WaitForUserInput(long nowMs)
    {
        EnsureCanPause();
        Status = TaskExecutionStatus.WaitingForUserInput;
        Version++;
        return true;
    }

    public bool Resume(long nowMs)
    {
        if (Status is not (TaskExecutionStatus.WaitingForApproval or TaskExecutionStatus.WaitingForUserInput))
        {
            throw new InvalidOperationException($"Execution in {Status} cannot resume.");
        }

        Status = TaskExecutionStatus.Running;
        Version++;
        return true;
    }

    public bool MarkRecovering(long nowMs)
    {
        if (Status is TaskExecutionStatus.Succeeded or TaskExecutionStatus.Failed or TaskExecutionStatus.Cancelled)
        {
            return false;
        }

        Status = TaskExecutionStatus.Recovering;
        Version++;
        return true;
    }

    public bool ResumeFromRecovery(long nowMs)
    {
        if (Status != TaskExecutionStatus.Recovering)
        {
            throw new InvalidOperationException($"Execution in {Status} cannot resume from recovery.");
        }

        Status = TaskExecutionStatus.Running;
        Version++;
        return true;
    }

    public bool ResumeWaitingForUserInputFromRecovery(long nowMs)
    {
        if (Status != TaskExecutionStatus.Recovering)
        {
            throw new InvalidOperationException($"Execution in {Status} cannot resume waiting for user input from recovery.");
        }

        Status = TaskExecutionStatus.WaitingForUserInput;
        Version++;
        return true;
    }

    public bool MarkSucceeded(string? resultPayloadJson, string artifactManifestJson, long nowMs)
    {
        EnsureActive();
        ArgumentException.ThrowIfNullOrWhiteSpace(artifactManifestJson);
        Status = TaskExecutionStatus.Succeeded;
        ResultPayloadJson = resultPayloadJson;
        ArtifactManifestJson = artifactManifestJson;
        EndedAtMs = nowMs;
        Version++;
        return true;
    }

    public bool MarkFailed(string metadataJson, long nowMs)
    {
        EnsureActive();
        ArgumentException.ThrowIfNullOrWhiteSpace(metadataJson);
        Status = TaskExecutionStatus.Failed;
        MetadataJson = metadataJson;
        EndedAtMs = nowMs;
        Version++;
        return true;
    }

    public bool MarkCancelled(long nowMs)
    {
        EnsureActive();
        Status = TaskExecutionStatus.Cancelled;
        EndedAtMs = nowMs;
        Version++;
        return true;
    }

    private void EnsureActive()
    {
        if (Status is TaskExecutionStatus.Succeeded or TaskExecutionStatus.Failed or TaskExecutionStatus.Cancelled)
        {
            throw new InvalidOperationException("A terminal execution cannot change state.");
        }
    }

    private void EnsureCanPause()
    {
        EnsureActive();
        if (Status != TaskExecutionStatus.Running)
        {
            throw new InvalidOperationException($"Execution in {Status} cannot pause.");
        }
    }
}
