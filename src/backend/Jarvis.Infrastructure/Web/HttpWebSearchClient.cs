using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jarvis.Application.Web;
using Microsoft.Extensions.Options;

namespace Jarvis.Infrastructure.Web;

public sealed partial class HttpWebSearchClient(
    IHttpClientFactory httpClientFactory,
    IOptions<WebSearchOptions> options) : IWebSearchClient
{
    public const string HttpClientName = "WebSearchClient";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [GeneratedRegex(@"<a[^>]*class=""[^""]*result__a[^""]*""[^>]*href=""(?<href>[^""]+)""[^>]*>(?<title>.*?)</a>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex DuckDuckGoLinkRegex();

    [GeneratedRegex(@"<a[^>]*class=""[^""]*result__snippet[^""]*""[^>]*>(?<snippet>.*?)</a>|<div[^>]*class=""[^""]*result__snippet[^""]*""[^>]*>(?<snippet>.*?)</div>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex DuckDuckGoSnippetRegex();

    [GeneratedRegex(@"<[^>]+>", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex HtmlTagRegex();

    public async Task<WebSearchResponse> SearchAsync(
        string query,
        int maxResults,
        CancellationToken cancellationToken)
    {
        var settings = options.Value;
        if (!settings.Enabled || string.Equals(settings.Provider, "Disabled", StringComparison.OrdinalIgnoreCase))
        {
            return new WebSearchResponse(false, "disabled", query, [], "Web search is disabled in configuration.");
        }

        var effectiveLimit = Math.Clamp(maxResults, 1, Math.Max(1, settings.MaxSearchResults));
        var provider = ResolveProvider(settings);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(settings.TimeoutSeconds, 3, 60)));

        try
        {
            return provider switch
            {
                "tavily" => await SearchTavilyAsync(query, effectiveLimit, settings.TavilyApiKey, timeoutCts.Token),
                "brave" => await SearchBraveAsync(query, effectiveLimit, settings.BraveApiKey, timeoutCts.Token),
                _ => await SearchDuckDuckGoAsync(query, effectiveLimit, timeoutCts.Token)
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return new WebSearchResponse(false, provider, query, [], $"Web search timed out after {settings.TimeoutSeconds}s.");
        }
        catch (Exception ex)
        {
            return new WebSearchResponse(false, provider, query, [], $"Web search failed ({ex.GetType().Name}).");
        }
    }

    internal static string ResolveProvider(WebSearchOptions settings)
    {
        var configured = settings.Provider?.Trim() ?? "Auto";
        if (string.Equals(configured, "Tavily", StringComparison.OrdinalIgnoreCase))
        {
            return !string.IsNullOrWhiteSpace(settings.TavilyApiKey) ? "tavily" : "duckduckgo";
        }

        if (string.Equals(configured, "Brave", StringComparison.OrdinalIgnoreCase))
        {
            return !string.IsNullOrWhiteSpace(settings.BraveApiKey) ? "brave" : "duckduckgo";
        }

        if (string.Equals(configured, "DuckDuckGo", StringComparison.OrdinalIgnoreCase))
        {
            return "duckduckgo";
        }

        if (!string.IsNullOrWhiteSpace(settings.TavilyApiKey))
        {
            return "tavily";
        }

        if (!string.IsNullOrWhiteSpace(settings.BraveApiKey))
        {
            return "brave";
        }

        return "duckduckgo";
    }

    private async Task<WebSearchResponse> SearchTavilyAsync(
        string query,
        int maxResults,
        string apiKey,
        CancellationToken cancellationToken)
    {
        var client = httpClientFactory.CreateClient(HttpClientName);
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.tavily.com/search");
        request.Content = new StringContent(
            JsonSerializer.Serialize(new
            {
                api_key = apiKey,
                query,
                max_results = maxResults,
                include_answer = false
            }, JsonOptions),
            Encoding.UTF8,
            "application/json");

        using var response = await client.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return new WebSearchResponse(false, "tavily", query, [], $"Tavily returned HTTP {(int)response.StatusCode}.");
        }

        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        using var doc = JsonDocument.Parse(json);
        var items = new List<WebSearchResultItem>();
        if (doc.RootElement.TryGetProperty("results", out var resultsEl) && resultsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in resultsEl.EnumerateArray().Take(maxResults))
            {
                var title = item.TryGetProperty("title", out var t) ? t.GetString() ?? string.Empty : string.Empty;
                var url = item.TryGetProperty("url", out var u) ? u.GetString() ?? string.Empty : string.Empty;
                var snippet = item.TryGetProperty("content", out var c) ? c.GetString() ?? string.Empty : string.Empty;
                if (!string.IsNullOrWhiteSpace(url))
                {
                    items.Add(new WebSearchResultItem(title.Trim(), url.Trim(), snippet.Trim()));
                }
            }
        }

        return new WebSearchResponse(true, "tavily", query, items);
    }

    private async Task<WebSearchResponse> SearchBraveAsync(
        string query,
        int maxResults,
        string apiKey,
        CancellationToken cancellationToken)
    {
        var client = httpClientFactory.CreateClient(HttpClientName);
        var url = $"https://api.search.brave.com/res/v1/web/search?q={Uri.EscapeDataString(query)}&count={maxResults}";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.TryAddWithoutValidation("X-Subscription-Token", apiKey);

        using var response = await client.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return new WebSearchResponse(false, "brave", query, [], $"Brave Search returned HTTP {(int)response.StatusCode}.");
        }

        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        using var doc = JsonDocument.Parse(json);
        var items = new List<WebSearchResultItem>();
        if (doc.RootElement.TryGetProperty("web", out var webEl)
            && webEl.TryGetProperty("results", out var resultsEl)
            && resultsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in resultsEl.EnumerateArray().Take(maxResults))
            {
                var title = item.TryGetProperty("title", out var t) ? t.GetString() ?? string.Empty : string.Empty;
                var itemUrl = item.TryGetProperty("url", out var u) ? u.GetString() ?? string.Empty : string.Empty;
                var snippet = item.TryGetProperty("description", out var d) ? d.GetString() ?? string.Empty : string.Empty;
                if (!string.IsNullOrWhiteSpace(itemUrl))
                {
                    items.Add(new WebSearchResultItem(title.Trim(), itemUrl.Trim(), snippet.Trim()));
                }
            }
        }

        return new WebSearchResponse(true, "brave", query, items);
    }

    private async Task<WebSearchResponse> SearchDuckDuckGoAsync(
        string query,
        int maxResults,
        CancellationToken cancellationToken)
    {
        var client = httpClientFactory.CreateClient(HttpClientName);
        var url = $"https://html.duckduckgo.com/html/?q={Uri.EscapeDataString(query)}";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("JarvisAssistant/1.0 (+https://github.com/jarvis)");

        using var response = await client.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return new WebSearchResponse(false, "duckduckgo", query, [], $"DuckDuckGo returned HTTP {(int)response.StatusCode}.");
        }

        var html = await response.Content.ReadAsStringAsync(cancellationToken);
        var items = ParseDuckDuckGoHtml(html, maxResults);
        return new WebSearchResponse(true, "duckduckgo", query, items);
    }

    internal static IReadOnlyList<WebSearchResultItem> ParseDuckDuckGoHtml(string html, int maxResults)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return [];
        }

        var linkMatches = DuckDuckGoLinkRegex().Matches(html);
        var snippetMatches = DuckDuckGoSnippetRegex().Matches(html);
        var items = new List<WebSearchResultItem>();

        for (var i = 0; i < linkMatches.Count && items.Count < maxResults; i++)
        {
            var match = linkMatches[i];
            var rawHref = WebUtility.HtmlDecode(match.Groups["href"].Value);
            var resolvedUrl = UnwrapDuckDuckGoUrl(rawHref);
            if (string.IsNullOrWhiteSpace(resolvedUrl))
            {
                continue;
            }

            var title = StripHtml(match.Groups["title"].Value);
            var snippet = i < snippetMatches.Count
                ? StripHtml(snippetMatches[i].Groups["snippet"].Value)
                : string.Empty;
            items.Add(new WebSearchResultItem(title, resolvedUrl, snippet));
        }

        return items;
    }

    private static string UnwrapDuckDuckGoUrl(string rawHref)
    {
        if (string.IsNullOrWhiteSpace(rawHref))
        {
            return string.Empty;
        }

        if (rawHref.StartsWith("//", StringComparison.Ordinal))
        {
            rawHref = "https:" + rawHref;
        }
        else if (rawHref.StartsWith('/'))
        {
            rawHref = "https://duckduckgo.com" + rawHref;
        }

        if (Uri.TryCreate(rawHref, UriKind.Absolute, out var uri))
        {
            var query = uri.Query;
            if (!string.IsNullOrEmpty(query))
            {
                foreach (var segment in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
                {
                    var idx = segment.IndexOf('=');
                    if (idx > 0 && string.Equals(segment[..idx], "uddg", StringComparison.Ordinal))
                    {
                        return Uri.UnescapeDataString(segment[(idx + 1)..]);
                    }
                }
            }

            return uri.AbsoluteUri;
        }

        return rawHref;
    }

    private static string StripHtml(string raw)
    {
        var noTags = HtmlTagRegex().Replace(raw, " ");
        var decoded = WebUtility.HtmlDecode(noTags);
        return string.Join(' ', decoded.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }
}
