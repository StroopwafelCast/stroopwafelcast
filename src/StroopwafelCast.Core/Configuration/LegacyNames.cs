namespace StroopwafelCast.Core.Configuration;

/// <summary>
/// The names the app had before 0.9.0 (Marquee in code, NetNietFlix on screen), kept only so an existing install carries
/// its data, settings, passwords and sign-ins over. Everything that reads them is removed in 1.0.0, together with this.
/// </summary>
public static class LegacyNames
{
    public const string ApplicationName = "Marquee";
    public const string ProductName = "NetNietFlix";
    public const string ConfigSection = "Marquee";
    public const string DataDirVariable = "MARQUEE_DATA_DIR";
    public const string DatabaseFile = "marquee.db";
    public const string FilePrefix = "marquee-";
    public const string IgnoreMarker = ".marqueeignore";
    public const string SecretsPurpose = "Marquee.Secrets.v1";
    public const string RadioLinkPurpose = "Marquee.Subsonic.Radio.v1";
    public const string AuthCookie = "marquee.auth";
    public const string StampClaim = "marquee:stamp";
    public const string CsrfHeader = "X-Marquee-Request";
}
