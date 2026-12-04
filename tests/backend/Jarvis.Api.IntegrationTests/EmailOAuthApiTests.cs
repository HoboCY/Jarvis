using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Jarvis.Application.Email;
using Jarvis.Contracts;
using Jarvis.Infrastructure.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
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

    [Fact]
    public async Task ProtectedRefreshTokenRemainsDecryptableAcrossDifferentContentRootPaths()
    {
        const string rawRefreshToken = "outlook-cross-root-refresh-token-98765";
        var tempRoot = Path.Combine(Path.GetTempPath(), $"jarvis-dp-test-{Guid.NewGuid():N}");
        var contentRootA = Path.Combine(tempRoot, "root-a");
        var contentRootB = Path.Combine(tempRoot, "root-b");
        var keysDir = Path.Combine(tempRoot, "keys");
        var dbPath = Path.Combine(tempRoot, "shared.db");
        Directory.CreateDirectory(contentRootA);
        Directory.CreateDirectory(contentRootB);
        Directory.CreateDirectory(keysDir);

        var stubFactory = CreateOutlookStubFactory(rawRefreshToken, "hobo@outlook.com");

        try
        {
            using (var baseFactoryA = new TestApplicationFactory(dbPath, deleteDatabaseOnDispose: false, outboxPublisher: null))
            using (var factoryA = baseFactoryA.WithWebHostBuilder(builder =>
            {
                builder.UseContentRoot(contentRootA);
                builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Email:Outlook:ClientId"] = "test-outlook-public-client-id"
                }));
                builder.ConfigureTestServices(services =>
                {
                    services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(keysDir));
                    services.RemoveAll<IHttpClientFactory>();
                    services.AddSingleton<IHttpClientFactory>(stubFactory);
                });
            }))
            {
                using var clientA = factoryA.CreateClient();
                clientA.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", baseFactoryA.Token);

                using var startResponse = await clientA.PostAsync("/api/v1/email/oauth/outlook/start", content: null);
                Assert.Equal(HttpStatusCode.OK, startResponse.StatusCode);
                var started = await startResponse.Content.ReadFromJsonAsync<StartEmailOAuthResponse>();
                Assert.NotNull(started);

                using var anonymousClient = factoryA.CreateClient();
                using var callbackResponse = await anonymousClient.GetAsync(
                    $"/api/v1/email/oauth/outlook/callback?code=auth-code-cross-root&state={Uri.EscapeDataString(started.State)}");
                Assert.Equal(HttpStatusCode.OK, callbackResponse.StatusCode);
            }

            using var baseFactoryB = new TestApplicationFactory(dbPath, deleteDatabaseOnDispose: false, outboxPublisher: null);
            using var factoryB = baseFactoryB.WithWebHostBuilder(builder =>
            {
                builder.UseContentRoot(contentRootB);
                builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Email:Outlook:ClientId"] = "test-outlook-public-client-id"
                }));
                builder.ConfigureTestServices(services =>
                {
                    services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(keysDir));
                    services.RemoveAll<IHttpClientFactory>();
                    services.AddSingleton<IHttpClientFactory>(stubFactory);
                });
            });

            using var clientB = factoryB.CreateClient();
            clientB.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", baseFactoryB.Token);

            var accounts = await clientB.GetFromJsonAsync<EmailAccountsListResponse>("/api/v1/email/accounts");
            Assert.NotNull(accounts);
            var outlook = accounts.Accounts.Single(account => account.Provider == EmailProviderValue.Outlook);
            Assert.True(outlook.Connected);
            Assert.Equal("hobo@outlook.com", outlook.DisplayAddress);

            await using var scope = factoryB.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<JarvisDbContext>();
            var row = await db.EmailConnections.SingleAsync();
            var protector = scope.ServiceProvider.GetRequiredService<IEmailTokenProtector>();
            Assert.Equal(rawRefreshToken, protector.Unprotect(row.ProtectedRefreshToken));
            Assert.True(protector.TryUnprotect(row.ProtectedRefreshToken, out var unprotected));
            Assert.Equal(rawRefreshToken, unprotected);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public async Task UndecryptableStoredRefreshTokenReportsDisconnectedWithReconnectDetail()
    {
        const string freshRefreshToken = "outlook-fresh-refresh-token-54321";
        var stubFactory = CreateOutlookStubFactory(freshRefreshToken, "hobo@outlook.com");

        using var baseFactory = new TestApplicationFactory();
        using var factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Email:Outlook:ClientId"] = "test-outlook-public-client-id"
            }));
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IHttpClientFactory>();
                services.AddSingleton<IHttpClientFactory>(stubFactory);
            });
        });

        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", baseFactory.Token);

        Guid userId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<JarvisDbContext>();
            userId = await db.Users.Select(user => user.Id).SingleAsync();
            var store = scope.ServiceProvider.GetRequiredService<IEmailConnectionStore>();
            await store.UpsertAsync(
                userId,
                EmailProviderKind.Outlook,
                "hobo@outlook.com",
                "not-a-valid-protected-payload",
                "https://graph.microsoft.com/Mail.Read offline_access",
                CancellationToken.None);
        }

        var accounts = await client.GetFromJsonAsync<EmailAccountsListResponse>("/api/v1/email/accounts");
        Assert.NotNull(accounts);
        var outlook = accounts.Accounts.Single(account => account.Provider == EmailProviderValue.Outlook);
        Assert.False(outlook.Connected);
        Assert.True(outlook.OAuthReady);
        Assert.Equal("hobo@outlook.com", outlook.DisplayAddress);
        Assert.Contains("无法解密", outlook.Detail);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var toolService = scope.ServiceProvider.GetRequiredService<EmailToolService>();
            var statuses = await toolService.ListAccountsAsync(userId, CancellationToken.None);
            var outlookStatus = statuses.Single(item => item.Provider == EmailProviderKind.Outlook);
            Assert.False(outlookStatus.Configured);
            Assert.Equal("hobo@outlook.com", outlookStatus.DisplayAddress);
        }

        // Reconnecting overwrites the undecryptable token and restores Connected=true.
        using var startResponse = await client.PostAsync("/api/v1/email/oauth/outlook/start", content: null);
        Assert.Equal(HttpStatusCode.OK, startResponse.StatusCode);
        var started = await startResponse.Content.ReadFromJsonAsync<StartEmailOAuthResponse>();
        Assert.NotNull(started);

        using var anonymousClient = factory.CreateClient();
        using var callbackResponse = await anonymousClient.GetAsync(
            $"/api/v1/email/oauth/outlook/callback?code=auth-code-reconnect&state={Uri.EscapeDataString(started.State)}");
        Assert.Equal(HttpStatusCode.OK, callbackResponse.StatusCode);

        var reconnected = await client.GetFromJsonAsync<EmailAccountsListResponse>("/api/v1/email/accounts");
        var outlookReconnected = reconnected!.Accounts.Single(account => account.Provider == EmailProviderValue.Outlook);
        Assert.True(outlookReconnected.Connected);
        Assert.Equal("hobo@outlook.com", outlookReconnected.DisplayAddress);
    }

    [Fact]
    public async Task OAuthStartRequestsWriteScopesAndAccountsDistinguishReadOnlyVsReadWriteDetail()
    {
        using var baseFactory = new TestApplicationFactory();
        using var factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Email:Outlook:ClientId"] = "test-outlook-public-client-id",
                ["Email:Gmail:ClientId"] = "test-gmail-client-id"
            }));
        });

        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", baseFactory.Token);

        using var outlookStartResponse = await client.PostAsync("/api/v1/email/oauth/outlook/start", content: null);
        Assert.Equal(HttpStatusCode.OK, outlookStartResponse.StatusCode);
        var outlookStart = await outlookStartResponse.Content.ReadFromJsonAsync<StartEmailOAuthResponse>();
        Assert.Contains("Mail.ReadWrite", Uri.UnescapeDataString(outlookStart!.AuthorizationUrl), StringComparison.Ordinal);

        using var gmailStartResponse = await client.PostAsync("/api/v1/email/oauth/gmail/start", content: null);
        Assert.Equal(HttpStatusCode.OK, gmailStartResponse.StatusCode);
        var gmailStart = await gmailStartResponse.Content.ReadFromJsonAsync<StartEmailOAuthResponse>();
        Assert.Contains("gmail.modify", Uri.UnescapeDataString(gmailStart!.AuthorizationUrl), StringComparison.Ordinal);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<JarvisDbContext>();
            var userId = await db.Users.Select(user => user.Id).SingleAsync();
            var protector = scope.ServiceProvider.GetRequiredService<IEmailTokenProtector>();
            var store = scope.ServiceProvider.GetRequiredService<IEmailConnectionStore>();
            await store.UpsertAsync(
                userId,
                EmailProviderKind.Outlook,
                "readonly@outlook.com",
                protector.Protect("readonly-refresh"),
                "https://graph.microsoft.com/Mail.Read offline_access",
                CancellationToken.None);
            await store.UpsertAsync(
                userId,
                EmailProviderKind.Gmail,
                "readwrite@gmail.com",
                protector.Protect("readwrite-refresh"),
                "https://www.googleapis.com/auth/gmail.modify email",
                CancellationToken.None);
        }

        var accounts = await client.GetFromJsonAsync<EmailAccountsListResponse>("/api/v1/email/accounts");
        var outlook = accounts!.Accounts.Single(account => account.Provider == EmailProviderValue.Outlook);
        var gmail = accounts.Accounts.Single(account => account.Provider == EmailProviderValue.Gmail);
        Assert.True(outlook.Connected);
        Assert.Contains("只读", outlook.Detail, StringComparison.Ordinal);
        Assert.True(gmail.Connected);
        Assert.Contains("自动标已读", gmail.Detail, StringComparison.Ordinal);
    }

    private static StubOAuthHttpClientFactory CreateOutlookStubFactory(string refreshToken, string mail) =>
        new(request =>
        {
            var uri = request.RequestUri!.AbsoluteUri;
            if (uri.Contains("/oauth2/v2.0/token", StringComparison.Ordinal))
            {
                return JsonResponse($$"""
                {
                  "access_token": "outlook-live-access-token",
                  "refresh_token": "{{refreshToken}}",
                  "expires_in": 3600,
                  "scope": "https://graph.microsoft.com/Mail.Read offline_access"
                }
                """);
            }

            if (uri.Contains("/me?$select=mail", StringComparison.Ordinal))
            {
                return JsonResponse($$"""{"mail":"{{mail}}"}""");
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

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
