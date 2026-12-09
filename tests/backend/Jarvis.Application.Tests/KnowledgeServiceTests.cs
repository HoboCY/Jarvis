using System.Globalization;
using System.Text;
using Jarvis.Application.Knowledge;
using Jarvis.Contracts;
using Jarvis.Domain.Knowledge;
using Xunit;

namespace Jarvis.Application.Tests;

public sealed class KnowledgeServiceTests
{
    [Fact]
    public void VectorMathRoundTripsAndComputesCosineSimilarity()
    {
        var a = new[] { 1f, 0f, 0f, 0f };
        var b = new[] { 1f, 0f, 0f, 0f };
        var c = new[] { 0f, 1f, 0f, 0f };

        var bytes = VectorMath.ToBytes(a);
        var restored = VectorMath.FromBytes(bytes);

        Assert.Equal(a, restored.ToArray());
        Assert.InRange(VectorMath.CosineSimilarity(a, b), 0.999f, 1.001f);
        Assert.InRange(VectorMath.CosineSimilarity(a, c), -0.001f, 0.001f);
        Assert.Equal(0f, VectorMath.CosineSimilarity(a, [1f, 2f]));
    }

    [Fact]
    public void CjkSearchTokenizerHandlesChineseEnglishAndUnsafeCharacters()
    {
        var indexed = CjkSearchTokenizer.BuildIndexText("个人知识库 HybridSearch 设计");
        Assert.Contains("个", indexed);
        Assert.Contains("个人", indexed);
        Assert.Contains("知识", indexed);
        Assert.Contains("hybridsearch", indexed);

        var match = CjkSearchTokenizer.BuildFtsMatchQuery("知识库: (\"ADR-021\" OR *)");
        Assert.NotNull(match);
        Assert.Contains("\"知识\"", match);
        Assert.Contains("\"识库\"", match);
        Assert.Contains("\"adr-021\"", match);
        Assert.DoesNotContain("*", match);

        var singleCjk = CjkSearchTokenizer.BuildFtsMatchQuery("库");
        Assert.Equal("\"库\"", singleCjk);

        var overlap = CjkSearchTokenizer.ComputeLexicalOverlap("DMIT 账单", "dmit.vps_bill: DMIT 服务器账单 10 号到期");
        Assert.True(overlap > 0.5);
    }

