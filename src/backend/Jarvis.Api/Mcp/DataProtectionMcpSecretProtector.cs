using System.Security.Cryptography;
using Jarvis.Application.Mcp;
using Microsoft.AspNetCore.DataProtection;

namespace Jarvis.Api.Mcp;

public sealed partial class DataProtectionMcpSecretProtector(
    IDataProtectionProvider provider,
    ILogger<DataProtectionMcpSecretProtector>? logger = null) : IMcpSecretProtector
{
    private readonly IDataProtector protector = provider.CreateProtector("Jarvis.McpServers.Secrets.v1");

    public string Protect(string plaintext)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(plaintext);
        return protector.Protect(plaintext);
    }

    public string? Unprotect(string? protectedText)
    {
        if (string.IsNullOrWhiteSpace(protectedText))
        {
            return null;
        }

        try
        {
            return protector.Unprotect(protectedText);
        }
        catch (CryptographicException ex)
        {
            if (logger?.IsEnabled(LogLevel.Warning) == true)
            {
                LogSecretUnprotectFailed(logger, ex.GetType().Name);
            }

            return null;
        }
    }

    [LoggerMessage(
        EventId = 3701,
        Level = LogLevel.Warning,
        Message = "Failed to unprotect stored MCP server secrets ({ExceptionType}).")]
    private static partial void LogSecretUnprotectFailed(ILogger logger, string exceptionType);
}
