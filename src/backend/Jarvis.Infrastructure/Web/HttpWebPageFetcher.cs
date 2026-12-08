using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Jarvis.Application.Web;
using Microsoft.Extensions.Options;

namespace Jarvis.Infrastructure.Web;

public sealed class SystemDnsResolver : IDnsResolver
{
    public Task<IPAddress[]> GetHostAddressesAsync(string host, CancellationToken cancellationToken) =>
        Dns.GetHostAddressesAsync(host, cancellationToken);
}

public sealed partial class HttpWebPageFetcher(
    IHttpClientFactory httpClientFactory,
    IDnsResolver dnsResolver,
    IOptions<WebSearchOptions> options) : IWebPageFetcher
{
    public const string HttpClientName = "WebPageFetcherClient";
    private const int MaxRedirects = 5;

    [GeneratedRegex(@"<title[^>]*>(?<title>.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex TitleRegex();

    [GeneratedRegex(@"<!--.*?-->|<script\b[^>]*>.*?</script>|<style\b[^>]*>.*?</style>|<noscript\b[^>]*>.*?</noscript>|<svg\b[^>]*>.*?</svg>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex NonContentBlocksRegex();

    [GeneratedRegex(@"<[^>]+>", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex HtmlTagRegex();

    public async Task<WebPageFetchResult> FetchAsync(
        Uri uri,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(uri);

        var settings = options.Value;
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(settings.TimeoutSeconds, 3, 60)));

        var currentUri = uri;
        var client = httpClientFactory.CreateClient(HttpClientName);

        try
        {
            for (var hop = 0; hop <= MaxRedirects; hop++)
            {
                if (!WebUrlGuard.TryValidatePublicHttpUri(currentUri.AbsoluteUri, out var validatedUri, out var guardError)
                    || validatedUri is null)
                {
                    return Fail(uri, currentUri, guardError ?? "Blocked URL.");
                }

                if (!IPAddress.TryParse(validatedUri.IdnHost, out _))
                {
                    var addresses = await dnsResolver.GetHostAddressesAsync(validatedUri.IdnHost, timeoutCts.Token);
                    if (addresses.Length == 0 || addresses.Any(WebUrlGuard.IsDisallowedIpAddress))
                    {
                        return Fail(uri, validatedUri, $"DNS resolution for '{validatedUri.IdnHost}' resolved to a disallowed or empty IP address.");
                    }
                }

                using var request = new HttpRequestMessage(HttpMethod.Get, validatedUri);
                request.Headers.UserAgent.ParseAdd("JarvisAssistant/1.0 (+https://github.com/jarvis)");
                request.Headers.Accept.ParseAdd("text/html,application/xhtml+xml,text/plain,text/markdown,application/json;q=0.9");

                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);
                if ((int)response.StatusCode is >= 300 and <= 399 && response.Headers.Location is not null)
                {
                    if (hop == MaxRedirects)
                    {
                        return Fail(uri, validatedUri, $"Exceeded maximum redirect limit ({MaxRedirects}).");
                    }

                    currentUri = response.Headers.Location.IsAbsoluteUri
                        ? response.Headers.Location
                        : new Uri(validatedUri, response.Headers.Location);
                    continue;
                }

                if (!response.IsSuccessStatusCode)
                {
                    return Fail(uri, validatedUri, $"Remote server returned HTTP {(int)response.StatusCode}.");
                }

                var mediaType = response.Content.Headers.ContentType?.MediaType ?? "text/plain";
                if (!IsSupportedTextMediaType(mediaType))
                {
                    return Fail(uri, validatedUri, $"Unsupported content type '{mediaType}'.");
                }

                var maxBytes = Math.Clamp(settings.MaxFetchBytes, 4_096, 4_194_304);
                var (rawText, byteTruncated) = await ReadBoundedTextAsync(response.Content, maxBytes, timeoutCts.Token);

                string? title = null;
                string extracted;
                if (mediaType.Contains("html", StringComparison.OrdinalIgnoreCase))
                {
                    title = ExtractTitle(rawText);
                    extracted = ExtractReadableTextFromHtml(rawText);
                }
                else
                {
                    extracted = rawText.Trim();
                }

                var maxChars = Math.Clamp(settings.MaxExtractedChars, 500, 100_000);
                var charTruncated = extracted.Length > maxChars;
                if (charTruncated)
                {
                    extracted = extracted[..maxChars];
                }

                return new WebPageFetchResult(
                    Succeeded: true,
                    Url: uri.AbsoluteUri,
                    FinalUrl: validatedUri.AbsoluteUri,
                    Title: title,
                    ContentType: mediaType,
                    ContentText: extracted,
                    Truncated: byteTruncated || charTruncated);
            }

            return Fail(uri, currentUri, "Exceeded maximum redirect limit.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return Fail(uri, currentUri, $"Webpage fetch timed out after {settings.TimeoutSeconds}s.");
        }
        catch (Exception ex)
        {
            return Fail(uri, currentUri, $"Webpage fetch failed ({ex.GetType().Name}).");
        }
    }

    private static WebPageFetchResult Fail(Uri initial, Uri current, string error) => new(
        Succeeded: false,
        Url: initial.AbsoluteUri,
        FinalUrl: current.AbsoluteUri,
        Title: null,
        ContentType: null,
        ContentText: string.Empty,
        Truncated: false,
        Error: error);

    private static bool IsSupportedTextMediaType(string mediaType) =>
        mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase)
        || mediaType.Contains("json", StringComparison.OrdinalIgnoreCase)
        || mediaType.Contains("xml", StringComparison.OrdinalIgnoreCase)
        || mediaType.Contains("xhtml", StringComparison.OrdinalIgnoreCase);

    private static async Task<(string Text, bool Truncated)> ReadBoundedTextAsync(
        HttpContent content,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken);
        var buffer = new byte[8192];
        using var ms = new MemoryStream();
        var truncated = false;

        while (ms.Length < maxBytes)
        {
            var toRead = (int)Math.Min(buffer.Length, maxBytes - ms.Length);
            var read = await stream.ReadAsync(buffer.AsMemory(0, toRead), cancellationToken);
            if (read == 0)
            {
                break;
            }

            ms.Write(buffer, 0, read);
        }

        if (ms.Length >= maxBytes && await stream.ReadAsync(buffer.AsMemory(0, 1), cancellationToken) > 0)
        {
            truncated = true;
        }

        var charset = content.Headers.ContentType?.CharSet;
        Encoding encoding;
        try
        {
            encoding = string.IsNullOrWhiteSpace(charset) ? Encoding.UTF8 : Encoding.GetEncoding(charset.Trim('"'));
        }
        catch (ArgumentException)
        {
            encoding = Encoding.UTF8;
        }

        return (encoding.GetString(ms.ToArray()), truncated);
    }

    internal static string? ExtractTitle(string html)
    {
        var match = TitleRegex().Match(html);
        if (!match.Success)
        {
            return null;
        }

        var title = WebUtility.HtmlDecode(HtmlTagRegex().Replace(match.Groups["title"].Value, " "));
        var collapsed = string.Join(' ', title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return string.IsNullOrWhiteSpace(collapsed) ? null : collapsed;
    }

    internal static string ExtractReadableTextFromHtml(string html)
    {
        var cleaned = NonContentBlocksRegex().Replace(html, " ");
        var noTags = HtmlTagRegex().Replace(cleaned, "\n");
        var decoded = WebUtility.HtmlDecode(noTags);

        var lines = decoded
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(line => string.Join(' ', line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)))
            .Where(line => line.Length > 0);

        return string.Join("\n", lines);
    }
}
