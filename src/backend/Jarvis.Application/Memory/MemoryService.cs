using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Jarvis.Application.Knowledge;
using Jarvis.Contracts;

namespace Jarvis.Application.Memory;

public sealed class MemoryService(
    IMemoryStore store,
    IKnowledgeEmbeddingGenerator? embeddingGenerator = null)
{
    private const int MaxIdempotencyKeyLength = 200;
    private const int MaxKeyLength = 200;
    private const int MaxValueLength = 20_000;

    public async Task<MemoryOperation<MemoryFactSaveResponse>> SaveAsync(
        Guid userId,
        string? idempotencyKey,
        CreateMemoryFactRequest? request,
        bool allowSensitive,
        CancellationToken cancellationToken)
    {
        var validation = ValidateKey(idempotencyKey);
        if (validation is not null)
        {
            return Invalid<MemoryFactSaveResponse>(validation);
        }

        if (request is null
            || string.IsNullOrWhiteSpace(request.Key)
            || request.Key.Trim().Length > MaxKeyLength)
        {
            return Invalid<MemoryFactSaveResponse>("key is required and must be at most 200 characters.");
        }

        if (string.IsNullOrWhiteSpace(request.Value) || request.Value.Length > MaxValueLength)
        {
            return Invalid<MemoryFactSaveResponse>("value is required and must be at most 20000 characters.");
        }

        if (request.SourceMessageId == Guid.Empty)
        {
            return Invalid<MemoryFactSaveResponse>("sourceMessageId is required.");
        }

        var normalized = request with
        {
            Key = request.Key.Trim(),
            Value = request.Value.Trim()
        };
        var result = await store.SaveAsync(
            userId,
            idempotencyKey!.Trim(),
            RequestHash.Create(normalized),
            normalized,
            allowSensitive,
            cancellationToken);

        if (result.Status == MemoryOperationStatus.Succeeded
            && result.Value is { MemoryId: var memoryId }
            && embeddingGenerator is { IsConfigured: true })
        {
            try
            {
                var vectors = await embeddingGenerator.GenerateAsync(
                    [$"{normalized.Key}: {normalized.Value}"],
                    cancellationToken);
                if (vectors is { Count: > 0 } && vectors[0].Values.Length > 0)
                {
                    var vec = vectors[0];
                    await store.UpdateEmbeddingsAsync(
                        [(memoryId, VectorMath.ToBytes(vec.Values), vec.Model, vec.Dimensions)],
                        cancellationToken);
                }
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                // Best-effort embedding enrichment must never fail memory persistence.
            }
        }

        return result;
    }

    public async Task<MemoryOperation<MemoryFactRetractResponse>> RetractAsync(
        Guid userId,
        Guid memoryId,
        string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        var validation = ValidateKey(idempotencyKey);
        if (validation is not null)
        {
            return Invalid<MemoryFactRetractResponse>(validation);
        }

        if (memoryId == Guid.Empty)
        {
            return Invalid<MemoryFactRetractResponse>("memoryId is required.");
        }

        return await store.RetractAsync(
            userId,
            memoryId,
            idempotencyKey!.Trim(),
            RequestHash.Create(new { memoryId }),
            cancellationToken);
    }

    public async Task<MemoryFactListResponse> ListActiveAsync(
        Guid userId,
        string? query,
        int limit,
        CancellationToken cancellationToken)
    {
        var boundedLimit = Math.Clamp(limit <= 0 ? 50 : limit, 1, 200);
        var trimmedQuery = string.IsNullOrWhiteSpace(query) ? null : query.Trim();

        IReadOnlyList<MemoryFactContextItem> selected;
        if (trimmedQuery is null)
        {
            selected = await store.GetActiveForContextAsync(userId, cancellationToken, maxItems: 200);
        }
        else
        {
            var allItems = await store.GetActiveForContextAsync(userId, cancellationToken, maxItems: 200);
            var substringMatches = allItems
                .Where(item =>
                    item.Key.Contains(trimmedQuery, StringComparison.OrdinalIgnoreCase)
                    || item.Value.Contains(trimmedQuery, StringComparison.OrdinalIgnoreCase))
                .ToList();

            ReadOnlyMemory<float>? queryEmbedding = null;
            string? embeddingModel = null;
            if (embeddingGenerator is { IsConfigured: true }
                && await store.HasEmbeddedActiveFactsAsync(userId, cancellationToken))
            {
                try
                {
                    var vectors = await embeddingGenerator.GenerateAsync([trimmedQuery], cancellationToken);
                    if (vectors is { Count: > 0 } && vectors[0].Values.Length > 0)
                    {
                        queryEmbedding = vectors[0].Values;
                        embeddingModel = vectors[0].Model;
                    }
                }
                catch (Exception) when (!cancellationToken.IsCancellationRequested)
                {
                    // Fall back to lexical/substring matching.
                }
            }

            if (queryEmbedding is not null)
            {
                var semanticMatches = await store.GetRelevantForContextAsync(
                    userId,
                    trimmedQuery,
                    queryEmbedding,
                    embeddingModel,
                    cancellationToken,
                    maxItems: boundedLimit);
                var seen = new HashSet<Guid>(substringMatches.Select(m => m.MemoryId));
                foreach (var match in semanticMatches)
                {
                    if (seen.Add(match.MemoryId))
                    {
                        substringMatches.Add(match);
                    }
                }
            }

            selected = substringMatches;
        }

        return new MemoryFactListResponse(
            selected
                .Take(boundedLimit)
                .Select(item => new MemoryFactItemResponse(
                    item.MemoryId,
                    item.Key,
                    item.Value,
                    item.Sensitive,
                    item.EntityVersion))
                .ToArray());
    }

    private static string? ValidateKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return "The Idempotency-Key header is required.";
        }

        return key.Trim().Length > MaxIdempotencyKeyLength
            ? "The Idempotency-Key header is too long."
            : null;
    }

    private static MemoryOperation<T> Invalid<T>(string detail) =>
        new(MemoryOperationStatus.Invalid, Detail: detail);

    private static class RequestHash
    {
        private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

        public static string Create<T>(T value)
        {
            var json = JsonSerializer.Serialize(value, JsonOptions);
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
        }
    }
}
