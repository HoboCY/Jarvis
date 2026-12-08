using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Jarvis.Contracts;
using Xunit;

namespace Jarvis.Api.IntegrationTests;

public sealed class AttachmentsAndProjectProfilesApiTests : IClassFixture<TestApplicationFactory>
{
    private readonly TestApplicationFactory _factory;

    public AttachmentsAndProjectProfilesApiTests(TestApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task AttachmentUploadListAndDeleteEndpointsWork()
    {
        using var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _factory.Token);

        var pngPayload = new UploadAttachmentRequest(
            FileName: "clip.png",
            ContentType: "image/png",
            Base64Data: Convert.ToBase64String([137, 80, 78, 71, 13, 10, 26, 10]));
        var pngResp = await client.PostAsJsonAsync("/api/v1/attachments", pngPayload);
        Assert.Equal(HttpStatusCode.Created, pngResp.StatusCode);
        var png = (await pngResp.Content.ReadFromJsonAsync<AttachmentResponse>())!;
        Assert.True(png.IsImage);

        var txtPayload = new UploadAttachmentRequest(
            FileName: "snippet.txt",
            ContentType: "text/plain",
            Base64Data: Convert.ToBase64String(Encoding.UTF8.GetBytes("hello clipboard")));
        var txtResp = await client.PostAsJsonAsync("/api/v1/attachments", txtPayload);
        Assert.Equal(HttpStatusCode.Created, txtResp.StatusCode);
        var txt = (await txtResp.Content.ReadFromJsonAsync<AttachmentResponse>())!;
        Assert.True(txt.HasExtractedText);

        var list = await client.GetFromJsonAsync<AttachmentListResponse>("/api/v1/attachments");
        Assert.NotNull(list);
        Assert.Contains(list.Items, x => x.Id == png.Id);
        Assert.Contains(list.Items, x => x.Id == txt.Id);

        var delPng = await client.DeleteAsync($"/api/v1/attachments/{png.Id}");
        Assert.Equal(HttpStatusCode.NoContent, delPng.StatusCode);
        var delTxt = await client.DeleteAsync($"/api/v1/attachments/{txt.Id}");
        Assert.Equal(HttpStatusCode.NoContent, delTxt.StatusCode);
    }

    [Fact]
    public async Task ProjectProfileCrudAndDefaultSwitchingEndpointsWork()
    {
        using var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _factory.Token);

        var firstResp = await client.PostAsJsonAsync("/api/v1/project-profiles", new UpsertProjectProfileRequest(
            Name: "alpha",
            RootPath: "/Users/dev/alpha",
            Description: "Alpha repo",
            AllowWriteFiles: true,
            AllowRunCommands: false,
            AllowNetwork: false,
            IsDefault: true));
        Assert.Equal(HttpStatusCode.Created, firstResp.StatusCode);
        var first = (await firstResp.Content.ReadFromJsonAsync<ProjectProfileResponse>())!;
        Assert.True(first.IsDefault);

        var secondResp = await client.PostAsJsonAsync("/api/v1/project-profiles", new UpsertProjectProfileRequest(
            Name: "beta",
            RootPath: "/Users/dev/beta",
            AllowWriteFiles: false,
            AllowRunCommands: false,
            AllowNetwork: false,
            IsDefault: true));
        Assert.Equal(HttpStatusCode.Created, secondResp.StatusCode);
        var second = (await secondResp.Content.ReadFromJsonAsync<ProjectProfileResponse>())!;
        Assert.True(second.IsDefault);

        var list = await client.GetFromJsonAsync<ProjectProfileListResponse>("/api/v1/project-profiles");
        Assert.NotNull(list);
        Assert.False(list.Items.Single(x => x.Id == first.Id).IsDefault);
        Assert.True(list.Items.Single(x => x.Id == second.Id).IsDefault);

        var updateResp = await client.PutAsJsonAsync($"/api/v1/project-profiles/{first.Id}", new UpsertProjectProfileRequest(
            Name: "alpha-updated",
            RootPath: "/Users/dev/alpha-2",
            AllowWriteFiles: true,
            AllowRunCommands: true,
            AllowNetwork: true,
            IsDefault: false));
        Assert.Equal(HttpStatusCode.OK, updateResp.StatusCode);
        var updated = (await updateResp.Content.ReadFromJsonAsync<ProjectProfileResponse>())!;
        Assert.Equal("alpha-updated", updated.Name);
        Assert.True(updated.AllowRunCommands);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/v1/project-profiles/{first.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/v1/project-profiles/{second.Id}")).StatusCode);
    }
}
