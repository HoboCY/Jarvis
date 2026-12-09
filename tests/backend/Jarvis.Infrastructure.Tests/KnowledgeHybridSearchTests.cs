using Jarvis.Application.Knowledge;
using Jarvis.Contracts;
using Jarvis.Domain.Conversations;
using Jarvis.Domain.Identity;
using Jarvis.Domain.Knowledge;
using Jarvis.Infrastructure.Data;
using Jarvis.Infrastructure.Idempotency;
using Jarvis.Infrastructure.Knowledge;
using Jarvis.Infrastructure.Memory;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;

namespace Jarvis.Infrastructure.Tests;

public sealed class KnowledgeHybridSearchTests
{
    [Fact]
    public async Task SqliteFts5AndVectorHybridSearchAndCascadeDeleteWork()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"jarvis-kb-infra-{Guid.NewGuid():N}.db");
        try
        {
            var options = new DbContextOptionsBuilder<JarvisDbContext>()
                .UseSqlite($"Data Source={dbPath}")
                .Options;

            await using var db = new JarvisDbContext(options);
            await db.Database.MigrateAsync();

            var userId = Guid.CreateVersion7();
            db.Users.Add(User.Create(userId, "Test", "zh-CN", "Asia/Shanghai", 1000));
            await db.SaveChangesAsync();

            var store = new EfKnowledgeStore(db);
            var embedder = new DeterministicEmbeddingGenerator();
            var service = new KnowledgeService(store, embedder, new FileSystemKnowledgeFolderReader(), TimeProvider.System);

            var doc1 = await service.CreateNoteAsync(
                userId,
                new UpsertKnowledgeNoteRequest(
                    "VPS 续费记录",
                    "## 服务器\nDMIT 美西 CN2 GIA 服务器每月 10 号续费。",
                    ["vps", "infra"]),
                CancellationToken.None);
            Assert.Equal(KnowledgeOperationStatus.Succeeded, doc1.Status);

            var doc2 = await service.CreateNoteAsync(
                userId,
                new UpsertKnowledgeNoteRequest(
                    "咖啡冲煮参数",
                    "## 手冲\n水温 92 度，粉水比 1:15，总萃取时间两分半。",
                    ["life"]),
                CancellationToken.None);
            Assert.Equal(KnowledgeOperationStatus.Succeeded, doc2.Status);

            var search = await service.SearchAsync(
                userId,
                new KnowledgeSearchRequest("DMIT 续费", TopK: 5),
                CancellationToken.None);

            Assert.Equal(KnowledgeOperationStatus.Succeeded, search.Status);
            Assert.Equal("hybrid", search.Value!.SearchMode);
            Assert.NotEmpty(search.Value.Hits);
            Assert.Equal(doc1.Value!.Id, search.Value.Hits[0].DocumentId);
            Assert.NotNull(search.Value.Hits[0].FtsScore);
            Assert.NotNull(search.Value.Hits[0].VectorScore);

            // Deleting document cleans up KnowledgeChunksFts atomically
            var deleted = await service.DeleteDocumentAsync(userId, doc1.Value.Id, CancellationToken.None);
            Assert.True(deleted);

            var afterDelete = await service.SearchAsync(
                userId,
                new KnowledgeSearchRequest("DMIT 续费", TopK: 5),
                CancellationToken.None);
            Assert.DoesNotContain(afterDelete.Value!.Hits, h => h.DocumentId == doc1.Value.Id);
        }
        finally
        {
            TryDeleteDb(dbPath);
        }
    }

    [Fact]
    public async Task EfMemoryStoreRanksRelevantMemoriesFirstWithEmbeddingsAndLexicalScore()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"jarvis-mem-infra-{Guid.NewGuid():N}.db");
        try
        {
            var options = new DbContextOptionsBuilder<JarvisDbContext>()
                .UseSqlite($"Data Source={dbPath}")
                .Options;

            await using var db = new JarvisDbContext(options);
            await db.Database.MigrateAsync();

            var userId = Guid.CreateVersion7();
            var convId = Guid.CreateVersion7();
            var msgId = Guid.CreateVersion7();
            db.Users.Add(User.Create(userId, "Test", "zh-CN", "Asia/Shanghai", 1000));
            db.Conversations.Add(Conversation.Create(convId, userId, "Test", 1000));
            db.Messages.Add(Message.CreateTypedUserMessage(msgId, convId, "请记住我的偏好", "req-1", 1, 1000));
            await db.SaveChangesAsync();

            var memoryStore = new EfMemoryStore(db, TimeProvider.System, Options.Create(new IdempotencyOptions()));
            var embedder = new DeterministicEmbeddingGenerator();
            var memoryService = new Jarvis.Application.Memory.MemoryService(memoryStore, embedder);

            await memoryService.SaveAsync(
                userId,
                "k1",
                new CreateMemoryFactRequest("coffee.preference", "手冲耶加雪菲不要加糖", msgId),
                allowSensitive: false,
                CancellationToken.None);
            await memoryService.SaveAsync(
                userId,
                "k2",
                new CreateMemoryFactRequest("vps.provider", "主力机器在 DMIT 美西", msgId),
                allowSensitive: false,
                CancellationToken.None);

            var queryVec = (await embedder.GenerateAsync(["DMIT 服务器"], CancellationToken.None))![0];
            var ranked = await memoryStore.GetRelevantForContextAsync(
                userId,
                "DMIT 服务器",
                queryVec.Values,
                queryVec.Model,
                CancellationToken.None,
                maxItems: 1);

            Assert.Single(ranked);
            Assert.Equal("vps.provider", ranked[0].Key);
        }
        finally
        {
            TryDeleteDb(dbPath);
        }
    }

    private sealed class DeterministicEmbeddingGenerator : IKnowledgeEmbeddingGenerator
    {
        public bool IsConfigured => true;
        public string ProviderName => "TestDeterministic";
        public string? ModelName => "test-det-v1";

        public Task<IReadOnlyList<EmbeddingVector>?> GenerateAsync(IReadOnlyList<string> inputs, CancellationToken cancellationToken)
        {
            var results = inputs.Select(text =>
            {
                var vec = new float[4];
                vec[0] = text.Contains("DMIT", StringComparison.OrdinalIgnoreCase) || text.Contains("服务器", StringComparison.Ordinal) ? 1.0f : 0.1f;
                vec[1] = text.Contains("咖啡", StringComparison.Ordinal) || text.Contains("手冲", StringComparison.Ordinal) ? 1.0f : 0.1f;
                vec[2] = text.Contains("续费", StringComparison.Ordinal) ? 0.6f : 0.1f;
                vec[3] = 0.2f;
                return new EmbeddingVector(vec, ModelName!, 4);
            }).ToArray();

            return Task.FromResult<IReadOnlyList<EmbeddingVector>?>(results);
        }
    }

    private static void TryDeleteDb(string path)
    {
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            var candidate = path + suffix;
            if (File.Exists(candidate))
            {
                try { File.Delete(candidate); } catch { /* ignore */ }
            }
        }
    }
}
