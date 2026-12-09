using System.Data.Common;
using Jarvis.Application.Email;
using Jarvis.Application.Knowledge;
using Jarvis.Application.Outbox;
using Jarvis.Infrastructure.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Jarvis.Application.Realtime;
using Jarvis.Application.Tasks;
using Jarvis.Application.Responses;
using Jarvis.Infrastructure.Agent;

namespace Jarvis.Api.IntegrationTests;

public sealed class TestApplicationFactory : WebApplicationFactory<Program>
{
    private static readonly object TemplateLock = new();
    private static readonly TestingSqlitePragmaInterceptor PragmaInterceptor = new();
    private static string? _templateDatabasePath;

    private readonly bool _deleteDatabaseOnDispose;
    private readonly IOutboxPublisher? _outboxPublisher;
    private readonly TimeProvider? _timeProvider;
    private readonly IRealtimeClientSecretProvider? _realtimeProvider;
    private readonly IFakeDelayAdapter? _fakeDelayAdapter;
    private readonly string? _workerDeviceId;
    private readonly IResponsesRuntime? _responsesRuntime;
    private readonly ISummaryProvider? _summaryProvider;
    private readonly ITextAgentChatClientFactory? _textAgentChatClientFactory;
    private readonly IReadOnlyList<IEmailProviderClient>? _emailProviders;
    private readonly IKnowledgeEmbeddingGenerator? _knowledgeEmbeddingGenerator;

    public TestApplicationFactory()
        : this(null, true, null)
    {
    }

    internal TestApplicationFactory(
        string? databasePath,
        bool deleteDatabaseOnDispose,
        IOutboxPublisher? outboxPublisher,
        TimeProvider? timeProvider = null,
        DbCommandInterceptor? dbCommandInterceptor = null,
        IRealtimeClientSecretProvider? realtimeProvider = null,
        IFakeDelayAdapter? fakeDelayAdapter = null,
        string? workerDeviceId = null,
        IResponsesRuntime? responsesRuntime = null,
        ISummaryProvider? summaryProvider = null,
        ITextAgentChatClientFactory? textAgentChatClientFactory = null,
        IReadOnlyList<IEmailProviderClient>? emailProviders = null,
        IKnowledgeEmbeddingGenerator? knowledgeEmbeddingGenerator = null)
    {
        DatabasePath = databasePath ?? Path.Combine(
            Path.GetTempPath(),
            $"jarvis-api-tests-{Guid.NewGuid():N}.db");
        if (!File.Exists(DatabasePath))
        {
            File.Copy(EnsureMigratedTemplateDatabase(), DatabasePath, overwrite: false);
        }
        _deleteDatabaseOnDispose = deleteDatabaseOnDispose;
        _outboxPublisher = outboxPublisher;
        _timeProvider = timeProvider;
        DbCommandInterceptor = dbCommandInterceptor;
        _realtimeProvider = realtimeProvider;
        _fakeDelayAdapter = fakeDelayAdapter;
        _workerDeviceId = workerDeviceId;
        _responsesRuntime = responsesRuntime;
        _summaryProvider = summaryProvider;
        _textAgentChatClientFactory = textAgentChatClientFactory;
        _emailProviders = emailProviders;
        _knowledgeEmbeddingGenerator = knowledgeEmbeddingGenerator;
    }

    public string DatabasePath { get; }

    internal DbCommandInterceptor? DbCommandInterceptor { get; }

