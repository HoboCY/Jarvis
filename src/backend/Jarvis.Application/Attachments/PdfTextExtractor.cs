using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace Jarvis.Application.Attachments;

public static partial class PdfTextExtractor
{
    [GeneratedRegex(@"stream\r?\n(?<data>.*?)\r?\nendstream", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex StreamBlockRegex();

    [GeneratedRegex(@"\((?<text>(?:\\.|[^\\()])*)\)\s*Tj|\[(?<arr>[^\]]*)\]\s*TJ", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex TextOpRegex();

    [GeneratedRegex(@"\((?<text>(?:\\.|[^\\()])*)\)", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex InnerStringRegex();

    public static string? TryExtractText(byte[] pdfBytes, int maxChars = 32_000)
    {
        if (pdfBytes is null || pdfBytes.Length < 8)
        {
            return null;
        }

        try
        {
            var latin = Encoding.Latin1.GetString(pdfBytes);
            if (!latin.StartsWith("%PDF-", StringComparison.Ordinal))
            {
                return null;
            }

            var sb = new StringBuilder();
            foreach (Match streamMatch in StreamBlockRegex().Matches(latin))
            {
                if (sb.Length >= maxChars)
                {
                    break;
                }

                var rawStream = streamMatch.Groups["data"].Value;
                var rawBytes = Encoding.Latin1.GetBytes(rawStream);
                var decoded = TryDecompressOrAscii(rawBytes, rawStream);
                if (string.IsNullOrWhiteSpace(decoded))
                {
                    continue;
                }

                ExtractOperators(decoded, sb, maxChars);
            }

            if (sb.Length == 0)
            {
                ExtractOperators(latin, sb, maxChars);
            }

            var text = sb.ToString().Trim();
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            return text.Length <= maxChars ? text : text[..maxChars];
        }
        catch
        {
            return null;
        }
    }

    private static string? TryDecompressOrAscii(byte[] rawBytes, string rawString)
    {
        // Try zlib (FlateDecode) first.
        try
        {
            using var input = new MemoryStream(rawBytes);
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            zlib.CopyTo(output);
            return Encoding.Latin1.GetString(output.ToArray());
        }
        catch
        {
        }

        // Try raw deflate.
        try
        {
            using var input = new MemoryStream(rawBytes);
            using var deflate = new DeflateStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            deflate.CopyTo(output);
            return Encoding.Latin1.GetString(output.ToArray());
        }
        catch
        {
        }

        return rawString.Contains("Tj", StringComparison.Ordinal) || rawString.Contains("TJ", StringComparison.Ordinal)
            ? rawString
            : null;
    }

    private static void ExtractOperators(string content, StringBuilder sb, int maxChars)
    {
        foreach (Match op in TextOpRegex().Matches(content))
        {
            if (sb.Length >= maxChars)
            {
                break;
            }

            if (op.Groups["text"].Success)
            {
                var s = UnescapePdfLiteral(op.Groups["text"].Value);
                if (!string.IsNullOrEmpty(s))
                {
                    sb.Append(s);
                    sb.Append(' ');
                }
            }
            else if (op.Groups["arr"].Success)
            {
                var line = new StringBuilder();
                foreach (Match part in InnerStringRegex().Matches(op.Groups["arr"].Value))
                {
                    line.Append(UnescapePdfLiteral(part.Groups["text"].Value));
                }

                if (line.Length > 0)
                {
                    sb.Append(line);
                    sb.Append(' ');
                }
            }
        }
    }

    private static string UnescapePdfLiteral(string raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(raw.Length);
        for (var i = 0; i < raw.Length; i++)
        {
            var ch = raw[i];
            if (ch == '\\' && i + 1 < raw.Length)
            {
                var next = raw[++i];
                sb.Append(next switch
                {
                    'n' => '\n',
                    'r' => '\r',
                    't' => '\t',
                    '(' => '(',
                    ')' => ')',
                    '\\' => '\\',
                    _ => next
                });
            }
            else if (!char.IsControl(ch) || ch is '\n' or '\r' or '\t')
            {
                sb.Append(ch);
            }
        }

        return sb.ToString();
    }
}
