using System.Data;
using System.Data.Common;
using System.Text.Json;
using Jarvis.Application.Knowledge;
using Jarvis.Domain.Knowledge;
using Jarvis.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Jarvis.Infrastructure.Knowledge;

public sealed class EfKnowledgeStore(JarvisDbContext db) : IKnowledgeStore
{
    private const float MinVectorSimilarity = 0.15f;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<KnowledgeDocument>> ListDocumentsAsync(
        Guid userId,
        KnowledgeSourceKind? sourceKind,
        string? tag,
        int limit,
        CancellationToken cancellationToken)
    {
        var query = db.KnowledgeDocuments.AsNoTracking()
            .Where(d => d.UserId == userId);

        if (sourceKind is not null)
        {
            query = query.Where(d => d.SourceKind == sourceKind.Value);
        }

        var items = await query
            .OrderByDescending(d => d.UpdatedAtMs)
            .Take(string.IsNullOrWhiteSpace(tag) ? limit : 500)
            .ToListAsync(cancellationToken);

        if (!string.IsNullOrWhiteSpace(tag))
        {
            items = items
                .Where(d => HasTag(d.TagsJson, tag))
                .Take(limit)
                .ToList();
        }

        return items;
    }

    public Task<KnowledgeDocument?> GetDocumentAsync(
        Guid userId,
        Guid documentId,
        CancellationToken cancellationToken) =>
        db.KnowledgeDocuments.SingleOrDefaultAsync(
            d => d.Id == documentId && d.UserId == userId,
            cancellationToken);

    public Task<KnowledgeDocument?> FindBySourceRefAsync(
        Guid userId,
        KnowledgeSourceKind sourceKind,
        string sourceRef,
        CancellationToken cancellationToken) =>
        db.KnowledgeDocuments.SingleOrDefaultAsync(
            d => d.UserId == userId && d.SourceKind == sourceKind && d.SourceRef == sourceRef,
            cancellationToken);

    public Task<KnowledgeDocument?> FindBySha256Async(
        Guid userId,
        KnowledgeSourceKind sourceKind,
        string contentSha256,
        CancellationToken cancellationToken) =>
        db.KnowledgeDocuments.AsNoTracking().FirstOrDefaultAsync(
            d => d.UserId == userId && d.SourceKind == sourceKind && d.ContentSha256 == contentSha256,
            cancellationToken);

    public async Task<IReadOnlyList<KnowledgeDocument>> ListByFolderSourceAsync(
        Guid userId,
        Guid folderSourceId,
        CancellationToken cancellationToken) =>
        await db.KnowledgeDocuments
            .Where(d => d.UserId == userId && d.FolderSourceId == folderSourceId)
            .ToListAsync(cancellationToken);