    public string Token { get; } = new('t', 64);

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        var settings = new Dictionary<string, string?>
        {
            ["Authentication:BearerToken"] = Token,
            ["ConnectionStrings:Jarvis"] = $"Data Source={DatabasePath}",
            ["Outbox:Enabled"] = "false",
            ["FakeWorker:Enabled"] = "false",
            ["ResponsesWorker:Enabled"] = "false",
            ["SummaryWorker:Enabled"] = "false",
            ["EmailMonitor:Enabled"] = "false",
            ["ReminderWorker:Enabled"] = "false",
            ["SummaryWorker:MinimumMessageCount"] = "1",
            ["FakeWorker:DelayMs"] = "0",
            ["FakeWorker:LeaseRenewalIntervalMs"] = "10",
            ["OpenAI:ApiKey"] = "test-openai-key",
            ["OpenAI:BaseUrl"] = "https://api.openai.com/",
            ["OpenAI:RealtimeModel"] = "gpt-4o-realtime-preview",
            ["OpenAI:RealtimeVoice"] = "alloy",
            ["OpenAI:AllowedVoices:0"] = "alloy",
            ["OpenAI:SafetyIdentifierSalt"] = "test-safety-salt",
            ["OpenAI:ClientSecretLifetimeSeconds"] = "600",
            ["WakeWord:Enabled"] = "true",
            ["WakeWord:Keyword"] = "贾维斯",
            ["Responses:Provider"] = "OpenAI",
            ["Responses:Model"] = "gpt-4.1-mini",
            ["Responses:SummarizerModel"] = "gpt-4.1-mini",
            ["Responses:TimeoutSeconds"] = "60",
            ["Responses:MaxTransientRetries"] = "2",
            ["Responses:PollingIntervalMs"] = "25",
            ["AgentTurnWorker:PollIntervalMs"] = "25",
            ["Logging:LogLevel:Default"] = "Warning",
            ["Logging:LogLevel:Microsoft"] = "Warning",
            ["Logging:LogLevel:Microsoft.EntityFrameworkCore"] = "Warning",
            ["DeepSeek:ApiKey"] = "test-deepseek-key",
            ["DeepSeek:BaseUrl"] = "https://api.deepseek.com/",
            ["Knowledge:SyncWorkerEnabled"] = "false",
            ["Knowledge:EmbeddingProvider"] = "None",
            ["Diagnostics:AllowTestServerLoopback"] = "true"
        };
        if (_workerDeviceId is not null)
        {
            settings["FakeWorker:WorkerDeviceId"] = _workerDeviceId;
        }

        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(settings));
        builder.ConfigureTestServices(services =>
            services.AddSingleton<DbConnectionInterceptor>(PragmaInterceptor));
        if (_outboxPublisher is not null)
        {
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IOutboxPublisher>();
                services.AddSingleton(_outboxPublisher);
            });
        }
        if (_timeProvider is not null)
        {
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton(_timeProvider);
            });
        }
        if (DbCommandInterceptor is not null)
        {
            builder.ConfigureTestServices(services => services.AddSingleton(DbCommandInterceptor));
        }
        if (_realtimeProvider is not null)
        {
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IRealtimeClientSecretProvider>();
                services.AddSingleton(_realtimeProvider);
            });
        }
        if (_fakeDelayAdapter is not null)
        {
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IFakeDelayAdapter>();
                services.AddSingleton(_fakeDelayAdapter);
            });
        }
        if (_responsesRuntime is not null)
        {
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IResponsesRuntime>();
                services.AddSingleton(_responsesRuntime);
            });
        }
        if (_summaryProvider is not null)
        {
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ISummaryProvider>();
                services.AddSingleton(_summaryProvider);
            });
        }
        if (_textAgentChatClientFactory is not null)
        {
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ITextAgentChatClientFactory>();
                services.AddSingleton(_textAgentChatClientFactory);
            });
        }
        if (_emailProviders is not null)
        {
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IEmailProviderClient>();
                foreach (var provider in _emailProviders)
                {
                    services.AddSingleton(provider);
                }
            });
        }
        if (_knowledgeEmbeddingGenerator is not null)
        {
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IKnowledgeEmbeddingGenerator>();
                services.AddSingleton(_knowledgeEmbeddingGenerator);
            });
        }
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            ReleaseDatabase(DatabasePath);
            if (_deleteDatabaseOnDispose)
            {
                DeleteDatabaseFiles();
            }
        }
    }

    private static string EnsureMigratedTemplateDatabase()
    {
        lock (TemplateLock)
        {
            if (_templateDatabasePath is not null && File.Exists(_templateDatabasePath))
            {
                return _templateDatabasePath;
            }

            var templatePath = Path.Combine(
                Path.GetTempPath(),
                $"jarvis-schema-template-{Guid.NewGuid():N}.db");
            var options = new DbContextOptionsBuilder<JarvisDbContext>()
                .UseSqlite(
                    $"Data Source={templatePath};Pooling=False",
                    sqlite => sqlite.MigrationsAssembly(typeof(JarvisDbContext).Assembly.FullName))
                .Options;

            using (var db = new JarvisDbContext(options))
            {
                db.Database.OpenConnection();
                try
                {
                    db.Database.ExecuteSqlRaw("PRAGMA journal_mode = WAL; PRAGMA synchronous = OFF;");
                    db.Database.Migrate();
                    db.Database.ExecuteSqlRaw("PRAGMA wal_checkpoint(TRUNCATE);");
                }
                finally
                {
                    db.Database.CloseConnection();
                }
            }

            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            {
                try
                {
                    if (File.Exists(templatePath))
                    {
                        File.Delete(templatePath);
                    }
                }
                catch
                {
                }
            };

            _templateDatabasePath = templatePath;
            return templatePath;
        }
    }

    private sealed class TestingSqlitePragmaInterceptor : DbConnectionInterceptor
    {
        public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
        {
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA synchronous = OFF; PRAGMA temp_store = MEMORY;";
            command.ExecuteNonQuery();
        }

        public override async Task ConnectionOpenedAsync(
            DbConnection connection,
            ConnectionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA synchronous = OFF; PRAGMA temp_store = MEMORY;";
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    // Windows keeps pooled connections' file handles open, so the database cannot be deleted until its pool is cleared.
    // Only this database's pool: clearing every pool disposes connections of tests running in parallel.
    internal static void ReleaseDatabase(string databasePath)
    {
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={databasePath}");
        Microsoft.Data.Sqlite.SqliteConnection.ClearPool(connection);
    }

    private void DeleteDatabaseFiles()
    {
        foreach (var path in new[] { DatabasePath, $"{DatabasePath}-wal", $"{DatabasePath}-shm" })
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }
}
