namespace Jarvis.Infrastructure.Web;

public sealed class WebSearchOptions
{
    public const string SectionName = "WebSearch";

    public bool Enabled { get; set; } = true;

    public string Provider { get; set; } = "Auto";

    public string TavilyApiKey { get; set; } = string.Empty;

    public string BraveApiKey { get; set; } = string.Empty;

    public int TimeoutSeconds { get; set; } = 15;

    public int MaxFetchBytes { get; set; } = 524_288;

    public int MaxExtractedChars { get; set; } = 12_000;

    public int MaxSearchResults { get; set; } = 8;
}
