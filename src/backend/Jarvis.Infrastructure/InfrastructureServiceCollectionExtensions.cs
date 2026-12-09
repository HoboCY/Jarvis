using Jarvis.Application.Conversations;
using Jarvis.Application.Actions;
using Jarvis.Application.Approvals;
using Jarvis.Application.Attachments;
using Jarvis.Application.Calendar;
using Jarvis.Application.Devices;
using Jarvis.Application.Email;
using Jarvis.Application.Identity;
using Jarvis.Application.Knowledge;
using Jarvis.Application.Mcp;
using Jarvis.Application.Memory;
using Jarvis.Application.Mobile;
using Jarvis.Application.Notifications;
using Jarvis.Application.Realtime;
using Jarvis.Application.Reminders;
using Jarvis.Application.Routines;
using Jarvis.Application.Responses;
using Jarvis.Application.Skills;
using Jarvis.Application.Tasks;
using Jarvis.Application.Web;
using Jarvis.Application.Workspaces;
using Jarvis.Infrastructure.Agent;
using Jarvis.Infrastructure.Agent.Plugins;
using Jarvis.Infrastructure.Actions;
using Jarvis.Infrastructure.Attachments;
using Jarvis.Infrastructure.Calendar;
using Jarvis.Infrastructure.Conversations;
using Jarvis.Infrastructure.Data;
using Jarvis.Infrastructure.Email;
using Jarvis.Infrastructure.Idempotency;
using Jarvis.Infrastructure.Knowledge;
using Jarvis.Infrastructure.Mcp;
using Jarvis.Infrastructure.Outbox;
using Jarvis.Infrastructure.Notifications;
using Jarvis.Infrastructure.Realtime;
using Jarvis.Infrastructure.Reminders;
using Jarvis.Infrastructure.Routines;
using Jarvis.Infrastructure.Skills;
using Jarvis.Infrastructure.Tasks;
using Jarvis.Infrastructure.Web;
using Jarvis.Infrastructure.Workspaces;
using Jarvis.Infrastructure.Devices;
using Jarvis.Infrastructure.Memory;
using Jarvis.Infrastructure.Mobile;
using Jarvis.Infrastructure.Responses;
using Jarvis.Infrastructure.Summaries;
using Jarvis.Infrastructure.Resilience;
using Jarvis.Infrastructure.Observability;
using Jarvis.Infrastructure.Budgets;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http;

namespace Jarvis.Infrastructure;

public static class InfrastructureServiceCollectionExtensions
{
    public static IServiceCollection AddJarvisInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        SQLitePCL.Batteries_V2.Init();

        services.TryAddSingleton<IRuntimeStateObserver, RuntimeStateObserver>();

