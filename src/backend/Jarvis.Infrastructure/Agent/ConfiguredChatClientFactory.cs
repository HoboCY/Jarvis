using System.ClientModel;
using System.ClientModel.Primitives;
using Jarvis.Infrastructure.Budgets;
using Jarvis.Infrastructure.Realtime;
using Jarvis.Infrastructure.Responses;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using OpenAI;

namespace Jarvis.Infrastructure.Agent;

public interface ITextAgentChatClientFactory
{
    IChatClient CreateChatClient();
}

/// <summary>
/// Creates a Microsoft.Extensions.AI <see cref="IChatClient"/> backed by the configured
/// OpenAI or DeepSeek endpoint so Microsoft Agent Framework runs identically on either provider.
/// </summary>
public sealed class ConfiguredChatClientFactory(
    IOptions<ResponsesOptions> responsesOptions,
    IOptions<DeepSeekOptions> deepSeekOptions,
    IOptions<OpenAiRealtimeOptions> openAiOptions,
    IPhase9bBudgetAdmission admission) : ITextAgentChatClientFactory, IDisposable
{
    private readonly HttpClient? httpClient = admission.Enabled
        ? Phase9bProviderHttpClient.Create(admission)
        : null;

    public IChatClient CreateChatClient()
    {
        var settings = responsesOptions.Value;
        var model = settings.Model;
        if (string.IsNullOrWhiteSpace(model))
        {
            throw new InvalidOperationException("Responses:Model is required for the backend text agent.");
        }

        string apiKey;
        Uri endpoint;
        if (string.Equals(settings.Provider, "DeepSeek", StringComparison.OrdinalIgnoreCase))
        {
            var deepSeek = deepSeekOptions.Value;
            apiKey = deepSeek.ApiKey;
            endpoint = NormalizeOpenAiCompatibleEndpoint(deepSeek.BaseUrl);
        }
        else
        {
            var openAi = openAiOptions.Value;
            apiKey = openAi.ApiKey;
            endpoint = NormalizeOpenAiCompatibleEndpoint(openAi.BaseUrl);
        }

        var clientOptions = new OpenAIClientOptions
        {
            Endpoint = endpoint
        };
        if (httpClient is not null)
        {
            clientOptions.Transport = new HttpClientPipelineTransport(httpClient);
        }

        var openAiClient = new OpenAIClient(new ApiKeyCredential(apiKey), clientOptions);
        return openAiClient.GetChatClient(model).AsIChatClient();
    }

    private static Uri NormalizeOpenAiCompatibleEndpoint(string rawBaseUrl)
    {
        var uri = new Uri(rawBaseUrl, UriKind.Absolute);
        var path = uri.AbsolutePath.TrimEnd('/');
        if (string.IsNullOrEmpty(path))
        {
            return new Uri(uri, "/v1/");
        }

        return uri;
    }

    public void Dispose() => httpClient?.Dispose();
}
