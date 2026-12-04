using Microsoft.Extensions.Configuration.EnvironmentVariables;
using Microsoft.Extensions.Configuration.Json;

namespace Jarvis.Api.Configuration;

public static class LocalConfigSource
{
    public static void AddJarvisLocalConfig(this ConfigurationManager configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var explicitPath = configuration["JARVIS_LOCAL_CONFIG_PATH"]
            ?? Environment.GetEnvironmentVariable("JARVIS_LOCAL_CONFIG_PATH");
        var dataDir = configuration["JARVIS_DATA_DIR"]
            ?? Environment.GetEnvironmentVariable("JARVIS_DATA_DIR");

        var candidate = !string.IsNullOrWhiteSpace(explicitPath)
            ? explicitPath.Trim()
            : !string.IsNullOrWhiteSpace(dataDir)
                ? Path.Combine(dataDir.Trim(), "appsettings.local.json")
                : null;

        if (string.IsNullOrWhiteSpace(candidate) || !Path.IsPathFullyQualified(candidate))
        {
            return;
        }

        var source = new JsonConfigurationSource
        {
            Path = candidate,
            Optional = true,
            ReloadOnChange = false
        };
        source.ResolveFileProvider();

        var envIndex = -1;
        for (var i = 0; i < configuration.Sources.Count; i++)
        {
            if (configuration.Sources[i] is EnvironmentVariablesConfigurationSource)
            {
                envIndex = i;
                break;
            }
        }

        if (envIndex >= 0)
        {
            configuration.Sources.Insert(envIndex, source);
        }
        else
        {
            configuration.Sources.Add(source);
        }
    }
}
