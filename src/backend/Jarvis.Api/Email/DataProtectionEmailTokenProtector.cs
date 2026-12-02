using Jarvis.Application.Email;
using Microsoft.AspNetCore.DataProtection;

namespace Jarvis.Api.Email;

public sealed class DataProtectionEmailTokenProtector(
    IDataProtectionProvider provider) : IEmailTokenProtector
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
        return protector.Unprotect(ciphertext);
    }
}
