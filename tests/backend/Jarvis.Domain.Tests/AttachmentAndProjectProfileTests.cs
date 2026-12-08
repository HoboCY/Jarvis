using Jarvis.Domain.Attachments;
using Jarvis.Domain.Workspaces;
using Xunit;

namespace Jarvis.Domain.Tests;

public sealed class AttachmentAndProjectProfileTests
{
    [Fact]
    public void AttachmentCreateNormalizesFieldsAndTrimsLongValues()
    {
        var id = Guid.CreateVersion7();
        var userId = Guid.CreateVersion7();
        var conversationId = Guid.CreateVersion7();

        var attachment = Attachment.Create(
            id,
            userId,
            conversationId,
            "  screenshot.png  ",
            "  image/png  ",
            1024,
            "  abc123  ",
            "att/123.png",
            "extracted",
            10_000);

        Assert.Equal(id, attachment.Id);
        Assert.Equal(userId, attachment.UserId);
        Assert.Equal(conversationId, attachment.ConversationId);
        Assert.Equal("screenshot.png", attachment.FileName);
        Assert.Equal("image/png", attachment.ContentType);
        Assert.Equal(1024, attachment.SizeBytes);
        Assert.Equal("abc123", attachment.Sha256);
        Assert.Equal("att/123.png", attachment.StoragePath);
        Assert.Equal("extracted", attachment.ExtractedText);
        Assert.Equal(10_000, attachment.CreatedAtMs);
    }

    [Fact]
    public void ProjectProfileCreateUpdateAndClearDefaultWork()
    {
        var id = Guid.CreateVersion7();
        var userId = Guid.CreateVersion7();

        var profile = ProjectProfile.Create(
            id,
            userId,
            "  jarvis  ",
            "  /Users/dev/jarvis  ",
            "  Main repo  ",
            allowWriteFiles: true,
            allowRunCommands: false,
            allowNetwork: true,
            isDefault: true,
            nowMs: 5_000);

        Assert.Equal("jarvis", profile.Name);
        Assert.Equal("/Users/dev/jarvis", profile.RootPath);
        Assert.Equal("Main repo", profile.Description);
        Assert.True(profile.AllowWriteFiles);
        Assert.False(profile.AllowRunCommands);
        Assert.True(profile.AllowNetwork);
        Assert.True(profile.IsDefault);
        Assert.Equal(5_000, profile.CreatedAtMs);
        Assert.Equal(5_000, profile.UpdatedAtMs);

        profile.ClearDefault(6_000);
        Assert.False(profile.IsDefault);
        Assert.Equal(6_000, profile.UpdatedAtMs);

        profile.Update(
            "jarvis-v2",
            "/Users/dev/jarvis-v2",
            null,
            allowWriteFiles: true,
            allowRunCommands: true,
            allowNetwork: false,
            isDefault: true,
            nowMs: 7_000);

        Assert.Equal("jarvis-v2", profile.Name);
        Assert.Equal("/Users/dev/jarvis-v2", profile.RootPath);
        Assert.Null(profile.Description);
        Assert.True(profile.AllowRunCommands);
        Assert.False(profile.AllowNetwork);
        Assert.True(profile.IsDefault);
        Assert.Equal(7_000, profile.UpdatedAtMs);
    }
}
