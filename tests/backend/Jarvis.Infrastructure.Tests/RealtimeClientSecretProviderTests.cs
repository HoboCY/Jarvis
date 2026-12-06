using System.Net;
using System.Text;
using System.Text.Json;
using Jarvis.Application.Realtime;
using Jarvis.Infrastructure.Realtime;
using Microsoft.Extensions.Options;
using Xunit;

namespace Jarvis.Infrastructure.Tests;

public sealed class RealtimeClientSecretProviderTests
{
    [Fact]
    public async Task SendsCurrentClientSecretContractWithServerOnlyBearerAndStableSafetyMetadata()
    {
        var handler = new RecordingHandler();
        using var httpClient = new HttpClient(handler)
        {
            BaseAddress = new Uri("https://api.openai.test/")
        };
        var options = Options.Create(new OpenAiRealtimeOptions
        {
            ApiKey = "server-key-placeholder",
            BaseUrl = "https://api.openai.test/",
            RealtimeModel = "gpt-4o-realtime-preview",
            RealtimeVoice = "alloy",
            AllowedVoices = ["alloy"],
            SafetyIdentifierSalt = "test-salt",
            ClientSecretLifetimeSeconds = 600
        });
        var provider = new OpenAiRealtimeClientSecretProvider(httpClient, options);
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");

        var result = await provider.CreateAsync(
            new RealtimeClientSecretProviderRequest(
                userId,
                new ContextPackage(7, "fixed safety", "", "", [], "", ""),
                SafetyIdentifier.Create(userId, "test-salt"),
                null),
            CancellationToken.None);

        Assert.Equal("ek_test_secret", result.Value);
        Assert.Equal("oai-session-1", result.ExternalSessionId);
        Assert.Equal("gpt-4o-realtime-preview", result.Model);
        Assert.Equal("alloy", result.Voice);
        Assert.Equal("https://api.openai.test/v1/realtime/calls", result.WebRtcUrl);
        Assert.Equal("Bearer server-key-placeholder", handler.Authorization);
        Assert.Equal(HttpMethod.Post, handler.Method);
        Assert.Equal("/v1/realtime/client_secrets", handler.Path);
        Assert.NotNull(handler.Body);
        using var body = JsonDocument.Parse(handler.Body!);
        var root = body.RootElement;
        Assert.Equal("created_at", root.GetProperty("expires_after").GetProperty("anchor").GetString());
        Assert.Equal(600, root.GetProperty("expires_after").GetProperty("seconds").GetInt32());
        var session = root.GetProperty("session");
        Assert.Equal("realtime", session.GetProperty("type").GetString());
        Assert.Contains("playback", session.GetProperty("instructions").GetString(), StringComparison.Ordinal);
        Assert.Equal("none", session.GetProperty("tool_choice").GetString());
        Assert.Empty(session.GetProperty("tools").EnumerateArray());
        var inputAudio = session.GetProperty("audio").GetProperty("input");
        Assert.Equal("near_field", inputAudio.GetProperty("noise_reduction").GetProperty("type").GetString());
        Assert.Equal("gpt-4o-mini-transcribe", inputAudio.GetProperty("transcription").GetProperty("model").GetString());
        Assert.Equal("zh", inputAudio.GetProperty("transcription").GetProperty("language").GetString());
        var turnDetection = inputAudio.GetProperty("turn_detection");
        Assert.Equal("server_vad", turnDetection.GetProperty("type").GetString());
        Assert.False(turnDetection.GetProperty("create_response").GetBoolean());
        Assert.True(turnDetection.GetProperty("interrupt_response").GetBoolean());
        Assert.Equal(0.6, turnDetection.GetProperty("threshold").GetDouble());
        Assert.Equal(300, turnDetection.GetProperty("prefix_padding_ms").GetInt32());
        Assert.Equal(1000, turnDetection.GetProperty("silence_duration_ms").GetInt32());
        Assert.Equal("alloy", session.GetProperty("audio").GetProperty("output").GetProperty("voice").GetString());
        var safety = session.GetProperty("tracing").GetProperty("metadata").GetProperty("safety_identifier").GetString();
        Assert.NotNull(safety);
        Assert.InRange(safety!.Length, 1, 64);
        Assert.DoesNotContain(userId.ToString("D"), safety, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("server-key-placeholder", handler.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NormalizesOfficialOpenAiV1BaseUrlAndAlwaysUsesBearerAuthentication()
    {
        var handler = new RecordingHandler();
        using var httpClient = new HttpClient(handler)
        {
            BaseAddress = new Uri("https://api.openai.com/v1")
        };
        var options = Options.Create(new OpenAiRealtimeOptions
        {
            ApiKey = "openai-key-placeholder",
            BaseUrl = "https://api.openai.com/v1",
            RealtimeModel = "gpt-realtime-2.1-mini",
            RealtimeVoice = "alloy",
            AllowedVoices = ["alloy"],
            SafetyIdentifierSalt = "test-salt",
            ClientSecretLifetimeSeconds = 600
        });
        var provider = new OpenAiRealtimeClientSecretProvider(httpClient, options);
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");

        var result = await provider.CreateAsync(
            new RealtimeClientSecretProviderRequest(
                userId,
                new ContextPackage(7, "fixed safety", "", "", [], "", ""),
                SafetyIdentifier.Create(userId, "test-salt"),
                null),
            CancellationToken.None);

        Assert.Equal("Bearer openai-key-placeholder", handler.Authorization);
        Assert.Null(handler.ApiKey);
        Assert.Equal("/v1/realtime/client_secrets", handler.Path);
        Assert.Equal("https://api.openai.com/v1/realtime/calls", result.WebRtcUrl);
        Assert.NotNull(handler.Body);
        using var body = JsonDocument.Parse(handler.Body!);
        var safety = body.RootElement
            .GetProperty("session")
            .GetProperty("tracing")
            .GetProperty("metadata")
            .GetProperty("safety_identifier")
            .GetString();
        Assert.False(string.IsNullOrWhiteSpace(safety));
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public string? Authorization { get; private set; }

        public string? ApiKey { get; private set; }

        public HttpMethod? Method { get; private set; }

        public string? Path { get; private set; }

        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Authorization = request.Headers.Authorization?.ToString();
            ApiKey = request.Headers.TryGetValues("api-key", out var values) ? values.Single() : null;
            Method = request.Method;
            Path = request.RequestUri?.PathAndQuery;
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "{\"value\":\"ek_test_secret\",\"expires_at\":1900000000,\"session\":{\"id\":\"oai-session-1\",\"model\":\"gpt-4o-realtime-preview\",\"voice\":\"alloy\"}}",
                    Encoding.UTF8,
                    "application/json")
            };
        }
    }
}
