namespace Jarvis.Infrastructure.Knowledge;

public sealed class KnowledgeOptions
{
    public const string SectionName = "Knowledge";

    /// <summary>
    /// Embedding provider mode: Auto | OpenAI | OpenAICompatible | Ollama | None.
    /// </summary>
    public string EmbeddingProvider { get; set; } = "Auto";

    public string EmbeddingModel { get; set; } = "text-embedding-3-small";

    public string EmbeddingBaseUrl { get; set; } = string.Empty;

    public string EmbeddingApiKey { get; set; } = string.Empty;

    public int? EmbeddingDimensions { get; set; }

    public int EmbeddingTimeoutSeconds { get; set; } = 20;

    public bool SyncWorkerEnabled { get; set; } = true;

    public int SyncWorkerPollingIntervalMs { get; set; } = 60_000;

    public int MaxFolderFilesPerSource { get; set; } = 1_000;
}
