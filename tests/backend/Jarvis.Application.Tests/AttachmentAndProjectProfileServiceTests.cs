using System.Text;
using Jarvis.Application.Attachments;
using Jarvis.Application.Workspaces;
using Jarvis.Contracts;
using Jarvis.Domain.Attachments;
using Jarvis.Domain.Workspaces;
using Xunit;

namespace Jarvis.Application.Tests;

public sealed class AttachmentAndProjectProfileServiceTests
{
    [Fact]
    public async Task AttachmentServiceUploadsImageExtractsTextAndResolvesForTurn()
    {
        var userId = Guid.CreateVersion7();
        var clock = new FixedTimeProvider(new DateTimeOffset(2030, 1, 10, 9, 0, 0, TimeSpan.Zero));
        var store = new InMemoryAttachmentStore();
        var blobStore = new InMemoryAttachmentBlobStore();
        var service = new AttachmentService(store, blobStore, clock);

        var pngBytes = new byte[] { 137, 80, 78, 71, 13, 10, 26, 10, 1, 2, 3 };
        var pngUpload = await service.UploadAsync(
            userId,
            new UploadAttachmentRequest("screen.png", "image/png", Convert.ToBase64String(pngBytes)),
            CancellationToken.None);

        Assert.Equal(AttachmentOperationStatus.Succeeded, pngUpload.Status);
        Assert.True(pngUpload.Value!.IsImage);
        Assert.False(pngUpload.Value.HasExtractedText);

        var mdBytes = Encoding.UTF8.GetBytes("# Error Log\nNullReferenceException at line 42");
        var mdUpload = await service.UploadAsync(
            userId,
            new UploadAttachmentRequest("notes.md", "text/markdown", Convert.ToBase64String(mdBytes)),
            CancellationToken.None);

        Assert.Equal(AttachmentOperationStatus.Succeeded, mdUpload.Status);
        Assert.False(mdUpload.Value!.IsImage);
        Assert.True(mdUpload.Value.HasExtractedText);

        var resolved = await service.ResolveForTurnAsync(
            userId,
            [pngUpload.Value.Id, mdUpload.Value.Id],
            CancellationToken.None);

        Assert.Equal(2, resolved.Count);
        Assert.Equal(pngBytes, resolved[0].ImageBytes);
        Assert.Contains("NullReferenceException", resolved[1].ExtractedText);
    }

    [Fact]
    public async Task AttachmentServiceRejectsUnsupportedMimeAndOversizedPayload()
    {
        var userId = Guid.CreateVersion7();
        var clock = new FixedTimeProvider(new DateTimeOffset(2030, 1, 10, 9, 0, 0, TimeSpan.Zero));
        var service = new AttachmentService(new InMemoryAttachmentStore(), new InMemoryAttachmentBlobStore(), clock);

        var badMime = await service.UploadAsync(
            userId,
            new UploadAttachmentRequest("malware.exe", "application/x-msdownload", Convert.ToBase64String([1, 2, 3])),
            CancellationToken.None);
        Assert.Equal(AttachmentOperationStatus.Invalid, badMime.Status);

        var oversized = new byte[AttachmentService.MaxBytes + 1];
        var tooBig = await service.UploadAsync(
            userId,
            new UploadAttachmentRequest("big.txt", "text/plain", Convert.ToBase64String(oversized)),
            CancellationToken.None);
        Assert.Equal(AttachmentOperationStatus.Invalid, tooBig.Status);
    }

    [Fact]
    public void PdfTextExtractorExtractsLiteralTextOperators()
    {
        const string minimalPdf =
            "%PDF-1.4\n" +
            "1 0 obj << /Type /Catalog >> endobj\n" +
            "2 0 obj << /Length 44 >>\nstream\n" +
            "BT\n/F1 12 Tf\n72 720 Td\n(Hello Jarvis PDF) Tj\nET\n" +
            "endstream\nendobj\n%%EOF";
        var extracted = PdfTextExtractor.TryExtractText(Encoding.ASCII.GetBytes(minimalPdf));
        Assert.NotNull(extracted);
        Assert.Contains("Hello Jarvis PDF", extracted);
    }

