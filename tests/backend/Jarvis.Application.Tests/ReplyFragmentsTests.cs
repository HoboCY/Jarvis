using Jarvis.Application.Conversations;
using Xunit;

namespace Jarvis.Application.Tests;

public sealed class ReplyFragmentsTests
{
    private static string Shown(bool voice, params string[] deltas)
    {
        var fragments = new ReplyFragments(voice);
        return string.Concat(deltas.Select(fragments.Next));
    }

    [Theory]
    [InlineData("TASK_RESULT")]
    [InlineData("DIALOGUE")]
    [InlineData("NEEDS_INPUT")]
    [InlineData("INCOMPLETE")]
    public void AVoiceLabelLineIsNeverShownHoweverItIsSplit(string label)
    {
        var reply = $" {label}\r\n\n你好，有什么可以帮你的？\n第二行";
        for (var size = 1; size <= reply.Length; size++)
        {
            var fragments = new ReplyFragments(voice: true);
            var shown = reply.Chunk(size).Select(chunk => fragments.Next(new string(chunk))).ToList();

            Assert.DoesNotContain(shown, fragment => fragment.Contains(label, StringComparison.Ordinal));
            Assert.Equal("你好，有什么可以帮你的？\n第二行", string.Concat(shown));
        }
    }

    [Fact]
    public void AVoiceReplyWithoutALabelIsShownAsSoonAsItCannotBeOne()
    {
        var fragments = new ReplyFragments(voice: true);

        Assert.Equal("", fragments.Next("DIA"));
        Assert.Equal("DIAL 是拨号的意思", fragments.Next("L 是拨号的意思"));
        Assert.Equal("你好", Shown(voice: true, "你", "好"));
        Assert.Equal("DIALOGUE 你好\n再见", Shown(voice: true, "DIALOGUE 你好\n", "再见"));
    }

    [Fact]
    public void ATypedReplyKeepsItsFirstLineAndLosesOnlyLeadingWhitespace()
    {
        Assert.Equal("DIALOGUE\n你好 \n", Shown(voice: false, " \n", "DIALOGUE\n", "你好 \n"));
    }

    [Fact]
    public void ALabelWithNothingAfterItShowsNothing()
    {
        Assert.Equal("", Shown(voice: true, "TASK_RESULT", "\n", "  "));
    }

    [Fact]
    public void ASpokenSummaryLineAfterAVoiceLabelIsNeverShownHoweverItIsSplit()
    {
        const string reply = "TASK_RESULT\r\nSPOKEN: 有两件要处理。\r\n\n正文内容\n第二行";
        for (var size = 1; size <= reply.Length; size++)
        {
            var fragments = new ReplyFragments(voice: true);
            var shown = reply.Chunk(size).Select(chunk => fragments.Next(new string(chunk))).ToList();

            Assert.DoesNotContain(shown, fragment => fragment.Contains("TASK_RESULT", StringComparison.Ordinal));
            Assert.DoesNotContain(shown, fragment => fragment.Contains("SPOKEN:", StringComparison.Ordinal));
            Assert.DoesNotContain(shown, fragment => fragment.Contains("有两件要处理", StringComparison.Ordinal));
            Assert.Equal("正文内容\n第二行", string.Concat(shown));
        }
    }

    [Fact]
    public void ALineStartingWithSpokeWithoutColonAfterALabelIsKept()
    {
        Assert.Equal("SPOKE something\n第二行", Shown(voice: true, "TASK_RESULT\n", "SPOKE ", "something\n第二行"));
    }

    [Fact]
    public void ASpokenSummaryWithoutBodyShowsNothingDuringStreaming()
    {
        Assert.Equal("", Shown(voice: true, "TASK_RESULT\n", "SPOKEN: 只有总结\n  "));
    }
}
