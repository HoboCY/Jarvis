using System.Security.Cryptography;
using Jarvis.Application.Email;
using Microsoft.AspNetCore.DataProtection;

namespace Jarvis.Api.Email;

public sealed partial class DataProtectionEmailTokenProtector(
    IDataProtectionProvider provider,
    ILogger<DataProtectionEmailTokenProtector>? logger = null) : IEmailTokenProtector
{
    private readonly IDataProtector protector = provider.CreateProtector("Jarvis.EmailConnections.RefreshToken.v1");

    public string Protect(string plaintext)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(plaintext);
        return protector.Protect(plaintext);
    }

    public string Unprotect(string ciphertext)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ciphertext);
        try
        {
            return protector.Unprotect(ciphertext);
        }
        catch (CryptographicException ex)
        {
            if (logger?.IsEnabled(LogLevel.Warning) == true)
            {
                LogTokenUnprotectFailed(logger, ex.GetType().Name);
            }

            throw;
        }
    }

    public bool TryUnprotect(string ciphertext, out string plaintext)
    {
        if (string.IsNullOrWhiteSpace(ciphertext))
        {
            plaintext = string.Empty;
            return false;
        }

        try
        {
            plaintext = protector.Unprotect(ciphertext);
            return !string.IsNullOrWhiteSpace(plaintext);
        }
        catch (CryptographicException)
        {
            plaintext = string.Empty;
            return false;
        }
    }

    [LoggerMessage(
        EventId = 3601,
        Level = LogLevel.Warning,
        Message = "Failed to unprotect stored email OAuth refresh token ({ExceptionType}). Re-authentication is required.")]
    private static partial void LogTokenUnprotectFailed(ILogger logger, string exceptionType);
}
