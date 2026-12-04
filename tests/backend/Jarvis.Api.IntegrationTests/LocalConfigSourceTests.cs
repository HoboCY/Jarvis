using Jarvis.Api.Configuration;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Jarvis.Api.IntegrationTests;

public sealed class LocalConfigSourceTests
{
    [Fact]
    public void AddJarvisLocalConfigLoadsRootedJsonAndLetsEnvironmentVariablesOverride()
    {
        var tempDir = Directory.CreateTempSubdirectory("jarvis-local-config-");
        var originalLocalPath = Environment.GetEnvironmentVariable("JARVIS_LOCAL_CONFIG_PATH");
        var originalDataDir = Environment.GetEnvironmentVariable("JARVIS_DATA_DIR");
        var originalTestKey = Environment.GetEnvironmentVariable("DeepSeek__ApiKey");

        try
        {
            var configPath = Path.Combine(tempDir.FullName, "appsettings.local.json");
            File.WriteAllText(configPath, """
            {
              "DeepSeek": {
                "ApiKey": "local-file-deepseek-key"
              },
              "OpenAI": {
                "ApiKey": "local-file-openai-key"
              }
            }
            """);

            Environment.SetEnvironmentVariable("JARVIS_LOCAL_CONFIG_PATH", configPath);
            Environment.SetEnvironmentVariable("JARVIS_DATA_DIR", null);
            Environment.SetEnvironmentVariable("DeepSeek__ApiKey", "env-override-deepseek-key");

            var manager = new ConfigurationManager();
            manager.AddEnvironmentVariables();
            manager.AddJarvisLocalConfig();

            Assert.Equal("local-file-openai-key", manager["OpenAI:ApiKey"]);
            Assert.Equal("env-override-deepseek-key", manager["DeepSeek:ApiKey"]);
        }
        finally
        {
            Environment.SetEnvironmentVariable("JARVIS_LOCAL_CONFIG_PATH", originalLocalPath);
            Environment.SetEnvironmentVariable("JARVIS_DATA_DIR", originalDataDir);
            Environment.SetEnvironmentVariable("DeepSeek__ApiKey", originalTestKey);
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void AddJarvisLocalConfigIgnoresMissingOrRelativePaths()
    {
        var originalLocalPath = Environment.GetEnvironmentVariable("JARVIS_LOCAL_CONFIG_PATH");
        var originalDataDir = Environment.GetEnvironmentVariable("JARVIS_DATA_DIR");

        try
        {
            Environment.SetEnvironmentVariable("JARVIS_LOCAL_CONFIG_PATH", "relative/appsettings.local.json");
            Environment.SetEnvironmentVariable("JARVIS_DATA_DIR", null);

            var manager = new ConfigurationManager();
            manager.AddJarvisLocalConfig();

            var missingRooted = Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.json");
            Environment.SetEnvironmentVariable("JARVIS_LOCAL_CONFIG_PATH", missingRooted);
            manager.AddJarvisLocalConfig();

            Assert.Null(manager["OpenAI:ApiKey"]);
        }
        finally
        {
            Environment.SetEnvironmentVariable("JARVIS_LOCAL_CONFIG_PATH", originalLocalPath);
            Environment.SetEnvironmentVariable("JARVIS_DATA_DIR", originalDataDir);
        }
    }
}
