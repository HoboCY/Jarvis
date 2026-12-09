using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Jarvis.Application.Knowledge;
using Jarvis.Contracts;
using Xunit;

namespace Jarvis.Api.IntegrationTests;

public sealed class KnowledgeApiTests
{
    [Fact]
    public async Task KnowledgeNoteUploadAttachmentAndFolderSyncWorkWithFtsFallback()
    {
        await using var factory = new TestApplicationFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", factory.Token);

        // 1. Create a manual note
        var createNoteRes = await client.PostAsJsonAsync("/api/v1/knowledge/notes", new UpsertKnowledgeNoteRequest(
            "Jarvis 部署规范",
            "# 部署\n使用 launchd 托管 Jarvis.Api，端口仅绑定 127.0.0.1。",
            ["ops", "deployment"]));
        Assert.Equal(HttpStatusCode.Created, createNoteRes.StatusCode);
        var createdNote = await createNoteRes.Content.ReadFromJsonAsync<KnowledgeDocumentDetailResponse>();
        Assert.NotNull(createdNote);
        Assert.Equal("note", createdNote.SourceKind);
        Assert.Equal(1, createdNote.ChunkCount);

        // 2. Upload a text document
        var uploadBytes = Encoding.UTF8.GetBytes("# API 规范\n所有写操作接口必须校验 Idempotency-Key。");
        var uploadRes = await client.PostAsJsonAsync("/api/v1/knowledge/documents/upload", new UploadKnowledgeDocumentRequest(
            "api-rules.md",
            "text/markdown",
            Convert.ToBase64String(uploadBytes),
            "API 规范",
            ["api"]));
        Assert.Equal(HttpStatusCode.Created, uploadRes.StatusCode);

        // 3. Upload an attachment and ingest it into knowledge base
        var attBytes = Encoding.UTF8.GetBytes("故障排查手册：遇到 502 时先检查后端健康接口 /health/ready。");
        var attRes = await client.PostAsJsonAsync("/api/v1/attachments", new UploadAttachmentRequest(
            "runbook.txt",
            "text/plain",
            Convert.ToBase64String(attBytes)));
        Assert.Equal(HttpStatusCode.Created, attRes.StatusCode);
        var attachment = await attRes.Content.ReadFromJsonAsync<AttachmentResponse>();
        Assert.NotNull(attachment);

        var ingestRes = await client.PostAsJsonAsync(
            $"/api/v1/knowledge/attachments/{attachment.Id}/ingest",
            new IngestAttachmentKnowledgeRequest("故障排查手册", ["runbook"]));
        Assert.Equal(HttpStatusCode.Created, ingestRes.StatusCode);

        // 4. Folder source sync with temp directory
        var tempDir = Path.Combine(Path.GetTempPath(), $"jarvis-kb-folder-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(tempDir, "obsidian-note.md"), "# Obsidian 笔记\n本地知识库增量同步测试。");
            var createFolderRes = await client.PostAsJsonAsync("/api/v1/knowledge/folders", new UpsertKnowledgeFolderSourceRequest(
                "TestVault",
                tempDir,
                [".md"],
                Enabled: true,
                AutoSyncIntervalMinutes: 30));
            Assert.Equal(HttpStatusCode.Created, createFolderRes.StatusCode);
            var folder = await createFolderRes.Content.ReadFromJsonAsync<KnowledgeFolderSourceResponse>();
            Assert.NotNull(folder);

            var syncRes = await client.PostAsync($"/api/v1/knowledge/folders/{folder.Id}/sync", null);
            Assert.Equal(HttpStatusCode.OK, syncRes.StatusCode);
            var sync = await syncRes.Content.ReadFromJsonAsync<KnowledgeFolderSyncResponse>();
            Assert.NotNull(sync);
            Assert.Equal(1, sync.AddedDocuments);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }

        // 5. Search in FTS fallback mode
        var searchRes = await client.PostAsJsonAsync("/api/v1/knowledge/search", new KnowledgeSearchRequest("launchd 部署", TopK: 5));
        Assert.Equal(HttpStatusCode.OK, searchRes.StatusCode);
        var search = await searchRes.Content.ReadFromJsonAsync<KnowledgeSearchResponse>();
        Assert.NotNull(search);
        Assert.Equal("fts", search.SearchMode);
        Assert.Contains(search.Hits, h => h.DocumentId == createdNote.Id);

        // 6. Status endpoint
        var statusRes = await client.GetAsync("/api/v1/knowledge/status");
        Assert.Equal(HttpStatusCode.OK, statusRes.StatusCode);
        var status = await statusRes.Content.ReadFromJsonAsync<KnowledgeStatusResponse>();
        Assert.NotNull(status);
        Assert.False(status.EmbeddingConfigured);
        Assert.Equal(4, status.DocumentCount);
    }

    [Fact]
    public async Task KnowledgeHybridSearchAndReindexWorkWithEmbeddingProvider()
    {
        await using var factory = new TestApplicationFactory(
            null,
            true,
            null,
            knowledgeEmbeddingGenerator: new FakeEmbeddingGenerator());
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", factory.Token);

        var noteRes = await client.PostAsJsonAsync("/api/v1/knowledge/notes", new UpsertKnowledgeNoteRequest(
            "PostgreSQL 迁移计划",
            "## 向量索引\n正式环境迁往 PostgreSQL 后使用 pgvector。",
            ["db"]));
        Assert.Equal(HttpStatusCode.Created, noteRes.StatusCode);

        var searchRes = await client.PostAsJsonAsync("/api/v1/knowledge/search", new KnowledgeSearchRequest("pgvector 迁移", TopK: 5));
        Assert.Equal(HttpStatusCode.OK, searchRes.StatusCode);
        var search = await searchRes.Content.ReadFromJsonAsync<KnowledgeSearchResponse>();
        Assert.NotNull(search);
        Assert.Equal("hybrid", search.SearchMode);
        Assert.NotEmpty(search.Hits);
        Assert.NotNull(search.Hits[0].VectorScore);

        var status = await client.GetFromJsonAsync<KnowledgeStatusResponse>("/api/v1/knowledge/status");
        Assert.NotNull(status);
        Assert.True(status.EmbeddingConfigured);
        Assert.Equal("FakeApi", status.EmbeddingProvider);
        Assert.Equal(1, status.EmbeddedChunkCount);
    }

    private sealed class FakeEmbeddingGenerator : IKnowledgeEmbeddingGenerator
    {
        public bool IsConfigured => true;
        public string ProviderName => "FakeApi";
        public string? ModelName => "fake-emb-v1";

        public Task<IReadOnlyList<EmbeddingVector>?> GenerateAsync(IReadOnlyList<string> inputs, CancellationToken cancellationToken)
        {
            var list = inputs.Select(_ => new EmbeddingVector([0.5f, 0.5f, 0.5f, 0.5f], ModelName!, 4)).ToArray();
            return Task.FromResult<IReadOnlyList<EmbeddingVector>?>(list);
        }
    }
}
