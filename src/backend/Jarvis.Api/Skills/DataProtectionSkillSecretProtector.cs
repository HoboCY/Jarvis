using System.Security.Cryptography;
using Jarvis.Application.Skills;
using Microsoft.AspNetCore.DataProtection;

namespace Jarvis.Api.Skills;

public sealed partial class DataProtectionSkillSecretProtector(
    IDataProtectionProvider provider,
    ILogger<DataProtectionSkillSecretProtector>? logger = null) : ISkillSecretProtector
{
    private readonly IDataProtector protector = provider.CreateProtector("Jarvis.UserSecrets.v1");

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
        EventId = 3702,
        Level = LogLevel.Warning,
        Message = "Failed to unprotect stored user secret ({ExceptionType}).")]
    private static partial void LogSecretUnprotectFailed(ILogger logger, string exceptionType);
}
