using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Jarvis.Contracts;
using Jarvis.Infrastructure.Data;
using Jarvis.Infrastructure.Email;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Jarvis.Api.IntegrationTests;

public sealed class EmailOAuthApiTests
{
    [Fact]
    public async Task OutlookOAuthPkceConnectPersistsEncryptedRefreshTokenAndSupportsDisconnect()
    {
        const string rawRefreshToken = "outlook-secret-refresh-token-value-12345";
        var stubFactory = new StubOAuthHttpClientFactory(request =>
        {
            var uri = request.RequestUri!.AbsoluteUri;
            if (uri.Contains("/oauth2/v2.0/token", StringComparison.Ordinal))
            {
                return JsonResponse($$"""
                {
                  "access_token": "outlook-live-access-token",
                  "refresh_token": "{{rawRefreshToken}}",
                  "expires_in": 3600,
                  "scope": "https://graph.microsoft.com/Mail.Read offline_access"
                }
                """);
            }

            if (uri.Contains("/me?$select=mail", StringComparison.Ordinal))
            {
                return JsonResponse("""{"mail":"hobo@outlook.com"}""");
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var baseFactory = new TestApplicationFactory();
        using var factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Email:Outlook:ClientId"] = "test-outlook-public-client-id",
                ["Email:Gmail:ClientId"] = "test-gmail-client-id"
            }));
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IHttpClientFactory>();
                services.AddSingleton<IHttpClientFactory>(stubFactory);
            });
        });

        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", baseFactory.Token);

        var initial = await client.GetFromJsonAsync<EmailAccountsListResponse>("/api/v1/email/accounts");
        Assert.NotNull(initial);
        Assert.Equal(2, initial.Accounts.Count);
        var outlookInitial = initial.Accounts.Single(account => account.Provider == EmailProviderValue.Outlook);
        Assert.False(outlookInitial.Connected);
        Assert.True(outlookInitial.OAuthReady);

        using var startResponse = await client.PostAsync("/api/v1/email/oauth/outlook/start", content: null);
        Assert.Equal(HttpStatusCode.OK, startResponse.StatusCode);
        var started = await startResponse.Content.ReadFromJsonAsync<StartEmailOAuthResponse>();
        Assert.NotNull(started);
        Assert.Contains("code_challenge_method=S256", started.AuthorizationUrl);
        Assert.Contains("test-outlook-public-client-id", started.AuthorizationUrl);
        Assert.Contains(Uri.EscapeDataString(started.State), started.AuthorizationUrl);

        // Anonymous browser callback with valid one-time PKCE state completes onboarding.
        using var anonymousClient = factory.CreateClient();
        using var callbackResponse = await anonymousClient.GetAsync(
            $"/api/v1/email/oauth/outlook/callback?code=auth-code-1&state={Uri.EscapeDataString(started.State)}");
        Assert.Equal(HttpStatusCode.OK, callbackResponse.StatusCode);
        var html = await callbackResponse.Content.ReadAsStringAsync();
        Assert.Contains("hobo@outlook.com", html);
        Assert.DoesNotContain(rawRefreshToken, html);

        // Replaying the same one-time state must fail closed.
        using var replayResponse = await anonymousClient.GetAsync(
            $"/api/v1/email/oauth/outlook/callback?code=auth-code-1&state={Uri.EscapeDataString(started.State)}");
        Assert.Equal(HttpStatusCode.BadRequest, replayResponse.StatusCode);

        // Connected account is now visible and refresh token is stored encrypted, never plaintext.
        var connected = await client.GetFromJsonAsync<EmailAccountsListResponse>("/api/v1/email/accounts");
        var outlookConnected = connected!.Accounts.Single(account => account.Provider == EmailProviderValue.Outlook);
        Assert.True(outlookConnected.Connected);
        Assert.Equal("hobo@outlook.com", outlookConnected.DisplayAddress);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<JarvisDbContext>();
            var row = await db.EmailConnections.SingleAsync();
            Assert.NotEqual(rawRefreshToken, row.ProtectedRefreshToken);
            Assert.DoesNotContain(rawRefreshToken, row.ProtectedRefreshToken, StringComparison.Ordinal);
        }

        // Disconnecting revokes the connection cleanly.
        using var disconnectResponse = await client.DeleteAsync("/api/v1/email/accounts/outlook");
        Assert.Equal(HttpStatusCode.OK, disconnectResponse.StatusCode);
        var disconnected = await disconnectResponse.Content.ReadFromJsonAsync<DisconnectEmailAccountResponse>();
        Assert.NotNull(disconnected);
        Assert.True(disconnected.Disconnected);

        var afterDisconnect = await client.GetFromJsonAsync<EmailAccountsListResponse>("/api/v1/email/accounts");
        Assert.False(afterDisconnect!.Accounts.Single(account => account.Provider == EmailProviderValue.Outlook).Connected);
    }

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

    private sealed class StubOAuthHttpClientFactory(Func<HttpRequestMessage, HttpResponseMessage> responder) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new Handler(responder), disposeHandler: false);

        private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                Task.FromResult(responder(request));
        }
    }
}
