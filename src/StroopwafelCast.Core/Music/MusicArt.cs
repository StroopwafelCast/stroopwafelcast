using System.Text.RegularExpressions;

namespace StroopwafelCast.Core.Music;

/// <summary>Which images in a music folder are an album's cover or an artist's picture, best first (null: neither).</summary>
public static partial class MusicArt
{
    /// <summary>An album folder's cover: cover, folder, front, Windows Media Player's AlbumArt_{…}_Large, then poster.</summary>
    public static int? CoverRank(string baseName)
    {
        var name = baseName.ToLowerInvariant();
        return name switch
        {
            "cover" => 0,
            "folder" => 1,
            "front" or "albumart" => 2,
            "poster" or "default" or "voorkant" => 4,
            _ when AlbumArtLargeRegex().IsMatch(name) => 3,
            _ => null,
        };
    }

    /// <summary>An artist folder's picture (never "cover": in an artist's folder that's a single's).</summary>
    public static int? ArtistRank(string baseName) => baseName.ToLowerInvariant() switch
    {
        "artist" => 0,
        "folder" => 1,
        "poster" or "photo" => 2,
        _ => null,
    };

    [GeneratedRegex(@"^albumart_\{[0-9a-f-]+\}_large$")]
    private static partial Regex AlbumArtLargeRegex();
}
