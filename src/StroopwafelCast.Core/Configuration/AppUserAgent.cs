using StroopwafelCast.Core.Import;

namespace StroopwafelCast.Core.Configuration;

/// <summary>
/// The one User-Agent of every request the server sends out: the app, its version and the app's contact (MusicBrainz and
/// Wikimedia ask for all three). <c>Program</c> makes it the default of every HttpClient; ffmpeg gets it as an option.
/// </summary>
public static class AppUserAgent
{
    /// <summary>The app's contact, not a user's: every install sends it.</summary>
    public const string Contact = "https://stroopwafelcast.org";

    public static readonly string Value = $"{ImportClient.Product}/{ImportClient.Version} ( {Contact} )";

    /// <summary>The User-Agent set on a playlist, channel or station (some providers take certain players only), else ours.</summary>
    public static string Or(string? own) => string.IsNullOrWhiteSpace(own) ? Value : own;
}
