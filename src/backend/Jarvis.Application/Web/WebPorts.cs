using System.Net;

namespace Jarvis.Application.Web;

public sealed record WebSearchResultItem(
    string Title,
    string Url,
    string Snippet);

public sealed record WebSearchResponse(
    bool Succeeded,
    string Provider,
    string Query,
    IReadOnlyList<WebSearchResultItem> Results,
    string? Error = null);

public sealed record WebPageFetchResult(
    bool Succeeded,
    string Url,
    string FinalUrl,
    string? Title,
    string? ContentType,
    string ContentText,
    bool Truncated = false,
    string? Error = null);

public interface IWebSearchClient
{
    Task<WebSearchResponse> SearchAsync(
        string query,
        int maxResults,
        CancellationToken cancellationToken);
}

public interface IWebPageFetcher
{
    Task<WebPageFetchResult> FetchAsync(
        Uri uri,
        CancellationToken cancellationToken);
}

public interface IDnsResolver
{
    Task<IPAddress[]> GetHostAddressesAsync(string host, CancellationToken cancellationToken);
}
