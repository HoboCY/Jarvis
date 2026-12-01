using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Jarvis.Application.Devices;
using Jarvis.DeviceNode.Codex;
using Xunit;

namespace Jarvis.DeviceNode.Tests;

public sealed class CodexTaskAttachmentTests
{
    [Fact]
    public void ReadsOnlyTheGrantedRevisionAfterTheMatchingTurnHasAnAnswer()
    {
        var root = Directory.CreateTempSubdirectory("jarvis-task-attachment-");
        try
        {
            var path = Path.Combine(root.FullName, "example.txt");
            const string expected = "approved text";
            File.WriteAllText(path, expected);
            var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(expected)));
            string[] refs = [new Uri(path).AbsoluteUri + "#sha256=" + digest];
            var policy = CapabilityPolicy.Create(new CapabilityEnvelope(ReadFiles: true, AllowedRoots: [root.FullName]));
            var request = JsonSerializer.SerializeToElement(new
            {
                threadId = "thread",
                turnId = "turn",
                callId = "call",
                tool = "read_task_attachment",
                arguments = new { attachmentIndex = 0 }
            });
            Assert.True(CodexTaskAttachment.CanOffer(refs, policy));
            Assert.Null(CodexTaskAttachment.Read(request, "thread", "turn", refs, policy, answered: false, out _));
            Assert.Null(CodexTaskAttachment.Read(request, "thread", "other", refs, policy, answered: true, out _));
            Assert.Null(CodexTaskAttachment.Read(request, "thread", "turn", [], policy, answered: true, out _));
            Assert.Equal(expected, CodexTaskAttachment.Read(request, "thread", "turn", refs, policy, answered: true, out var index));
            Assert.Equal(0, index);
            var otherIndex = JsonSerializer.SerializeToElement(new
            {
                threadId = "thread",
                turnId = "turn",
                callId = "call",
                tool = "read_task_attachment",
                arguments = new { attachmentIndex = 1 }
            });
            Assert.Null(CodexTaskAttachment.Read(otherIndex, "thread", "turn", refs, policy, answered: true, out _));
            var otherPolicy = CapabilityPolicy.Create(new CapabilityEnvelope(ReadFiles: true, AllowedRoots: [Path.Combine(root.FullName, "unrelated")]));
            Assert.False(CodexTaskAttachment.CanOffer(refs, otherPolicy));
            Assert.Null(CodexTaskAttachment.Read(request, "thread", "turn", refs, otherPolicy, answered: true, out _));
            File.WriteAllText(path, "another revision");
            Assert.Null(CodexTaskAttachment.Read(request, "thread", "turn", refs, policy, answered: true, out _));
            Assert.False(CodexTaskAttachment.CanOffer([path], policy));
            Assert.False(CodexTaskAttachment.CanOffer(refs, CapabilityPolicy.Create(new CapabilityEnvelope(AllowedRoots: [root.FullName]))));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
