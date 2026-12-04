namespace StroopwafelCast.Api.Auth;

/// <summary>
/// Sign-ins in the log, under one category (<c>StroopwafelCast.SignIn</c>) with lines that stay the same, so fail2ban
/// or CrowdSec can match them: <c>Sign-in failed for {Username} from {Address} (outside)</c> (docs/sign-in-security.md).
/// </summary>
public static class SignInLog
{
    public const string Category = "StroopwafelCast.SignIn";

    public static ILogger Of(ILoggerFactory factory) => factory.CreateLogger(Category);

    /// <summary>A typed username as logged and listed: no control characters (no forged log lines), at most 64.</summary>
    public static string Name(string? typed)
    {
        var name = string.Concat((typed ?? "").Trim().Select(c => char.IsControl(c) ? '?' : c));
        return name.Length > 64 ? name[..64] + "…" : name;
    }

    public static string Where(bool atHome, bool paused = false) => atHome ? "home" : paused ? "outside, paused" : "outside";
}
