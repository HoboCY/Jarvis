namespace Jarvis.Application.Web;

public sealed class WebToolService(
    IWebSearchClient searchClient,
    IWebPageFetcher pageFetcher)
{
    public const int DefaultMaxResults = 5;
    public const int MaxAllowedResults = 10;

    public Task<WebSearchResponse> SearchAsync(
        string? query,
        int? maxResults,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return Task.FromResult(new WebSearchResponse(
                Succeeded: false,
                Provider: "none",
                Query: string.Empty,
                Results: [],
                Error: "Search query cannot be empty."));
        }

        var normalizedQuery = query.Trim();
        if (normalizedQuery.Length > 500)
        {
            normalizedQuery = normalizedQuery[..500];
        }

        var limit = Math.Clamp(maxResults ?? DefaultMaxResults, 1, MaxAllowedResults);
        return searchClient.SearchAsync(normalizedQuery, limit, cancellationToken);
    }

    public Task<WebPageFetchResult> FetchPageAsync(
        string? rawUrl,
        CancellationToken cancellationToken)
    {
        if (!WebUrlGuard.TryValidatePublicHttpUri(rawUrl, out var uri, out var error) || uri is null)
        {
            return Task.FromResult(new WebPageFetchResult(
                Succeeded: false,
                Url: rawUrl ?? string.Empty,
                FinalUrl: rawUrl ?? string.Empty,
                Title: null,
                ContentType: null,
                ContentText: string.Empty,
                Error: error ?? "Invalid URL."));
        }

        return pageFetcher.FetchAsync(uri, cancellationToken);
    }
}
