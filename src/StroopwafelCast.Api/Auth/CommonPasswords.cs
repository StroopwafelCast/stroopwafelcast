using System.IO.Compression;
using System.Reflection;
using System.Text;

namespace StroopwafelCast.Api.Auth;

/// <summary>
/// Passwords too common to set (docs/sign-in-security.md): the first ones bots try. SecLists' 100,000 most used
/// passwords (from the NCSC's list of Have I Been Pwned's), those of 12 characters and more (shorter ones are refused
/// anyway), in lower case, gzipped into the assembly. Read through each time a password is set, which is rare, so it
/// takes no memory the rest of the time.
/// </summary>
public static class CommonPasswords
{
    public const string ResourceName = "CommonPasswords.txt.gz";

    /// <summary>Whether <paramref name="password"/> is on the list, ignoring case.</summary>
    public static bool Contains(string password)
    {
        var wanted = password.ToLowerInvariant();
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName)
                           ?? throw new InvalidOperationException("The common passwords aren't in the assembly.");
        using var reader = new StreamReader(new GZipStream(stream, CompressionMode.Decompress), Encoding.UTF8);
        while (reader.ReadLine() is { } line)
            if (line == wanted)
                return true;
        return false;
    }
}