    [Fact]
    public async Task ProjectProfileServiceEnforcesSingleDefaultValidatesRootPathAndResolvesCaseInsensitively()
    {
        var userId = Guid.CreateVersion7();
        var clock = new FixedTimeProvider(new DateTimeOffset(2030, 1, 10, 9, 0, 0, TimeSpan.Zero));
        var store = new InMemoryProjectProfileStore();
        var service = new ProjectProfileService(store, clock);

        var invalidRoot = await service.CreateAsync(
            userId,
            new UpsertProjectProfileRequest("rel", "relative/path"),
            CancellationToken.None);
        Assert.Equal(ProjectProfileOperationStatus.Invalid, invalidRoot.Status);

        var first = await service.CreateAsync(
            userId,
            new UpsertProjectProfileRequest("Jarvis", "/Users/dev/jarvis", "Main", AllowWriteFiles: true, IsDefault: true),
            CancellationToken.None);
        Assert.Equal(ProjectProfileOperationStatus.Succeeded, first.Status);
        Assert.True(first.Value!.IsDefault);

        var duplicate = await service.CreateAsync(
            userId,
            new UpsertProjectProfileRequest("jarvis", "/Users/dev/other"),
            CancellationToken.None);
        Assert.Equal(ProjectProfileOperationStatus.Conflict, duplicate.Status);

        var second = await service.CreateAsync(
            userId,
            new UpsertProjectProfileRequest("Docs", "/Users/dev/docs", IsDefault: true),
            CancellationToken.None);
        Assert.Equal(ProjectProfileOperationStatus.Succeeded, second.Status);
        Assert.True(second.Value!.IsDefault);

        var list = await service.ListAsync(userId, CancellationToken.None);
        Assert.False(list.Items.Single(x => x.Id == first.Value.Id).IsDefault);
        Assert.True(list.Items.Single(x => x.Id == second.Value.Id).IsDefault);

        var resolved = await service.ResolveByNameAsync(userId, "  JARVIS ", CancellationToken.None);
        Assert.NotNull(resolved);
        Assert.Equal(first.Value.Id, resolved!.Id);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class InMemoryAttachmentStore : IAttachmentStore
    {
        private readonly List<Attachment> items = [];

        public Task<IReadOnlyList<Attachment>> ListAsync(Guid userId, Guid? conversationId, int limit, CancellationToken cancellationToken)
        {
            var query = items.Where(x => x.UserId == userId);
            if (conversationId.HasValue)
            {
                query = query.Where(x => x.ConversationId == conversationId.Value);
            }
            return Task.FromResult<IReadOnlyList<Attachment>>(query.Take(limit).ToArray());
        }

        public Task<Attachment?> GetAsync(Guid userId, Guid attachmentId, CancellationToken cancellationToken) =>
            Task.FromResult(items.FirstOrDefault(x => x.UserId == userId && x.Id == attachmentId));

        public Task<IReadOnlyList<Attachment>> GetManyAsync(Guid userId, IReadOnlyList<Guid> attachmentIds, CancellationToken cancellationToken)
        {
            var set = attachmentIds.ToHashSet();
            return Task.FromResult<IReadOnlyList<Attachment>>(items.Where(x => x.UserId == userId && set.Contains(x.Id)).ToArray());
        }

        public Task AddAsync(Attachment attachment, CancellationToken cancellationToken)
        {
            items.Add(attachment);
            return Task.CompletedTask;
        }

        public Task<bool> DeleteAsync(Guid userId, Guid attachmentId, CancellationToken cancellationToken)
        {
            var removed = items.RemoveAll(x => x.UserId == userId && x.Id == attachmentId);
            return Task.FromResult(removed > 0);
        }
    }

    private sealed class InMemoryAttachmentBlobStore : IAttachmentBlobStore
    {
        private readonly Dictionary<string, byte[]> blobs = new(StringComparer.Ordinal);

        public Task<string> SaveAsync(Guid attachmentId, string safeExtension, byte[] bytes, CancellationToken cancellationToken)
        {
            var key = $"{attachmentId:D}{safeExtension}";
            blobs[key] = bytes;
            return Task.FromResult(key);
        }

        public Task<byte[]?> ReadAsync(string storagePath, CancellationToken cancellationToken) =>
            Task.FromResult(blobs.GetValueOrDefault(storagePath));

        public Task DeleteAsync(string storagePath, CancellationToken cancellationToken)
        {
            blobs.Remove(storagePath);
            return Task.CompletedTask;
        }
    }

    private sealed class InMemoryProjectProfileStore : IProjectProfileStore
    {
        private readonly List<ProjectProfile> items = [];

        public Task<IReadOnlyList<ProjectProfile>> ListAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ProjectProfile>>(items.Where(x => x.UserId == userId).ToArray());

        public Task<ProjectProfile?> GetAsync(Guid userId, Guid profileId, CancellationToken cancellationToken) =>
            Task.FromResult(items.FirstOrDefault(x => x.UserId == userId && x.Id == profileId));

        public Task<ProjectProfile?> FindByNameAsync(Guid userId, string name, CancellationToken cancellationToken) =>
            Task.FromResult(items.FirstOrDefault(x =>
                x.UserId == userId && string.Equals(x.Name, name.Trim(), StringComparison.OrdinalIgnoreCase)));

        public Task AddAsync(ProjectProfile profile, CancellationToken cancellationToken)
        {
            items.Add(profile);
            return Task.CompletedTask;
        }

        public Task UpdateAsync(ProjectProfile profile, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task ClearDefaultsAsync(Guid userId, Guid? exceptProfileId, long nowMs, CancellationToken cancellationToken)
        {
            foreach (var item in items.Where(x => x.UserId == userId && x.Id != exceptProfileId))
            {
                item.ClearDefault(nowMs);
            }
            return Task.CompletedTask;
        }

        public Task<bool> DeleteAsync(Guid userId, Guid profileId, CancellationToken cancellationToken) =>
            Task.FromResult(items.RemoveAll(x => x.UserId == userId && x.Id == profileId) > 0);
    }
}
