using System.Security.Cryptography;
using System.Text;

namespace StroopwafelCast.Api.Auth;

/// <summary>
/// First-run setup away from the home network (a server of its own on the internet, docs/sign-in-security.md) needs
/// this code: made when the server starts, in memory only, and written to the log while no account exists, so only
/// someone who can read the server's log can make the first administrator from outside. 12 characters (~59 bits).
/// </summary>
public sealed class SetupCode
{
    private const int Length = 12;

    private readonly string _code = string.Concat(Enumerable.Range(0, Length)
        .Select(_ => SignInCodes.Alphabet[RandomNumberGenerator.GetInt32(SignInCodes.Alphabet.Length)]));

    /// <summary>As written to the log: <c>K7MQ-4XRT-2HPW</c>.</summary>
    public string Display => $"{_code[..4]}-{_code[4..8]}-{_code[8..]}";

    /// <summary>Whether <paramref name="typed"/> is the code, typed any way (lower case, without or with other dashes).</summary>
    public bool Matches(string? typed)
    {
        var given = string.Concat((typed ?? "").Where(char.IsLetterOrDigit)).ToUpperInvariant();
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(_code));
    }
}
