using System.ClientModel;
using Jarvis.Application.Knowledge;
using Jarvis.Infrastructure.Realtime;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenAI;

namespace Jarvis.Infrastructure.Knowledge;

public sealed partial class OpenAiCompatibleEmbeddingGenerator(
    IOptions<KnowledgeOptions> knowledgeOptions,
    IOptions<OpenAiRealtimeOptions> openAiOptions,
    ILogger<OpenAiCompatibleEmbeddingGenerator> logger) : IKnowledgeEmbeddingGenerator
{
    private const int BatchSize = 32;

    private static readonly HashSet<string> PlaceholderKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "openapi-generation-placeholder",
        "test-openai-key",
        "placeholder",
        "changeme"
    };

    public bool IsConfigured => ResolveConfig() is not null;

    public string ProviderName => ResolveConfig()?.Provider ?? "None";

    public string? ModelName => ResolveConfig()?.Model;

    public async Task<IReadOnlyList<EmbeddingVector>?> GenerateAsync(
        IReadOnlyList<string> inputs,
        CancellationToken cancellationToken)
    {
        if (inputs.Count == 0)
        {
            return [];
        }

        var config = ResolveConfig();
        if (config is null)
        {
            return null;
        }

        try
        {
            var clientOptions = new OpenAIClientOptions
            {
                Endpoint = config.Endpoint
            };
            var openAiClient = new OpenAIClient(new ApiKeyCredential(config.ApiKey), clientOptions);
            var generator = openAiClient.GetEmbeddingClient(config.Model).AsIEmbeddingGenerator();

            var options = config.Dimensions is > 0
                ? new EmbeddingGenerationOptions { Dimensions = config.Dimensions }
                : null;

            var results = new List<EmbeddingVector>(inputs.Count);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(knowledgeOptions.Value.EmbeddingTimeoutSeconds, 3, 120)));

            for (var offset = 0; offset < inputs.Count; offset += BatchSize)
            {
                var batch = inputs.Skip(offset).Take(BatchSize).ToArray();
                var generated = await generator.GenerateAsync(batch, options, timeoutCts.Token);
                foreach (var embedding in generated)
                {
                    var values = embedding.Vector.ToArray();
                    results.Add(new EmbeddingVector(values, config.Model, values.Length));
                }
            }

            return results;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            LogEmbeddingFailed(logger, config.Provider, config.Model, ex);
            return null;
        }
    }

    private ResolvedEmbeddingConfig? ResolveConfig()
    {
        var opts = knowledgeOptions.Value;
        var provider = (opts.EmbeddingProvider ?? "Auto").Trim();
        if (string.Equals(provider, "None", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var model = string.IsNullOrWhiteSpace(opts.EmbeddingModel)
            ? "text-embedding-3-small"
            : opts.EmbeddingModel.Trim();

        if (string.Equals(provider, "Ollama", StringComparison.OrdinalIgnoreCase))
        {
            var baseUrl = string.IsNullOrWhiteSpace(opts.EmbeddingBaseUrl)
                ? "http://127.0.0.1:11434/v1/"
                : opts.EmbeddingBaseUrl.Trim();
            var apiKey = string.IsNullOrWhiteSpace(opts.EmbeddingApiKey)
                ? "ollama"
                : opts.EmbeddingApiKey.Trim();
            return new ResolvedEmbeddingConfig("Ollama", model, NormalizeEndpoint(baseUrl), apiKey, opts.EmbeddingDimensions);
        }

        if (string.Equals(provider, "OpenAICompatible", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(opts.EmbeddingBaseUrl) || string.IsNullOrWhiteSpace(opts.EmbeddingApiKey))
            {
                return null;
            }

            return new ResolvedEmbeddingConfig(
                "OpenAICompatible",
                model,
                NormalizeEndpoint(opts.EmbeddingBaseUrl.Trim()),
                opts.EmbeddingApiKey.Trim(),
                opts.EmbeddingDimensions);
        }

        // Auto or OpenAI
        var resolvedKey = !string.IsNullOrWhiteSpace(opts.EmbeddingApiKey)
            ? opts.EmbeddingApiKey.Trim()
            : openAiOptions.Value.ApiKey?.Trim();
        if (string.IsNullOrWhiteSpace(resolvedKey) || IsPlaceholderKey(resolvedKey))
        {
            return null;
        }

        var resolvedBase = !string.IsNullOrWhiteSpace(opts.EmbeddingBaseUrl)
            ? opts.EmbeddingBaseUrl.Trim()
            : openAiOptions.Value.BaseUrl?.Trim();
        if (string.IsNullOrWhiteSpace(resolvedBase) || !Uri.TryCreate(resolvedBase, UriKind.Absolute, out _))
        {
            resolvedBase = "https://api.openai.com/";
        }

        return new ResolvedEmbeddingConfig(
            "OpenAI",
            model,
            NormalizeEndpoint(resolvedBase),
            resolvedKey,
            opts.EmbeddingDimensions);
    }

    private static bool IsPlaceholderKey(string key) =>
        PlaceholderKeys.Contains(key) || key.StartsWith("test-", StringComparison.OrdinalIgnoreCase);

    private static Uri NormalizeEndpoint(string rawBaseUrl)
    {
        var uri = new Uri(rawBaseUrl, UriKind.Absolute);
        var path = uri.AbsolutePath.TrimEnd('/');
        return string.IsNullOrEmpty(path) ? new Uri(uri, "/v1/") : uri;
    }

    private sealed record ResolvedEmbeddingConfig(
        string Provider,
        string Model,
        Uri Endpoint,
        string ApiKey,
        int? Dimensions);

    [LoggerMessage(EventId = 3601, Level = LogLevel.Warning, Message = "Knowledge embedding generation failed for provider {Provider} model {Model}; degrading to FTS5.")]
    private static partial void LogEmbeddingFailed(ILogger logger, string provider, string model, Exception exception);
}
