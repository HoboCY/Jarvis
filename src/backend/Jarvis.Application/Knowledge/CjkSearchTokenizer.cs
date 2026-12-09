using System.Text;

namespace Jarvis.Application.Knowledge;

/// <summary>
/// Produces SQLite FTS5-friendly tokens for mixed Chinese (CJK unigrams + bigrams)
/// and English/alphanumeric text without requiring external native tokenizers.
/// </summary>
public static class CjkSearchTokenizer
{
    private const int MaxQueryTerms = 24;

    public static string BuildIndexText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(text.Length * 2);
        var asciiBuffer = new StringBuilder();
        var cjkRun = new List<char>();

        void FlushAscii()
        {
            if (asciiBuffer.Length == 0)
            {
                return;
            }

            if (builder.Length > 0)
            {
                builder.Append(' ');
            }

            builder.Append(asciiBuffer.ToString().ToLowerInvariant());
            asciiBuffer.Clear();
        }

        void FlushCjk()
        {
            if (cjkRun.Count == 0)
            {
                return;
            }

            foreach (var ch in cjkRun)
            {
                if (builder.Length > 0)
                {
                    builder.Append(' ');
                }

                builder.Append(ch);
            }

            for (var i = 0; i < cjkRun.Count - 1; i++)
            {
                builder.Append(' ');
                builder.Append(cjkRun[i]);
                builder.Append(cjkRun[i + 1]);
            }

            cjkRun.Clear();
        }

        foreach (var ch in text)
        {
            if (IsCjkIdeograph(ch))
            {
                FlushAscii();
                cjkRun.Add(ch);
            }
            else if (char.IsLetterOrDigit(ch) || ch is '_' or '-')
            {
                FlushCjk();
                asciiBuffer.Append(ch);
            }
            else
            {
                FlushAscii();
                FlushCjk();
            }
        }

        FlushAscii();
        FlushCjk();
        return builder.ToString();
    }

    public static string? BuildFtsMatchQuery(string? query)
    {
        var terms = ExtractQueryTerms(query);
        if (terms.Count == 0)
        {
            return null;
        }

        return string.Join(
            " OR ",
            terms.Take(MaxQueryTerms).Select(term => $"\"{term.Replace("\"", string.Empty, StringComparison.Ordinal)}\""));
    }

    public static double ComputeLexicalOverlap(string? query, string? text)
    {
        var queryTerms = ExtractQueryTerms(query);
        if (queryTerms.Count == 0 || string.IsNullOrWhiteSpace(text))
        {
            return 0d;
        }

        var textTokens = new HashSet<string>(
            BuildIndexText(text).Split(' ', StringSplitOptions.RemoveEmptyEntries),
            StringComparer.Ordinal);
        if (textTokens.Count == 0)
        {
            return 0d;
        }

        var matched = 0;
        foreach (var term in queryTerms)
        {
            if (textTokens.Contains(term))
            {
                matched++;
            }
        }

        return (double)matched / queryTerms.Count;
    }

    internal static IReadOnlyList<string> ExtractQueryTerms(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return [];
        }

        var terms = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var asciiBuffer = new StringBuilder();
        var cjkRun = new List<char>();

        void AddTerm(string term)
        {
            if (term.Length > 0 && seen.Add(term))
            {
                terms.Add(term);
            }
        }

        void FlushAscii()
        {
            if (asciiBuffer.Length == 0)
            {
                return;
            }

            AddTerm(asciiBuffer.ToString().ToLowerInvariant());
            asciiBuffer.Clear();
        }

        void FlushCjk()
        {
            if (cjkRun.Count == 0)
            {
                return;
            }

            if (cjkRun.Count == 1)
            {
                AddTerm(cjkRun[0].ToString());
            }
            else
            {
                for (var i = 0; i < cjkRun.Count - 1; i++)
                {
                    AddTerm($"{cjkRun[i]}{cjkRun[i + 1]}");
                }
            }

            cjkRun.Clear();
        }

        foreach (var ch in query)
        {
            if (IsCjkIdeograph(ch))
            {
                FlushAscii();
                cjkRun.Add(ch);
            }
            else if (char.IsLetterOrDigit(ch) || ch is '_' or '-')
            {
                FlushCjk();
                asciiBuffer.Append(ch);
            }
            else
            {
                FlushAscii();
                FlushCjk();
            }
        }

        FlushAscii();
        FlushCjk();
        return terms;
    }

    private static bool IsCjkIdeograph(char ch) =>
        (ch >= '\u4E00' && ch <= '\u9FFF')
        || (ch >= '\u3400' && ch <= '\u4DBF');
}
