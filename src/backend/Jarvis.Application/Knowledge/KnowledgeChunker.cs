using System.Text;

namespace Jarvis.Application.Knowledge;

public sealed record ChunkDraft(
    int ChunkIndex,
    string? HeadingPath,
    string Content,
    int CharOffset,
    int TokenEstimate);

public static class KnowledgeChunker
{
    public const int DefaultTargetChars = 900;
    public const int DefaultMaxChars = 1_200;
    public const int DefaultOverlapChars = 150;

    public static IReadOnlyList<ChunkDraft> Chunk(
        string? content,
        int targetChars = DefaultTargetChars,
        int maxChars = DefaultMaxChars,
        int overlapChars = DefaultOverlapChars)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return [];
        }

        targetChars = Math.Clamp(targetChars, 200, 4_000);
        maxChars = Math.Clamp(maxChars, targetChars, 8_000);
        overlapChars = Math.Clamp(overlapChars, 0, targetChars / 2);

        var sections = SplitIntoSections(content);
        var drafts = new List<ChunkDraft>();
        var chunkIndex = 0;

        foreach (var section in sections)
        {
            var paragraphs = SplitParagraphs(section.Body);
            if (paragraphs.Count == 0)
            {
                continue;
            }

            var current = new StringBuilder();
            var currentOffset = section.StartOffset;
            var firstPara = true;

            void FlushCurrent()
            {
                var text = current.ToString().Trim();
                if (text.Length == 0)
                {
                    return;
                }

                var tokenEstimate = Math.Max(1, (text.Length + 3) / 4);
                drafts.Add(new ChunkDraft(
                    chunkIndex++,
                    section.HeadingPath,
                    text,
                    currentOffset,
                    tokenEstimate));

                if (overlapChars > 0 && text.Length > overlapChars)
                {
                    var tail = text[^overlapChars..].TrimStart();
                    current.Clear();
                    if (tail.Length > 0)
                    {
                        current.Append(tail);
                    }
                }
                else
                {
                    current.Clear();
                }

                firstPara = current.Length == 0;
            }

            foreach (var para in paragraphs)
            {
                if (para.Text.Length > maxChars)
                {
                    if (current.Length > 0)
                    {
                        FlushCurrent();
                        current.Clear();
                        firstPara = true;
                    }

                    foreach (var slice in SliceLargeParagraph(para.Text, para.Offset, targetChars, overlapChars))
                    {
                        var tokenEstimate = Math.Max(1, (slice.Text.Length + 3) / 4);
                        drafts.Add(new ChunkDraft(
                            chunkIndex++,
                            section.HeadingPath,
                            slice.Text,
                            slice.Offset,
                            tokenEstimate));
                    }

                    continue;
                }

                var projectedLength = current.Length + (firstPara ? 0 : 2) + para.Text.Length;
                if (!firstPara && projectedLength > maxChars)
                {
                    FlushCurrent();
                    currentOffset = para.Offset;
                }
                else if (firstPara)
                {
                    currentOffset = para.Offset;
                }

                if (current.Length > 0)
                {
                    current.Append("\n\n");
                }

                current.Append(para.Text);
                firstPara = false;

                if (current.Length >= targetChars)
                {
                    FlushCurrent();
                    currentOffset = para.Offset;
                }
            }

            if (current.Length > 0 && current.ToString().Trim().Length > 0)
            {
                var finalText = current.ToString().Trim();
                if (drafts.Count == 0 || !string.Equals(drafts[^1].Content, finalText, StringComparison.Ordinal))
                {
                    drafts.Add(new ChunkDraft(
                        chunkIndex++,
                        section.HeadingPath,
                        finalText,
                        currentOffset,
                        Math.Max(1, (finalText.Length + 3) / 4)));
                }
            }
        }

        return drafts;
    }

    private sealed record SectionBlock(string? HeadingPath, string Body, int StartOffset);

    private sealed record ParagraphSlice(string Text, int Offset);

    private static List<SectionBlock> SplitIntoSections(string content)
    {
        var sections = new List<SectionBlock>();
        var headingStack = new string?[4];
        var body = new StringBuilder();
        var sectionStart = 0;
        var currentOffset = 0;
        string? currentHeadingPath = null;
        var inCodeFence = false;

        var lines = content.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var rawLine = lines[i];
            var line = rawLine.TrimEnd('\r');
            var trimmed = line.TrimStart();

            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                inCodeFence = !inCodeFence;
            }

            if (!inCodeFence && TryParseHeading(trimmed, out var level, out var headingTitle))
            {
                if (body.Length > 0)
                {
                    sections.Add(new SectionBlock(currentHeadingPath, body.ToString(), sectionStart));
                    body.Clear();
                }

                headingStack[level - 1] = headingTitle;
                for (var j = level; j < headingStack.Length; j++)
                {
                    headingStack[j] = null;
                }

                currentHeadingPath = string.Join(" > ", headingStack.Where(h => !string.IsNullOrWhiteSpace(h)));
                sectionStart = currentOffset;
            }

            body.Append(line);
            if (i < lines.Length - 1)
            {
                body.Append('\n');
            }

            currentOffset += rawLine.Length + 1;
        }

        if (body.Length > 0)
        {
            sections.Add(new SectionBlock(currentHeadingPath, body.ToString(), sectionStart));
        }

        return sections;
    }

    private static bool TryParseHeading(string trimmedLine, out int level, out string title)
    {
        level = 0;
        title = string.Empty;

        while (level < 4 && level < trimmedLine.Length && trimmedLine[level] == '#')
        {
            level++;
        }

        if (level is 0 or > 4 || level >= trimmedLine.Length || trimmedLine[level] != ' ')
        {
            return false;
        }

        title = trimmedLine[(level + 1)..].Trim();
        return title.Length > 0;
    }

    private static List<ParagraphSlice> SplitParagraphs(string body)
    {
        var result = new List<ParagraphSlice>();
        var lines = body.Split('\n');
        var current = new StringBuilder();
        var startOffset = 0;
        var offset = 0;

        foreach (var rawLine in lines)
        {
            if (string.IsNullOrWhiteSpace(rawLine))
            {
                if (current.Length > 0)
                {
                    var text = current.ToString().Trim();
                    if (text.Length > 0)
                    {
                        result.Add(new ParagraphSlice(text, startOffset));
                    }

                    current.Clear();
                }
            }
            else
            {
                if (current.Length == 0)
                {
                    startOffset = offset;
                }
                else
                {
                    current.Append('\n');
                }

                current.Append(rawLine.TrimEnd('\r'));
            }

            offset += rawLine.Length + 1;
        }

        if (current.Length > 0)
        {
            var text = current.ToString().Trim();
            if (text.Length > 0)
            {
                result.Add(new ParagraphSlice(text, startOffset));
            }
        }

        return result;
    }

    private static IEnumerable<ParagraphSlice> SliceLargeParagraph(
        string text,
        int baseOffset,
        int targetChars,
        int overlapChars)
    {
        var step = Math.Max(100, targetChars - overlapChars);
        var pos = 0;
        while (pos < text.Length)
        {
            var len = Math.Min(targetChars, text.Length - pos);
            var slice = text.Substring(pos, len).Trim();
            if (slice.Length > 0)
            {
                yield return new ParagraphSlice(slice, baseOffset + pos);
            }

            if (pos + len >= text.Length)
            {
                break;
            }

            pos += step;
        }
    }
}