    public async Task SaveDocumentWithChunksAsync(
        KnowledgeDocument document,
        IReadOnlyList<KnowledgeChunk> chunks,
        bool isNewDocument,
        CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        if (isNewDocument)
        {
            db.KnowledgeDocuments.Add(document);
        }
        else if (db.Entry(document).State == EntityState.Detached)
        {
            db.KnowledgeDocuments.Update(document);
        }

        if (!isNewDocument)
        {
            await db.KnowledgeChunks
                .Where(c => c.DocumentId == document.Id)
                .ExecuteDeleteAsync(cancellationToken);

            await db.Database.ExecuteSqlRawAsync(
                "DELETE FROM \"KnowledgeChunksFts\" WHERE \"DocumentId\" = {0};",
                [FormatSqliteGuid(document.Id)],
                cancellationToken);
        }

        if (chunks.Count > 0)
        {
            db.KnowledgeChunks.AddRange(chunks);
        }

        await db.SaveChangesAsync(cancellationToken);

        var titleTokens = CjkSearchTokenizer.BuildIndexText(document.Title);
        var docIdText = FormatSqliteGuid(document.Id);
        var userIdText = FormatSqliteGuid(document.UserId);

        foreach (var chunk in chunks)
        {
            var headingTokens = CjkSearchTokenizer.BuildIndexText(chunk.HeadingPath);
            var bodyTokens = CjkSearchTokenizer.BuildIndexText(chunk.Content);
            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO \"KnowledgeChunksFts\" (\"ChunkId\", \"UserId\", \"DocumentId\", \"Title\", \"HeadingPath\", \"SearchText\") VALUES ({0}, {1}, {2}, {3}, {4}, {5});",
                [FormatSqliteGuid(chunk.Id), userIdText, docIdText, titleTokens, headingTokens, bodyTokens],
                cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<bool> DeleteDocumentAsync(
        Guid userId,
        Guid documentId,
        CancellationToken cancellationToken)
    {
        var doc = await db.KnowledgeDocuments.SingleOrDefaultAsync(
            d => d.Id == documentId && d.UserId == userId,
            cancellationToken);
        if (doc is null)
        {
            return false;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlRawAsync(
            "DELETE FROM \"KnowledgeChunksFts\" WHERE \"DocumentId\" = {0};",
            [FormatSqliteGuid(documentId)],
            cancellationToken);
        db.KnowledgeDocuments.Remove(doc);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<HybridFusionResult> HybridSearchAsync(
        Guid userId,
        string? ftsMatchQuery,
        ReadOnlyMemory<float>? queryEmbedding,
        string? embeddingModel,
        int topK,
        KnowledgeSourceKind? sourceKind,
        string? tag,
        CancellationToken cancellationToken)
    {
        var candidateLimit = Math.Max(topK * 4, 24);
        var ftsCandidates = string.IsNullOrWhiteSpace(ftsMatchQuery)
            ? []
            : await SearchFtsAsync(userId, ftsMatchQuery, sourceKind, tag, candidateLimit, cancellationToken);

        var vectorCandidates = queryEmbedding is { IsEmpty: false } && !string.IsNullOrWhiteSpace(embeddingModel)
            ? await SearchVectorAsync(userId, queryEmbedding.Value, embeddingModel, sourceKind, tag, candidateLimit, cancellationToken)
            : [];

        return HybridRanker.Fuse(ftsCandidates, vectorCandidates, topK);
    }

    private async Task<IReadOnlyList<RankedCandidate>> SearchFtsAsync(
        Guid userId,
        string ftsMatchQuery,
        KnowledgeSourceKind? sourceKind,
        string? tag,
        int limit,
        CancellationToken cancellationToken)
    {
        var connection = db.Database.GetDbConnection();
        var shouldClose = connection.State != ConnectionState.Open;
        if (shouldClose)
        {
            await connection.OpenAsync(cancellationToken);
        }

        try
        {
            await using var command = connection.CreateCommand();
            command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
            command.CommandText = """
                SELECT c."Id", c."DocumentId", d."Title", d."SourceKind", d."SourceRef", c."HeadingPath", c."ChunkIndex", c."Content", d."TagsJson",
                       -bm25("KnowledgeChunksFts", 0.0, 0.0, 0.0, 4.0, 2.0, 1.0) AS "FtsScore"
                FROM "KnowledgeChunksFts"
                INNER JOIN "KnowledgeChunks" c ON c."Id" = "KnowledgeChunksFts"."ChunkId"
                INNER JOIN "KnowledgeDocuments" d ON d."Id" = c."DocumentId"
                WHERE "KnowledgeChunksFts" MATCH @query
                  AND "KnowledgeChunksFts"."UserId" = @userId
                  AND (@sourceKind IS NULL OR d."SourceKind" = @sourceKind)
                ORDER BY "FtsScore" DESC
                LIMIT @limit;
                """;

            AddParam(command, "@query", ftsMatchQuery);
            AddParam(command, "@userId", FormatSqliteGuid(userId));
            AddParam(command, "@sourceKind", sourceKind?.ToString());
            AddParam(command, "@limit", string.IsNullOrWhiteSpace(tag) ? limit : limit * 3);

            var results = new List<RankedCandidate>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var tagsJson = reader.GetString(8);
                if (!string.IsNullOrWhiteSpace(tag) && !HasTag(tagsJson, tag))
                {
                    continue;
                }

                var chunkId = ParseGuid(reader.GetValue(0));
                var documentId = ParseGuid(reader.GetValue(1));
                var sourceKindRaw = reader.GetString(3);
                var parsedKind = Enum.TryParse<KnowledgeSourceKind>(sourceKindRaw, true, out var sk)
                    ? KnowledgeService.ToWireSourceKind(sk)
                    : sourceKindRaw.ToLowerInvariant();

                results.Add(new RankedCandidate(
                    chunkId,
                    documentId,
                    reader.GetString(2),
                    parsedKind,
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.IsDBNull(5) ? null : reader.GetString(5),
                    reader.GetInt32(6),
                    reader.GetString(7),
                    DeserializeTags(tagsJson),
                    reader.GetDouble(9)));

                if (results.Count >= limit)
                {
                    break;
                }
            }

            return results;
        }
        catch (DbException)
        {
            return [];
        }
        finally
        {
            if (shouldClose)
            {
                await connection.CloseAsync();
            }
        }
    }

    private async Task<IReadOnlyList<RankedCandidate>> SearchVectorAsync(
        Guid userId,
        ReadOnlyMemory<float> queryEmbedding,
        string embeddingModel,
        KnowledgeSourceKind? sourceKind,
        string? tag,
        int limit,
        CancellationToken cancellationToken)
    {
        var rows = await (
            from chunk in db.KnowledgeChunks.AsNoTracking()
            join doc in db.KnowledgeDocuments.AsNoTracking() on chunk.DocumentId equals doc.Id
            where chunk.UserId == userId
                && chunk.EmbeddingBytes != null
                && chunk.EmbeddingModel == embeddingModel
                && (sourceKind == null || doc.SourceKind == sourceKind.Value)
            select new
            {
                chunk.Id,
                chunk.DocumentId,
                doc.Title,
                doc.SourceKind,
                doc.SourceRef,
                chunk.HeadingPath,
                chunk.ChunkIndex,
                chunk.Content,
                doc.TagsJson,
                chunk.EmbeddingBytes
            })
            .ToListAsync(cancellationToken);

        var querySpan = queryEmbedding.Span;
        var scored = new List<RankedCandidate>();
        foreach (var row in rows)
        {
            if (!string.IsNullOrWhiteSpace(tag) && !HasTag(row.TagsJson, tag))
            {
                continue;
            }

            var vecSpan = VectorMath.FromBytes(row.EmbeddingBytes);
            var sim = VectorMath.CosineSimilarity(querySpan, vecSpan);
            if (sim < MinVectorSimilarity)
            {
                continue;
            }

            scored.Add(new RankedCandidate(
                row.Id,
                row.DocumentId,
                row.Title,
                KnowledgeService.ToWireSourceKind(row.SourceKind),
                row.SourceRef,
                row.HeadingPath,
                row.ChunkIndex,
                row.Content,
                DeserializeTags(row.TagsJson),
                sim));
        }

        return scored
            .OrderByDescending(c => c.RawScore)
            .Take(limit)
            .ToArray();
    }

    public async Task<IReadOnlyList<KnowledgeFolderSource>> ListFolderSourcesAsync(
        Guid userId,
        CancellationToken cancellationToken) =>
        await db.KnowledgeFolderSources.AsNoTracking()
            .Where(s => s.UserId == userId)
            .OrderBy(s => s.Name)
            .ToListAsync(cancellationToken);

    public Task<KnowledgeFolderSource?> GetFolderSourceAsync(
        Guid userId,
        Guid sourceId,
        CancellationToken cancellationToken) =>
        db.KnowledgeFolderSources.SingleOrDefaultAsync(
            s => s.Id == sourceId && s.UserId == userId,
            cancellationToken);

    public Task<KnowledgeFolderSource?> FindFolderSourceByNameAsync(
        Guid userId,
        string name,
        CancellationToken cancellationToken) =>
        db.KnowledgeFolderSources.AsNoTracking().SingleOrDefaultAsync(
            s => s.UserId == userId && s.Name == name,
            cancellationToken);

    public async Task SaveFolderSourceAsync(
        KnowledgeFolderSource source,
        bool isNew,
        CancellationToken cancellationToken)
    {
        if (isNew)
        {
            db.KnowledgeFolderSources.Add(source);
        }
        else if (db.Entry(source).State == EntityState.Detached)
        {
            db.KnowledgeFolderSources.Update(source);
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<bool> DeleteFolderSourceAsync(
        Guid userId,
        Guid sourceId,
        CancellationToken cancellationToken)
    {
        var source = await db.KnowledgeFolderSources.SingleOrDefaultAsync(
            s => s.Id == sourceId && s.UserId == userId,
            cancellationToken);
        if (source is null)
        {
            return false;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var docIds = await db.KnowledgeDocuments
            .Where(d => d.UserId == userId && d.FolderSourceId == sourceId)
            .Select(d => d.Id)
            .ToListAsync(cancellationToken);

        foreach (var docId in docIds)
        {
            await db.Database.ExecuteSqlRawAsync(
                "DELETE FROM \"KnowledgeChunksFts\" WHERE \"DocumentId\" = {0};",
                [FormatSqliteGuid(docId)],
                cancellationToken);
        }

        db.KnowledgeFolderSources.Remove(source);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<IReadOnlyList<KnowledgeFolderSource>> ListDueFolderSourcesAsync(
        long nowMs,
        CancellationToken cancellationToken)
    {
        var enabled = await db.KnowledgeFolderSources.AsNoTracking()
            .Where(s => s.Enabled && s.AutoSyncIntervalMinutes > 0)
            .ToListAsync(cancellationToken);

        return enabled
            .Where(s => s.LastSyncedAtMs is null
                || nowMs - s.LastSyncedAtMs.Value >= s.AutoSyncIntervalMinutes * 60_000L)
            .ToArray();
    }

    public async Task<KnowledgeStatusCounts> GetStatusCountsAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        var docCount = await db.KnowledgeDocuments.CountAsync(d => d.UserId == userId, cancellationToken);
        var chunkCount = await db.KnowledgeChunks.CountAsync(c => c.UserId == userId, cancellationToken);
        var embeddedChunkCount = await db.KnowledgeChunks.CountAsync(
            c => c.UserId == userId && c.EmbeddingBytes != null,
            cancellationToken);
        var folderCount = await db.KnowledgeFolderSources.CountAsync(s => s.UserId == userId, cancellationToken);

        return new KnowledgeStatusCounts(docCount, chunkCount, embeddedChunkCount, folderCount);
    }

    public async Task<IReadOnlyList<KnowledgeChunkEmbeddingTarget>> ListChunksMissingEmbeddingAsync(
        Guid userId,
        int limit,
        CancellationToken cancellationToken) =>
        await db.KnowledgeChunks.AsNoTracking()
            .Where(c => c.UserId == userId && c.EmbeddingBytes == null)
            .OrderBy(c => c.CreatedAtMs)
            .Take(Math.Clamp(limit, 1, 1_000))
            .Select(c => new KnowledgeChunkEmbeddingTarget(c.Id, c.Content))
            .ToListAsync(cancellationToken);

    public async Task UpdateChunkEmbeddingsAsync(
        IReadOnlyList<(Guid ChunkId, byte[] EmbeddingBytes, string Model, int Dimensions)> updates,
        CancellationToken cancellationToken)
    {
        if (updates.Count == 0)
        {
            return;
        }

        var ids = updates.Select(u => u.ChunkId).ToArray();
        var chunks = await db.KnowledgeChunks
            .Where(c => ids.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, cancellationToken);

        foreach (var (chunkId, bytes, model, dimensions) in updates)
        {
            if (chunks.TryGetValue(chunkId, out var chunk))
            {
                chunk.SetEmbedding(bytes, model, dimensions);
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private static bool HasTag(string tagsJson, string targetTag)
    {
        foreach (var tag in DeserializeTags(tagsJson))
        {
            if (string.Equals(tag, targetTag, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string[] DeserializeTags(string tagsJson)
    {
        try
        {
            return JsonSerializer.Deserialize<string[]>(tagsJson, JsonOptions) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static void AddParam(DbCommand command, string name, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }

    private static string FormatSqliteGuid(Guid id) => id.ToString("D").ToUpperInvariant();

    private static Guid ParseGuid(object raw) => raw switch
    {
        Guid g => g,
        string s => Guid.Parse(s),
        byte[] b => new Guid(b),
        _ => Guid.Parse(raw.ToString()!)
    };
}