    [Fact]
    public void KnowledgeChunkerPreservesHeadingsAndSplitsLongBodies()
    {
        var sb = new StringBuilder();
        sb.AppendLine("# 总览");
        sb.AppendLine("这是第一段概述。");
        sb.AppendLine();
        sb.AppendLine("## 混合检索");
        for (var i = 0; i < 20; i++)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"第 {i} 段详细说明：SQLite FTS5 与向量检索通过 RRF 融合排序，确保中文和英文都能准确召回。");
            sb.AppendLine();
        }

        var chunks = KnowledgeChunker.Chunk(sb.ToString(), targetChars: 300, maxChars: 450, overlapChars: 60);
        Assert.True(chunks.Count >= 3);
        Assert.Equal("总览", chunks[0].HeadingPath);
        Assert.Contains(chunks, c => c.HeadingPath == "总览 > 混合检索");
    }

    [Fact]
    public void HybridRankerFusesFtsAndVectorCandidates()
    {
        var docId = Guid.NewGuid();
        var chunkA = Guid.NewGuid();
        var chunkB = Guid.NewGuid();

        var fts = new[]
        {
            new RankedCandidate(chunkA, docId, "A", "note", null, null, 0, "alpha", [], 5.0),
            new RankedCandidate(chunkB, docId, "B", "note", null, null, 1, "beta", [], 3.0)
        };
        var vec = new[]
        {
            new RankedCandidate(chunkB, docId, "B", "note", null, null, 1, "beta", [], 0.92),
            new RankedCandidate(chunkA, docId, "A", "note", null, null, 0, "alpha", [], 0.55)
        };

        var fused = HybridRanker.Fuse(fts, vec, 5);
        Assert.Equal("hybrid", fused.SearchMode);
        Assert.Equal(2, fused.Hits.Count);
        Assert.Equal(chunkB, fused.Hits[0].ChunkId); // higher vector weight puts B first
        Assert.NotNull(fused.Hits[0].FtsScore);
        Assert.NotNull(fused.Hits[0].VectorScore);
    }

    [Fact]
    public async Task KnowledgeServiceDegradesGracefullyWhenEmbeddingThrowsAndSyncsFolders()
    {
        var store = new InMemoryKnowledgeStore();
        var failingEmbedder = new ThrowingEmbeddingGenerator();
        var folderReader = new FakeFolderReader(
        [
            new ScannedFolderFile("notes/a.md", "a.md", "text/markdown", "# 笔记A\n内容A", "sha-a1"),
            new ScannedFolderFile("notes/b.md", "b.md", "text/markdown", "# 笔记B\n内容B", "sha-b1")
        ]);

        var service = new KnowledgeService(store, failingEmbedder, folderReader, TimeProvider.System);
        var userId = Guid.CreateVersion7();

        var noteResult = await service.CreateNoteAsync(
            userId,
            new UpsertKnowledgeNoteRequest("测试笔记", "这是一段正文", ["tag1"]),
            CancellationToken.None);
        Assert.Equal(KnowledgeOperationStatus.Succeeded, noteResult.Status);
        Assert.Equal(1, noteResult.Value!.ChunkCount);

        var folderResult = await service.CreateFolderSourceAsync(
            userId,
            new UpsertKnowledgeFolderSourceRequest("Vault", "/tmp/vault"),
            CancellationToken.None);
        Assert.Equal(KnowledgeOperationStatus.Succeeded, folderResult.Status);

        var sync1 = await service.SyncFolderSourceAsync(userId, folderResult.Value!.Id, CancellationToken.None);
        Assert.Equal(KnowledgeOperationStatus.Succeeded, sync1.Status);
        Assert.Equal(2, sync1.Value!.AddedDocuments);

        // Second sync with one modified and one deleted file
        folderReader.Files =
        [
            new ScannedFolderFile("notes/a.md", "a.md", "text/markdown", "# 笔记A\n内容A-v2", "sha-a2")
        ];
        var sync2 = await service.SyncFolderSourceAsync(userId, folderResult.Value!.Id, CancellationToken.None);
        Assert.Equal(1, sync2.Value!.UpdatedDocuments);
        Assert.Equal(1, sync2.Value!.DeletedDocuments);
    }

    private sealed class ThrowingEmbeddingGenerator : IKnowledgeEmbeddingGenerator
    {
        public bool IsConfigured => true;
        public string ProviderName => "Fake";
        public string? ModelName => "fake-emb";
        public Task<IReadOnlyList<EmbeddingVector>?> GenerateAsync(IReadOnlyList<string> inputs, CancellationToken cancellationToken) =>
            throw new HttpRequestException("Simulated upstream outage");
    }

    private sealed class FakeFolderReader(IReadOnlyList<ScannedFolderFile> initial) : IKnowledgeFolderReader
    {
        public IReadOnlyList<ScannedFolderFile> Files { get; set; } = initial;
        public IReadOnlyList<ScannedFolderFile> ScanDirectory(string rootPath, IReadOnlySet<string> allowedExtensions, int maxFiles, long maxFileBytes) => Files;
    }

    private sealed class InMemoryKnowledgeStore : IKnowledgeStore
    {
        private readonly List<KnowledgeDocument> _docs = [];
        private readonly List<KnowledgeChunk> _chunks = [];
        private readonly List<KnowledgeFolderSource> _folders = [];

        public Task<IReadOnlyList<KnowledgeDocument>> ListDocumentsAsync(Guid userId, KnowledgeSourceKind? sourceKind, string? tag, int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<KnowledgeDocument>>(_docs.Where(d => d.UserId == userId).Take(limit).ToArray());

        public Task<KnowledgeDocument?> GetDocumentAsync(Guid userId, Guid documentId, CancellationToken cancellationToken) =>
            Task.FromResult(_docs.SingleOrDefault(d => d.UserId == userId && d.Id == documentId));

        public Task<KnowledgeDocument?> FindBySourceRefAsync(Guid userId, KnowledgeSourceKind sourceKind, string sourceRef, CancellationToken cancellationToken) =>
            Task.FromResult(_docs.SingleOrDefault(d => d.UserId == userId && d.SourceKind == sourceKind && d.SourceRef == sourceRef));

        public Task<KnowledgeDocument?> FindBySha256Async(Guid userId, KnowledgeSourceKind sourceKind, string contentSha256, CancellationToken cancellationToken) =>
            Task.FromResult(_docs.FirstOrDefault(d => d.UserId == userId && d.SourceKind == sourceKind && d.ContentSha256 == contentSha256));

        public Task<IReadOnlyList<KnowledgeDocument>> ListByFolderSourceAsync(Guid userId, Guid folderSourceId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<KnowledgeDocument>>(_docs.Where(d => d.UserId == userId && d.FolderSourceId == folderSourceId).ToArray());

        public Task SaveDocumentWithChunksAsync(KnowledgeDocument document, IReadOnlyList<KnowledgeChunk> chunks, bool isNewDocument, CancellationToken cancellationToken)
        {
            if (isNewDocument) _docs.Add(document);
            _chunks.RemoveAll(c => c.DocumentId == document.Id);
            _chunks.AddRange(chunks);
            return Task.CompletedTask;
        }

        public Task<bool> DeleteDocumentAsync(Guid userId, Guid documentId, CancellationToken cancellationToken)
        {
            _chunks.RemoveAll(c => c.DocumentId == documentId);
            return Task.FromResult(_docs.RemoveAll(d => d.UserId == userId && d.Id == documentId) > 0);
        }

        public Task<HybridFusionResult> HybridSearchAsync(Guid userId, string? ftsMatchQuery, ReadOnlyMemory<float>? queryEmbedding, string? embeddingModel, int topK, KnowledgeSourceKind? sourceKind, string? tag, CancellationToken cancellationToken) =>
            Task.FromResult(new HybridFusionResult("fts", []));

        public Task<IReadOnlyList<KnowledgeFolderSource>> ListFolderSourcesAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<KnowledgeFolderSource>>(_folders.Where(f => f.UserId == userId).ToArray());

        public Task<KnowledgeFolderSource?> GetFolderSourceAsync(Guid userId, Guid sourceId, CancellationToken cancellationToken) =>
            Task.FromResult(_folders.SingleOrDefault(f => f.UserId == userId && f.Id == sourceId));

        public Task<KnowledgeFolderSource?> FindFolderSourceByNameAsync(Guid userId, string name, CancellationToken cancellationToken) =>
            Task.FromResult(_folders.SingleOrDefault(f => f.UserId == userId && f.Name == name));

        public Task SaveFolderSourceAsync(KnowledgeFolderSource source, bool isNew, CancellationToken cancellationToken)
        {
            if (isNew) _folders.Add(source);
            return Task.CompletedTask;
        }

        public Task<bool> DeleteFolderSourceAsync(Guid userId, Guid sourceId, CancellationToken cancellationToken) =>
            Task.FromResult(_folders.RemoveAll(f => f.UserId == userId && f.Id == sourceId) > 0);

        public Task<IReadOnlyList<KnowledgeFolderSource>> ListDueFolderSourcesAsync(long nowMs, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<KnowledgeFolderSource>>([]);

        public Task<KnowledgeStatusCounts> GetStatusCountsAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult(new KnowledgeStatusCounts(_docs.Count, _chunks.Count, 0, _folders.Count));

        public Task<IReadOnlyList<KnowledgeChunkEmbeddingTarget>> ListChunksMissingEmbeddingAsync(Guid userId, int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<KnowledgeChunkEmbeddingTarget>>([]);

        public Task UpdateChunkEmbeddingsAsync(IReadOnlyList<(Guid ChunkId, byte[] EmbeddingBytes, string Model, int Dimensions)> updates, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }
}
