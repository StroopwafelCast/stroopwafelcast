using System.Security.Cryptography;
using StroopwafelCast.Core.Configuration;
using Microsoft.AspNetCore.DataProtection;

namespace StroopwafelCast.Api.Infrastructure;

/// <summary>Secrets in the database (an Xtream account's password), encrypted with the app's DataProtection keys.</summary>
public sealed class DataProtectionSecrets(IDataProtectionProvider dataProtection) : ISecretProtector
{
    private readonly IDataProtector _protector = dataProtection.CreateProtector("StroopwafelCast.Secrets.v1");

    public string Protect(string secret) => _protector.Protect(secret);

    public string? Unprotect(string protectedSecret)
    {
        try
        {
            return _protector.Unprotect(protectedSecret);
        }
        catch (CryptographicException)
        {
            return null; // made with keys that are gone
        }
    }
}
