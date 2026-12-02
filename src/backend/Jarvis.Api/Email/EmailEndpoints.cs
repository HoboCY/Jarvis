using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Jarvis.Api.Realtime;
using Jarvis.Application.Email;
using Jarvis.Contracts;
using Microsoft.AspNetCore.SignalR;

namespace Jarvis.Api.Email;

public static class EmailEndpoints
{
    private static readonly JsonSerializerOptions WebJsonOptions = new(JsonSerializerDefaults.Web);

    public static IEndpointRouteBuilder MapEmailEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/email");

        group.MapGet("/accounts", ListAccountsAsync)
            .RequireAuthorization()
            .WithName("ListEmailAccounts")
            .WithSummary("Lists Outlook and Gmail connection states for the authenticated user.")
            .Produces<EmailAccountsListResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapPost("/oauth/{provider}/start", StartOAuthAsync)
            .RequireAuthorization()
            .WithName("StartEmailOAuth")
            .WithSummary("Creates a PKCE OAuth authorization URL so the user can connect Outlook or Gmail in their browser.")
            .Produces<StartEmailOAuthResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapGet("/oauth/{provider}/callback", CompleteOAuthCallbackAsync)
            .AllowAnonymous()
            .WithName("CompleteEmailOAuthCallback")
            .WithSummary("Browser redirect callback that validates one-time PKCE state and persists the encrypted mailbox refresh token.")
            .Produces(StatusCodes.Status200OK, contentType: "text/html")
            .Produces(StatusCodes.Status400BadRequest, contentType: "text/html");

