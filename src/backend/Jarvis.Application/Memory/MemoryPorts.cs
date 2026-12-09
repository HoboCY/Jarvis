using Jarvis.Contracts;

namespace Jarvis.Application.Memory;

public enum MemoryOperationStatus
{
    Succeeded,
    Replayed,
    Conflict,
    Invalid,
    NotFound
}

public sealed record MemoryOperation<T>(
    MemoryOperationStatus Status,
    T? Value = default,
    string? Detail = null);

public sealed record MemoryFactContextItem(
    string Key,
    string Value,
    bool Sensitive,
    long EntityVersion,
    Guid MemoryId);

public interface IMemoryStore
{
    Task<MemoryOperation<MemoryFactSaveResponse>> SaveAsync(
        Guid userId,
        string idempotencyKey,
        string requestHash,
        CreateMemoryFactRequest request,
        bool allowSensitive,
        CancellationToken cancellationToken);

    Task<MemoryOperation<MemoryFactRetractResponse>> RetractAsync(
        Guid userId,
        Guid memoryId,
        string idempotencyKey,
        string requestHash,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<MemoryFactContextItem>> GetActiveForContextAsync(
        Guid userId,
        CancellationToken cancellationToken,
        int maxItems = 100);

    Task<IReadOnlyList<MemoryFactContextItem>> GetRelevantForContextAsync(
        Guid userId,
        string? queryText,
        ReadOnlyMemory<float>? queryEmbedding,
        string? embeddingModel,
        CancellationToken cancellationToken,
        int maxItems = 100);

    Task<bool> HasEmbeddedActiveFactsAsync(
        Guid userId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<(Guid Id, string Key, string Value)>> ListActiveMissingEmbeddingAsync(
        Guid userId,
        int limit,
        CancellationToken cancellationToken);

    Task UpdateEmbeddingsAsync(
        IReadOnlyList<(Guid Id, byte[] EmbeddingBytes, string Model, int Dimensions)> updates,
        CancellationToken cancellationToken);

    Task<(int ActiveCount, int EmbeddedCount)> GetEmbeddingCountsAsync(
        Guid userId,
        CancellationToken cancellationToken);
}
