namespace StroopwafelCast.Core.Configuration;

/// <summary>
/// Encrypts secrets kept in the database (an Xtream account's password) with the app's DataProtection keys, so a copy
/// of the database alone doesn't give them away. <see cref="Unprotect"/> is null when the keys that made it are gone.
/// </summary>
public interface ISecretProtector
{
    string Protect(string secret);

    string? Unprotect(string protectedSecret);
}