        group.MapDelete("/accounts/{provider}", DisconnectAsync)
            .RequireAuthorization()
            .WithName("DisconnectEmailAccount")
            .WithSummary("Disconnects an Outlook or Gmail account for the authenticated user.")
            .Produces<DisconnectEmailAccountResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapGet("/monitor", GetMonitorStatusAsync)
            .RequireAuthorization()
            .WithName("GetEmailMonitorStatus")
            .WithSummary("Gets scheduled important-email monitor preferences and last scan summary.")
            .Produces<EmailMonitorSettingsResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapPut("/monitor", UpdateMonitorSettingsAsync)
            .RequireAuthorization()
            .WithName("UpdateEmailMonitorSettings")
            .WithSummary("Updates scheduled important-email monitor preferences and VIP/keyword rules.")
            .Produces<EmailMonitorSettingsResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapPost("/monitor/run-now", RunMonitorNowAsync)
            .RequireAuthorization()
            .WithName("RunEmailMonitorNow")
            .WithSummary("Immediately scans connected mailboxes for new important emails and creates notifications.")
            .Produces<RunEmailMonitorResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        return endpoints;
    }

    private static async Task<IResult> ListAccountsAsync(
        HttpContext httpContext,
        IEmailOAuthService service,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        var response = await service.ListAccountsAsync(userId, cancellationToken);
        return TypedResults.Ok(response);
    }

    private static async Task<IResult> StartOAuthAsync(
        string provider,
        HttpContext httpContext,
        IEmailOAuthService service,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        if (!TryParseProvider(provider, out var parsedProvider))
        {
            return Problem(StatusCodes.Status400BadRequest, "Unsupported provider", "Provider must be 'outlook' or 'gmail'.");
        }

        var baseUri = new Uri($"{httpContext.Request.Scheme}://{httpContext.Request.Host}", UriKind.Absolute);
        var result = await service.StartOAuthAsync(userId, parsedProvider, baseUri, cancellationToken);
        return result.Succeeded && result.Value is not null
            ? TypedResults.Ok(result.Value)
            : Problem(result.StatusCode, "Email OAuth unavailable", result.Error);
    }

    private static async Task<IResult> CompleteOAuthCallbackAsync(
        string provider,
        string? code,
        string? state,
        string? error,
        IEmailOAuthService service,
        IHubContext<ClientHub> clientHub,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        if (!TryParseProvider(provider, out var parsedProvider))
        {
            return Results.Content(
                RenderHtmlPage("邮箱连接失败", "不支持的邮箱类型。", false),
                "text/html; charset=utf-8",
                statusCode: StatusCodes.Status400BadRequest);
        }

        var result = await service.CompleteCallbackAsync(parsedProvider, code, state, error, cancellationToken);
        if (result.Succeeded)
        {
            var providerSlug = parsedProvider == EmailProviderKind.Outlook ? "outlook" : "gmail";
            if (result.UserId is Guid userId)
            {
                var payload = JsonSerializer.SerializeToElement(
                    new
                    {
                        userId,
                        provider = providerSlug,
                        connected = true,
                        displayAddress = result.DisplayAddress
                    },
                    WebJsonOptions);
                var envelope = new OutboxEventEnvelope(
                    Guid.NewGuid(),
                    timeProvider.GetUtcNow().ToUnixTimeMilliseconds(),
                    "email.connectionUpdated",
                    payload);
                await clientHub.Clients.User(userId.ToString("D"))
                    .SendAsync("email.connectionUpdated", envelope, cancellationToken);
            }

            var label = parsedProvider == EmailProviderKind.Outlook ? "Outlook" : "Gmail";
            var address = WebUtility.HtmlEncode(result.DisplayAddress ?? label);
            var appLink = $"jarvis://email-connected?provider={providerSlug}";
            return Results.Content(
                RenderHtmlPage(
                    $"已成功接入 {label}",
                    $"账号 {address} 已连接到 Jarvis，正在自动返回 Jarvis 应用（桌面端会自动切到前台）。如未自动打开，可点击下方按钮或直接切回应用。",
                    true,
                    appLink),
                "text/html; charset=utf-8",
                statusCode: StatusCodes.Status200OK);
        }

        return Results.Content(
            RenderHtmlPage("邮箱连接未完成", WebUtility.HtmlEncode(result.Error ?? "请返回 Jarvis 重试。"), false),
            "text/html; charset=utf-8",
            statusCode: StatusCodes.Status400BadRequest);
    }

    private static async Task<IResult> DisconnectAsync(
        string provider,
        HttpContext httpContext,
        IEmailOAuthService service,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        if (!TryParseProvider(provider, out var parsedProvider))
        {
            return Problem(StatusCodes.Status400BadRequest, "Unsupported provider", "Provider must be 'outlook' or 'gmail'.");
        }

        var result = await service.DisconnectAsync(userId, parsedProvider, cancellationToken);
        return TypedResults.Ok(result);
    }

    private static async Task<IResult> GetMonitorStatusAsync(
        HttpContext httpContext,
        EmailMonitorService service,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        var response = await service.GetStatusAsync(userId, cancellationToken);
        return TypedResults.Ok(response);
    }

    private static async Task<IResult> UpdateMonitorSettingsAsync(
        UpdateEmailMonitorRequest request,
        HttpContext httpContext,
        EmailMonitorService service,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        var response = await service.UpdateSettingsAsync(userId, request, cancellationToken);
        return TypedResults.Ok(response);
    }

    private static async Task<IResult> RunMonitorNowAsync(
        HttpContext httpContext,
        EmailMonitorService service,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "Authentication is required.");
        }

        var response = await service.RunForUserAsync(userId, manualTrigger: true, cancellationToken);
        return TypedResults.Ok(response);
    }

    private static bool TryParseProvider(string? value, out EmailProviderKind provider)
    {
        provider = default;
        if (string.Equals(value?.Trim(), "outlook", StringComparison.OrdinalIgnoreCase))
        {
            provider = EmailProviderKind.Outlook;
            return true;
        }

        if (string.Equals(value?.Trim(), "gmail", StringComparison.OrdinalIgnoreCase))
        {
            provider = EmailProviderKind.Gmail;
            return true;
        }

        return false;
    }

    private static bool TryGetUserId(HttpContext context, out Guid userId)
    {
        var value = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
        return Guid.TryParse(value, out userId);
    }

    private static IResult Problem(int statusCode, string title, string? detail) =>
        Results.Problem(
            statusCode: statusCode,
            title: title,
            detail: detail,
            type: $"https://httpstatuses.com/{statusCode}");

    private static string RenderHtmlPage(string title, string message, bool succeeded, string? appDeepLink = null)
    {
        var encodedLink = string.IsNullOrWhiteSpace(appDeepLink) ? null : WebUtility.HtmlEncode(appDeepLink);
        var actionsHtml = encodedLink is null
            ? string.Empty
            : $"""<div class="actions"><a class="btn" href="{encodedLink}">打开 Jarvis 应用</a><button class="btn secondary" type="button" onclick="window.close()">关闭标签页</button></div>""";
        var scriptHtml = encodedLink is null
            ? string.Empty
            : $$"""
              <script>
                (function () {
                  var target = {{JsonSerializer.Serialize(appDeepLink)}};
                  setTimeout(function () {
                    try { window.location.href = target; } catch (e) {}
                  }, 180);
                })();
              </script>
              """;

        return $$"""
            <!doctype html>
            <html lang="zh-CN">
            <head>
              <meta charset="utf-8" />
              <meta name="viewport" content="width=device-width,initial-scale=1" />
              <title>{{WebUtility.HtmlEncode(title)}} - Jarvis</title>
              <style>
                body { font-family: -apple-system, BlinkMacSystemFont, sans-serif; background: #121410; color: #f4f6f0; display: grid; place-items: center; min-height: 100vh; margin: 0; padding: 24px; }
                main { max-width: 460px; padding: 28px; border-radius: 16px; background: #1a1d17; border: 1px solid {{(succeeded ? "#c7ee63" : "#e36d5b")}}; }
                h1 { margin: 0 0 12px; font-size: 20px; }
                p { margin: 0; line-height: 1.6; color: #c7ccc0; font-size: 14px; }
                .actions { display: flex; gap: 10px; margin-top: 20px; flex-wrap: wrap; }
                .btn { display: inline-flex; align-items: center; justify-content: center; padding: 10px 16px; border-radius: 10px; background: #c7ee63; color: #121410; font-size: 13px; font-weight: 600; text-decoration: none; border: none; cursor: pointer; }
                .btn.secondary { background: transparent; color: #c7ccc0; border: 1px solid #353b30; }
              </style>
            </head>
            <body>
              <main>
                <h1>{{WebUtility.HtmlEncode(title)}}</h1>
                <p>{{message}}</p>
                {{actionsHtml}}
              </main>
              {{scriptHtml}}
            </body>
            </html>
            """;
    }
}
