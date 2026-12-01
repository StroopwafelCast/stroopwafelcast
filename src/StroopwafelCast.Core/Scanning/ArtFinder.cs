using System.Globalization;
using System.Text.RegularExpressions;

namespace StroopwafelCast.Core.Scanning;

public enum ArtKind
{
    Primary,
    Backdrop,
    Thumb,
    Logo,
    Banner,
}

public sealed record FoundArt(ArtKind Kind, FsFile File, int Order);

/// <summary>Local artwork next to the media, using the Kodi/Jellyfin file names (and a few Dutch ones).</summary>
public static partial class ArtFinder
{
    /// <summary>Art for a movie or series folder. <paramref name="videoBase"/> enables "&lt;movie&gt;-poster.jpg".</summary>
    public static List<FoundArt> ForItemFolder(FsDir dir, string? videoBase = null)
    {
        var found = new List<FoundArt>();
        foreach (var file in dir.Files.Where(f => f.IsImage))
        {
            var name = file.BaseName.ToLowerInvariant();
            if (videoBase is not null && name.StartsWith(videoBase.ToLowerInvariant() + "-", StringComparison.Ordinal))
                name = name[(videoBase.Length + 1)..];
            if (Classify(name) is { } art)
                found.Add(new FoundArt(art.Kind, file, art.Order));
        }
        return Sorted(found);
    }

    /// <summary>Art inside a season folder ("folder.jpg", "poster.jpg").</summary>
    public static List<FoundArt> ForSeasonFolder(FsDir dir) => ForItemFolder(dir);

    /// <summary>Season art kept in the series folder: "season01-poster.jpg", "season-specials-poster.jpg".</summary>
    public static Dictionary<int, List<FoundArt>> SeasonArtInSeriesFolder(FsDir seriesDir)
    {
        var result = new Dictionary<int, List<FoundArt>>();
        foreach (var file in seriesDir.Files.Where(f => f.IsImage))
        {
            var m = SeasonArtRegex().Match(file.BaseName);
            if (!m.Success) continue;
            var season = m.Groups["n"].Success ? int.Parse(m.Groups["n"].ValueSpan, CultureInfo.InvariantCulture) : 0;
            if (Classify(m.Groups["kind"].Value.ToLowerInvariant()) is not { } art) continue;
            if (!result.TryGetValue(season, out var list)) result[season] = list = [];
            list.Add(new FoundArt(art.Kind, file, art.Order));
        }
        return result;
    }

    /// <summary>Episode still: "metadata/&lt;episode&gt;.jpg" (Jellyfin), "&lt;episode&gt;-thumb.jpg" (Kodi) or "&lt;episode&gt;.jpg".</summary>
    public static List<FoundArt> ForEpisode(FsDir dir, FsFile video)
    {
        var baseName = video.BaseName;
        var candidates = new List<FsFile?>();
        if (dir.FindDir("metadata") is { } metadata)
            candidates.AddRange(metadata.Files.Where(f => f.IsImage && f.BaseName.Equals(baseName, StringComparison.OrdinalIgnoreCase)));
        candidates.AddRange(dir.Files.Where(f => f.IsImage &&
            (f.BaseName.Equals(baseName + "-thumb", StringComparison.OrdinalIgnoreCase) ||
             f.BaseName.Equals(baseName, StringComparison.OrdinalIgnoreCase))));
        return candidates.OfType<FsFile>().Take(1).Select(f => new FoundArt(ArtKind.Primary, f, 0)).ToList();
    }

    private static List<FoundArt> Sorted(List<FoundArt> found) =>
        found.OrderBy(a => a.Kind).ThenBy(a => a.Order).ThenBy(a => a.File.Name, StringComparer.OrdinalIgnoreCase).ToList();

    private static (ArtKind Kind, int Order)? Classify(string name)
    {
        switch (name)
        {
            case "folder" or "poster" or "cover" or "default" or "voorkant": return (ArtKind.Primary, name == "folder" ? 0 : 1);
            case "backdrop" or "fanart" or "background" or "achtergrond": return (ArtKind.Backdrop, 0);
            case "landscape" or "thumb": return (ArtKind.Thumb, name == "landscape" ? 0 : 1);
            case "logo" or "clearlogo": return (ArtKind.Logo, 0);
            case "banner": return (ArtKind.Banner, 0);
        }
        var m = NumberedBackdropRegex().Match(name);
        if (m.Success)
            return (ArtKind.Backdrop, int.Parse(m.Groups["n"].ValueSpan, CultureInfo.InvariantCulture) + 1);
        return null;
    }

    [GeneratedRegex(@"^(?:backdrop|fanart)-?(?<n>\d{1,3})$")]
    private static partial Regex NumberedBackdropRegex();

    [GeneratedRegex(@"^season(?:(?<n>\d{1,3})|-specials)-(?<kind>poster|fanart|banner|landscape|thumb)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SeasonArtRegex();
}