        services.AddSingleton(TimeProvider.System);
        services.AddDbContext<JarvisDbContext>((serviceProvider, options) =>
        {
            var connectionString = serviceProvider.GetRequiredService<IConfiguration>()
                .GetConnectionString("Jarvis")
                ?? "Data Source=jarvis.db";
            options.UseSqlite(
                connectionString,
                sqlite => sqlite.MigrationsAssembly(typeof(JarvisDbContext).Assembly.FullName));
            options.AddInterceptors(serviceProvider.GetServices<DbCommandInterceptor>());
            options.AddInterceptors(serviceProvider.GetServices<DbConnectionInterceptor>());
        });
        services.AddSingleton<LocalUserIdentity>();
        services.AddOptions<MobileSessionOptions>()
            .Bind(configuration.GetSection(MobileSessionOptions.SectionName))
            .Validate(options => options.PairingLifetimeMs is >= 60_000 and <= 3_600_000, "MobileSession:PairingLifetimeMs must be between one and sixty minutes.")
            .Validate(options => options.AccessTokenLifetimeMs is >= 60_000 and <= 3_600_000, "MobileSession:AccessTokenLifetimeMs must be between one and sixty minutes.")
            .Validate(options => options.RefreshTokenLifetimeMs is >= 3_600_000 and <= 365L * 24 * 60 * 60_000, "MobileSession:RefreshTokenLifetimeMs is outside the supported range.")
            .Validate(options => options.ExchangePermitLimit is >= 1 and <= 100, "MobileSession:ExchangePermitLimit must be between 1 and 100.")
            .Validate(options => options.RefreshPermitLimit is >= 1 and <= 100, "MobileSession:RefreshPermitLimit must be between 1 and 100.")
            .ValidateOnStart();
        services.AddSingleton<IMobileAccessTokenStore, InMemoryMobileAccessTokenStore>();
        services.AddScoped<IMobilePairingStore, EfMobilePairingStore>();
        services.AddScoped<MobileSessionService>(serviceProvider => new MobileSessionService(
            serviceProvider.GetRequiredService<IMobilePairingStore>(),
            serviceProvider.GetRequiredService<IMobileAccessTokenStore>(),
            serviceProvider.GetRequiredService<TimeProvider>(),
            serviceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<MobileSessionOptions>>().Value));
        services.AddOptions<ResilienceOptions>()
            .Bind(configuration.GetSection(ResilienceOptions.SectionName))
            .Validate(options => options.MaxRetryAttempts is >= 0 and <= 5, "Resilience:MaxRetryAttempts must be between 0 and 5.")
            .Validate(options => options.RetryBaseDelayMs > 0, "Resilience:RetryBaseDelayMs must be positive.")
            .Validate(options => options.RetryMaxDelayMs >= options.RetryBaseDelayMs, "Resilience:RetryMaxDelayMs must not be less than RetryBaseDelayMs.")
            .Validate(options => options.AttemptTimeoutMs > 0, "Resilience:AttemptTimeoutMs must be positive.")
            .Validate(options => options.TotalTimeoutMs >= options.AttemptTimeoutMs, "Resilience:TotalTimeoutMs must not be less than AttemptTimeoutMs.")
            .Validate(options => options.CircuitFailureRatio is > 0 and <= 1, "Resilience:CircuitFailureRatio must be greater than 0 and at most 1.")
            .Validate(options => options.CircuitMinimumThroughput >= 2, "Resilience:CircuitMinimumThroughput must be at least 2.")
            .Validate(options => options.CircuitSamplingDurationMs >= 501, "Resilience:CircuitSamplingDurationMs must be at least 501ms.")
            .Validate(options => options.CircuitBreakDurationMs >= 501, "Resilience:CircuitBreakDurationMs must be at least 501ms.")
            .ValidateOnStart();
        services.AddOptions<Phase9bBudgetAdmissionOptions>()
            .Bind(configuration.GetSection(Phase9bBudgetAdmissionOptions.SectionName))
            .Validate(options => !options.Enabled
                || Path.IsPathFullyQualified(options.DescriptorPath),
                "BudgetAdmission:DescriptorPath must be an absolute path when enabled.")
            .Validate(options => !options.Enabled
                || Guid.TryParse(options.RunId, out _),
                "BudgetAdmission:RunId must be a GUID when enabled.")
            .ValidateOnStart();
        services.AddSingleton<IPhase9bBudgetAdmission, Phase9bBudgetAdmissionClient>();
        services.AddTransient<Phase9bProviderAdmissionHandler>();
        services.AddScoped<DatabaseInitializer>();
        services.AddOptions<IdempotencyOptions>()
            .Bind(configuration.GetSection(IdempotencyOptions.SectionName))
            .Validate(options => options.RetentionMs > 0, "Idempotency:RetentionMs must be positive.")
            .ValidateOnStart();
        services.AddScoped<IConversationStore, EfConversationStore>();
        services.AddScoped<ConversationService>();
        services.AddScoped<EfDeviceStore>();
        services.AddScoped<IDeviceStore>(serviceProvider => serviceProvider.GetRequiredService<EfDeviceStore>());
        services.AddScoped<IApprovalStore>(serviceProvider => serviceProvider.GetRequiredService<EfDeviceStore>());
        services.AddScoped<DeviceCoordinationService>();
        services.AddScoped<DeviceLeaseRecoveryService>();
        services.AddHostedService<DeviceLeaseRecoveryHostedService>();
        services.AddScoped<ApprovalService>();
        services.AddScoped<EfTaskStore>();
        services.AddScoped<ITaskStore>(serviceProvider => serviceProvider.GetRequiredService<EfTaskStore>());
        services.AddScoped<ITaskUserInputStore, EfTaskUserInputStore>();
        services.AddScoped<TaskService>();
        services.AddScoped<TaskUserInputService>();
        services.AddScoped<INotificationStore, EfNotificationStore>();
        services.AddScoped<NotificationService>();
        services.AddScoped<FakeDelayWorker>();
        services.AddSingleton<IFakeDelayAdapter, FakeDelayAdapter>();
        services.AddOptions<FakeDelayOptions>()
            .Bind(configuration.GetSection(FakeDelayOptions.SectionName))
            .Validate(options => options.DelayMs is >= 0 and <= 60_000, "FakeWorker:DelayMs must be between 0 and 60000.")
            .Validate(options => options.PollingIntervalMs is >= 25 and <= 60_000, "FakeWorker:PollingIntervalMs must be between 25 and 60000.")
            .Validate(options => options.LeaseRenewalIntervalMs is >= 1 and <= 60_000, "FakeWorker:LeaseRenewalIntervalMs must be between 1 and 60000.")
            .Validate(options => FakeDelayOptions.IsValidWorkerDeviceId(options.WorkerDeviceId), "FakeWorker:WorkerDeviceId must be empty or a non-empty GUID.")
            .ValidateOnStart();
        services.AddOptions<ResponsesWorkerOptions>()
            .Bind(configuration.GetSection(ResponsesWorkerOptions.SectionName))
            .Validate(options => options.PollingIntervalMs is >= 25 and <= 60_000, "ResponsesWorker:PollingIntervalMs must be between 25 and 60000.")
            .Validate(options => options.LeaseDurationMs > 0, "ResponsesWorker:LeaseDurationMs must be positive.")
            .ValidateOnStart();
        services.AddSingleton<ResponsesWorkerIdentity>();
        services.AddScoped<ResponsesWorker>();
        services.AddHostedService<ResponsesWorkerHostedService>();
        services.AddHostedService<FakeDelayWorkerHostedService>();
        services.AddSingleton<ContextAssembler>();
        services.AddSingleton<EphemeralSecretReplayCache>();
        services.AddSingleton<RealtimeClientSecretSingleFlight>();
        services
            .AddOptions<WakeWordOptions>()
            .Bind(configuration.GetSection(WakeWordOptions.SectionName))
            .Validate(options => options.Enabled, "WakeWord:Enabled must remain true for Desktop Realtime.")
            .Validate(options => string.Equals(options.Keyword, "贾维斯", StringComparison.Ordinal),
                "WakeWord:Keyword must be the supported Chinese keyword 贾维斯.")
            .ValidateOnStart();
        services.AddSingleton<IWakeWordConfigurationProvider, ConfiguredWakeWordConfigurationProvider>();
        services
            .AddOptions<OpenAiRealtimeOptions>()
            .Bind(configuration.GetSection(OpenAiRealtimeOptions.SectionName))
            .Validate(options => !string.IsNullOrWhiteSpace(options.ApiKey), "OpenAI:ApiKey is required.")
            .Validate(options => Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out _), "OpenAI:BaseUrl must be an absolute URI.")
            .Validate(options => !string.IsNullOrWhiteSpace(options.RealtimeModel), "OpenAI:RealtimeModel is required.")
            .Validate(options => !string.IsNullOrWhiteSpace(options.RealtimeVoice), "OpenAI:RealtimeVoice is required.")
            .Validate(options => options.AllowedVoices.Length > 0, "OpenAI:AllowedVoices must contain at least one server-approved voice.")
            .Validate(options => options.AllowedVoices.Contains(options.RealtimeVoice, StringComparer.OrdinalIgnoreCase), "OpenAI:RealtimeVoice must be in OpenAI:AllowedVoices.")
            .Validate(options => !string.IsNullOrWhiteSpace(options.SafetyIdentifierSalt), "OpenAI:SafetyIdentifierSalt is required.")
            .Validate(options => options.ClientSecretLifetimeSeconds is >= 60 and <= 3600, "OpenAI:ClientSecretLifetimeSeconds must be between 60 and 3600.")
            .ValidateOnStart();
        services
            .AddOptions<ResponsesOptions>()
            .Bind(configuration.GetSection(ResponsesOptions.SectionName))
            .Validate(options => string.Equals(options.Provider, "OpenAI", StringComparison.OrdinalIgnoreCase)
                || string.Equals(options.Provider, "DeepSeek", StringComparison.OrdinalIgnoreCase), "Responses:Provider must be OpenAI or DeepSeek.")
            .Validate(options => !string.IsNullOrWhiteSpace(options.Model), "Responses:Model is required.")
            .Validate(options => !string.IsNullOrWhiteSpace(options.SummarizerModel), "Responses:SummarizerModel is required.")
            .Validate(options => options.TimeoutSeconds is >= 1 and <= 600, "Responses:TimeoutSeconds must be between 1 and 600.")
            .Validate(options => options.MaxTransientRetries is >= 0 and <= 3, "Responses:MaxTransientRetries must be between 0 and 3.")
            .Validate(options => options.PollingIntervalMs is >= 25 and <= 5_000, "Responses:PollingIntervalMs must be between 25 and 5000.")
            .ValidateOnStart();
        services
            .AddOptions<DeepSeekOptions>()
            .Bind(configuration.GetSection(DeepSeekOptions.SectionName))
            .Validate(options => !string.Equals(
                    configuration[$"{ResponsesOptions.SectionName}:Provider"],
                    "DeepSeek",
                    StringComparison.OrdinalIgnoreCase)
                || !string.IsNullOrWhiteSpace(options.ApiKey), "DeepSeek:ApiKey is required when Responses:Provider is DeepSeek.")
            .Validate(options => !string.Equals(
                    configuration[$"{ResponsesOptions.SectionName}:Provider"],
                    "DeepSeek",
                    StringComparison.OrdinalIgnoreCase)
                || Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out _), "DeepSeek:BaseUrl must be an absolute URI when Responses:Provider is DeepSeek.")
            .ValidateOnStart();
        services.AddHttpClient<IRealtimeClientSecretProvider, OpenAiRealtimeClientSecretProvider>((serviceProvider, client) =>
        {
            var options = serviceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<OpenAiRealtimeOptions>>().Value;
            client.BaseAddress = new Uri(options.BaseUrl, UriKind.Absolute);
            client.Timeout = TimeSpan.FromSeconds(30);
        })
            .AddJarvisHttpResilience(serviceProvider =>
                serviceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<ResilienceOptions>>().Value)
            .AddHttpMessageHandler<Phase9bProviderAdmissionHandler>();
        services.AddSingleton<IRealtimeSafetyIdentifierProvider, ConfiguredRealtimeSafetyIdentifierProvider>();
        services.AddScoped<IRealtimeStore, EfRealtimeStore>();
        services.AddScoped<RealtimeService>();
        var responsesProvider = configuration[$"{ResponsesOptions.SectionName}:Provider"] ?? "OpenAI";
        if (string.Equals(responsesProvider, "DeepSeek", StringComparison.OrdinalIgnoreCase))
        {
            services.AddSingleton<IResponsesClientFactory, DeepSeekResponsesClientFactory>();
            services.AddScoped<IResponsesRuntime, DeepSeekResponsesRuntime>();
        }
        else
        {
            services.AddSingleton<IResponsesClientFactory, OpenAiResponsesClientFactory>();
            services.AddScoped<IResponsesRuntime, OpenAiResponsesRuntime>();
        }
        services.AddScoped<ISummaryProvider, ResponsesSummaryProvider>();
        services.AddOptions<EmailOptions>()
            .Bind(configuration.GetSection(EmailOptions.SectionName))
            .Validate(options => string.IsNullOrWhiteSpace(options.RedirectBaseUrl) || Uri.TryCreate(options.RedirectBaseUrl, UriKind.Absolute, out _), "Email:RedirectBaseUrl must be empty or an absolute URI.")
            .Validate(options => Uri.TryCreate(options.Outlook.GraphBaseUrl, UriKind.Absolute, out _), "Email:Outlook:GraphBaseUrl must be an absolute URI.")
            .Validate(options => Uri.TryCreate(options.Outlook.AuthorizeEndpointBaseUrl, UriKind.Absolute, out _), "Email:Outlook:AuthorizeEndpointBaseUrl must be an absolute URI.")
            .Validate(options => Uri.TryCreate(options.Outlook.TokenEndpointBaseUrl, UriKind.Absolute, out _), "Email:Outlook:TokenEndpointBaseUrl must be an absolute URI.")
            .Validate(options => Uri.TryCreate(options.Gmail.ApiBaseUrl, UriKind.Absolute, out _), "Email:Gmail:ApiBaseUrl must be an absolute URI.")
            .Validate(options => Uri.TryCreate(options.Gmail.CalendarApiBaseUrl, UriKind.Absolute, out _), "Email:Gmail:CalendarApiBaseUrl must be an absolute URI.")
            .Validate(options => Uri.TryCreate(options.Gmail.AuthorizeEndpoint, UriKind.Absolute, out _), "Email:Gmail:AuthorizeEndpoint must be an absolute URI.")
            .Validate(options => Uri.TryCreate(options.Gmail.TokenEndpoint, UriKind.Absolute, out _), "Email:Gmail:TokenEndpoint must be an absolute URI.")
            .ValidateOnStart();
        services.AddHttpClient(OAuthAccessTokenCache.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(15))
            .AddJarvisHttpResilience(serviceProvider =>
                serviceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<ResilienceOptions>>().Value);
        services.AddHttpClient(OutlookGraphEmailClient.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(20))
            .AddJarvisHttpResilience(serviceProvider =>
                serviceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<ResilienceOptions>>().Value);
        services.AddHttpClient(GmailApiEmailClient.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(20))
            .AddJarvisHttpResilience(serviceProvider =>
                serviceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<ResilienceOptions>>().Value);
        services.AddHttpClient(OutlookGraphCalendarClient.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(20))
            .AddJarvisHttpResilience(serviceProvider =>
                serviceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<ResilienceOptions>>().Value);
        services.AddHttpClient(GoogleCalendarClient.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(20))
            .AddJarvisHttpResilience(serviceProvider =>
                serviceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<ResilienceOptions>>().Value);
        services.AddSingleton<OAuthAccessTokenCache>();
        services.AddSingleton<EmailOAuthStateStore>();
        services.AddScoped<IEmailConnectionStore, EfEmailConnectionStore>();
        services.AddScoped<IEmailOAuthService, EmailOAuthService>();
        services.AddScoped<IEmailProviderClient, OutlookGraphEmailClient>();
        services.AddScoped<IEmailProviderClient, GmailApiEmailClient>();
        services.AddScoped<EmailToolService>();
        services.AddScoped<ICalendarProviderClient, OutlookGraphCalendarClient>();
        services.AddScoped<ICalendarProviderClient, GoogleCalendarClient>();
        services.AddScoped<CalendarToolService>();
        services.AddScoped<IExternalActionStore, EfExternalActionStore>();
        services.AddScoped<IExternalActionExecutor, EmailExternalActionExecutor>();
        services.AddScoped<IExternalActionExecutor, CalendarExternalActionExecutor>();
        services.AddScoped<ExternalActionService>();
        services.AddOptions<EmailMonitorOptions>()
            .Bind(configuration.GetSection(EmailMonitorOptions.SectionName))
            .Validate(options => options.PollingIntervalMs is >= 100 and <= 3_600_000, "EmailMonitor:PollingIntervalMs must be between 100 and 3600000.")
            .Validate(options => options.DefaultIntervalMinutes is >= 1 and <= 1440, "EmailMonitor:DefaultIntervalMinutes must be between 1 and 1440.")
            .Validate(options => options.LookbackHours is >= 1 and <= 168, "EmailMonitor:LookbackHours must be between 1 and 168.")
            .Validate(options => options.MaxNotificationsPerCycle is >= 1 and <= 25, "EmailMonitor:MaxNotificationsPerCycle must be between 1 and 25.")
            .ValidateOnStart();
        services.AddSingleton(serviceProvider =>
        {
            var monitorOptions = serviceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<EmailMonitorOptions>>().Value;
            return new EmailMonitorRuntimeOptions(
                monitorOptions.DefaultIntervalMinutes,
                monitorOptions.LookbackHours,
                monitorOptions.MaxNotificationsPerCycle);
        });
        services.AddScoped<IEmailMonitorStore, EfEmailMonitorStore>();
        services.AddScoped<IEmailImportanceClassifier, LlmEmailImportanceClassifier>();
        services.AddScoped<EmailMonitorService>();
        services.AddHostedService<EmailMonitorHostedService>();
        services.AddOptions<ReminderWorkerOptions>()
            .Bind(configuration.GetSection(ReminderWorkerOptions.SectionName))
            .Validate(options => options.PollingIntervalMs is >= 100 and <= 3_600_000, "ReminderWorker:PollingIntervalMs must be between 100 and 3600000.")
            .ValidateOnStart();
        services.AddScoped<IReminderStore, EfReminderStore>();
        services.AddScoped<ReminderService>();
        services.AddHostedService<ReminderHostedService>();
        services.AddOptions<RoutineWorkerOptions>()
            .Bind(configuration.GetSection(RoutineWorkerOptions.SectionName))
            .Validate(options => options.PollingIntervalMs is >= 100 and <= 3_600_000, "RoutineWorker:PollingIntervalMs must be between 100 and 3600000.")
            .ValidateOnStart();
        services.AddScoped<IRoutineStore, EfRoutineStore>();
        services.AddScoped<IRoutinePromptExecutor, AgentPromptRoutineExecutor>();
        services.AddScoped<RoutineService>();
        services.AddHostedService<RoutineHostedService>();
        services.AddSingleton<ITextAgentChatClientFactory, ConfiguredChatClientFactory>();
        services.AddScoped<IAgentToolPlugin, TaskToolsPlugin>();
        services.AddScoped<IAgentToolPlugin, MemoryToolsPlugin>();
        services.AddScoped<IAgentToolPlugin, EmailTriageToolPlugin>();
        services.AddScoped<IAgentToolPlugin, CalendarToolsPlugin>();
        services.AddScoped<IAgentToolPlugin, ActionToolsPlugin>();
        services.AddScoped<IAgentToolPlugin, ReminderToolsPlugin>();
        services.AddScoped<IAgentToolPlugin, RoutineToolsPlugin>();
        services.AddScoped<IAgentToolPlugin, ProjectProfileToolsPlugin>();
        services.AddScoped<IAgentToolPlugin, SkillToolsPlugin>();
        services.AddScoped<IAgentToolPlugin, KnowledgeToolsPlugin>();
        services.AddScoped<ISkillStore, EfSkillStore>();
        services.AddScoped<IUserSecretStore, EfUserSecretStore>();
        services.AddSingleton<ISkillScriptRunner, ProcessSkillScriptRunner>();
        services.AddScoped<SecretVaultService>();
        services.AddScoped<SkillService>();
        services.AddScoped<IExternalActionExecutor, SkillRunExternalActionExecutor>();
        services.AddScoped<IExternalActionExecutor, AdHocScriptExternalActionExecutor>();
        services.AddScoped<IExternalActionExecutor, McpInstallExternalActionExecutor>();

        services.AddOptions<AttachmentsOptions>()
            .Bind(configuration.GetSection(AttachmentsOptions.SectionName))
            .ValidateOnStart();
        services.AddScoped<IAttachmentStore, EfAttachmentStore>();
        services.AddSingleton<IAttachmentBlobStore, FileSystemAttachmentBlobStore>();
        services.AddScoped<AttachmentService>();

        services.AddScoped<IProjectProfileStore, EfProjectProfileStore>();
        services.AddScoped<ProjectProfileService>();
        services.AddScoped<IAgentToolPlugin, McpToolPlugin>();
        services.AddScoped<IAgentToolPlugin, WebToolsPlugin>();

        services.AddHttpClient(McpJsonRpcClient.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(125));
        services.AddSingleton<IMcpToolDiscoveryCache, McpToolDiscoveryCache>();
        services.AddScoped<IMcpServerStore, EfMcpServerStore>();
        services.AddScoped<IMcpClientRuntime, McpJsonRpcClient>();
        services.AddScoped<McpServerService>();

        services.AddOptions<WebSearchOptions>()
            .Bind(configuration.GetSection(WebSearchOptions.SectionName))
            .Validate(options => options.TimeoutSeconds is >= 3 and <= 60, "WebSearch:TimeoutSeconds must be between 3 and 60.")
            .Validate(options => options.MaxFetchBytes is >= 4_096 and <= 4_194_304, "WebSearch:MaxFetchBytes must be between 4096 and 4194304.")
            .Validate(options => options.MaxExtractedChars is >= 500 and <= 100_000, "WebSearch:MaxExtractedChars must be between 500 and 100000.")
            .Validate(options => options.MaxSearchResults is >= 1 and <= 15, "WebSearch:MaxSearchResults must be between 1 and 15.")
            .ValidateOnStart();
        services.AddHttpClient(HttpWebSearchClient.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(30))
            .AddJarvisHttpResilience(serviceProvider =>
                serviceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<ResilienceOptions>>().Value);
        services.AddHttpClient(HttpWebPageFetcher.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(30))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddSingleton<IDnsResolver, SystemDnsResolver>();
        services.AddScoped<IWebSearchClient, HttpWebSearchClient>();
        services.AddScoped<IWebPageFetcher, HttpWebPageFetcher>();
        services.AddScoped<WebToolService>();
        services.AddScoped<ITextAgentRuntime, JarvisAgentHarness>();
        services.AddScoped<AgentTurns>();
        services.AddScoped<IAgentTurns>(sp => sp.GetRequiredService<AgentTurns>());
        services.AddOptions<AgentTurnWorkerOptions>()
            .Bind(configuration.GetSection(AgentTurnWorkerOptions.SectionName))
            .Validate(options => options.PollIntervalMs is >= 10 and <= 60_000, "AgentTurnWorker:PollIntervalMs must be between 10 and 60000.")
            .ValidateOnStart();
        services.AddSingleton<AgentTurnWorker>();
        services.AddHostedService(sp => sp.GetRequiredService<AgentTurnWorker>());
        services.AddScoped<ITextAgentStore, EfTextAgentStore>();
        services.AddScoped<TextAgentService>();
        services.AddOptions<SummaryWorkerOptions>()
            .Bind(configuration.GetSection(SummaryWorkerOptions.SectionName))
            .Validate(options => options.PollingIntervalMs is >= 100 and <= 60_000, "SummaryWorker:PollingIntervalMs must be between 100 and 60000.")
            .Validate(options => options.MinimumMessageCount is >= 1 and <= 500, "SummaryWorker:MinimumMessageCount must be between 1 and 500.")
            .ValidateOnStart();
        services.AddScoped<SummaryWorker>();
        services.AddHostedService<SummaryWorkerHostedService>();
        services.AddOptions<MemoryOptions>()
            .Bind(configuration.GetSection(MemoryOptions.SectionName))
            .ValidateOnStart();
        services.AddScoped<MemoryService>();
        services.AddScoped<EfMemoryStore>();
        services.AddScoped<IMemoryStore>(serviceProvider => serviceProvider.GetRequiredService<EfMemoryStore>());

        services.AddOptions<KnowledgeOptions>()
            .Bind(configuration.GetSection(KnowledgeOptions.SectionName))
            .Validate(options => options.EmbeddingTimeoutSeconds is >= 3 and <= 120, "Knowledge:EmbeddingTimeoutSeconds must be between 3 and 120.")
            .Validate(options => options.SyncWorkerPollingIntervalMs is >= 1_000 and <= 3_600_000, "Knowledge:SyncWorkerPollingIntervalMs must be between 1000 and 3600000.")
            .Validate(options => options.MaxFolderFilesPerSource is >= 1 and <= 10_000, "Knowledge:MaxFolderFilesPerSource must be between 1 and 10000.")
            .ValidateOnStart();
        services.AddSingleton<IKnowledgeEmbeddingGenerator, OpenAiCompatibleEmbeddingGenerator>();
        services.AddSingleton<IKnowledgeFolderReader, FileSystemKnowledgeFolderReader>();
        services.AddScoped<EfKnowledgeStore>();
        services.AddScoped<IKnowledgeStore>(serviceProvider => serviceProvider.GetRequiredService<EfKnowledgeStore>());
        services.AddScoped<KnowledgeService>();
        services.AddHostedService<KnowledgeSyncHostedService>();
        services.AddOptions<OutboxOptions>()
            .Bind(configuration.GetSection(OutboxOptions.SectionName))
            .Validate(options => options.PollingIntervalMs >= 100, "Outbox:PollingIntervalMs must be at least 100ms.")
            .Validate(options => options.BatchSize is >= 1 and <= 100, "Outbox:BatchSize must be between 1 and 100.")
            .Validate(options => options.MaxBackoffMs > 0, "Outbox:MaxBackoffMs must be positive.")
            .Validate(options => options.LeaseDurationMs > 0, "Outbox:LeaseDurationMs must be positive.")
            .ValidateOnStart();
        services.AddSingleton<OutboxDispatcher>();
        services.AddHostedService(provider => provider.GetRequiredService<OutboxDispatcher>());

        return services;
    }
}
