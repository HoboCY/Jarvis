using Jarvis.Domain.Knowledge;
using Jarvis.Domain.Memory;
using Xunit;

namespace Jarvis.Domain.Tests;

public sealed class KnowledgeDomainTests
{
    [Fact]
    public void KnowledgeDocumentLifecycleAndGuardsWork()
    {
        var id = Guid.CreateVersion7();
        var userId = Guid.CreateVersion7();
        var doc = KnowledgeDocument.Create(
            id,
            userId,
            folderSourceId: null,
            KnowledgeSourceKind.Note,
            "  架构笔记  ",
            "正文内容",
            "text/markdown",
            sourceRef: null,
            "abc123",
            "[\"arch\"]",
            1000);

        Assert.Equal("架构笔记", doc.Title);
        Assert.Equal(KnowledgeDocumentStatus.Pending, doc.Status);

        doc.MarkIndexed(3, 2000);
        Assert.Equal(3, doc.ChunkCount);
        Assert.Equal(KnowledgeDocumentStatus.Indexed, doc.Status);
        Assert.Null(doc.LastError);

        doc.UpdateContent("新标题", "新内容", "text/markdown", "def456", "[]", 3000);
        Assert.Equal("新标题", doc.Title);
        Assert.Equal(KnowledgeDocumentStatus.Pending, doc.Status);

        doc.MarkFailed("disk error", 4000);
        Assert.Equal(KnowledgeDocumentStatus.Failed, doc.Status);
        Assert.Equal("disk error", doc.LastError);
    }

    [Fact]
    public void KnowledgeChunkAndFolderSourceSetAndValidateFields()
    {
        var chunk = KnowledgeChunk.Create(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            0,
            "标题 > 小节",
            "chunk content",
            0,
            4,
            1000);

        chunk.SetEmbedding([1, 2, 3, 4], "text-embedding-3-small", 1);
        Assert.Equal("text-embedding-3-small", chunk.EmbeddingModel);
        Assert.Equal(1, chunk.EmbeddingDimensions);
        Assert.Throws<ArgumentException>(() => chunk.SetEmbedding([], "m", 1));

        var folder = KnowledgeFolderSource.Create(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            "Obsidian",
            "/tmp/vault",
            "[\".md\"]",
            enabled: true,
            autoSyncIntervalMinutes: 30,
            1000);

        folder.RecordSyncSuccess("扫描 2 个文件", 2000);
        Assert.Equal("扫描 2 个文件", folder.LastSyncSummary);
        Assert.Null(folder.LastSyncError);

        folder.RecordSyncFailure("missing dir", 3000);
        Assert.Equal("missing dir", folder.LastSyncError);
    }

    [Fact]
    public void MemoryFactSupportsOptionalEmbeddings()
    {
        var fact = MemoryFact.CreateDirect(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            "editor.theme",
            "\"dark\"",
            Guid.CreateVersion7(),
            sensitive: false,
            1000);

        Assert.Null(fact.EmbeddingBytes);
        fact.SetEmbedding([0, 0, 128, 63], "text-embedding-3-small", 1);
        Assert.Equal("text-embedding-3-small", fact.EmbeddingModel);
        Assert.Equal(1, fact.EmbeddingDimensions);
        Assert.Equal(4, fact.EmbeddingBytes!.Length);
    }
}
