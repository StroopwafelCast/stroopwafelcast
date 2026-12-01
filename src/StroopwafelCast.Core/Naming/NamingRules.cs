using StroopwafelCast.Core.Configuration;
using System.Collections.Frozen;
using System.Text.RegularExpressions;

namespace StroopwafelCast.Core.Naming;

public enum ExtraType
{
    Trailer,
    Featurette,
    BehindTheScenes,
    DeletedScene,
    Interview,
    Scene,
    Short,
    Sample,
    Clip,
    Other,
}

/// <summary>
/// File and folder rules shared by the walker and the resolvers. Behaviour follows Jellyfin's naming
/// conventions (Emby.Naming); the code and expressions are our own.
/// </summary>
public static partial class NamingRules
{
    public static readonly FrozenSet<string> VideoExtensions = FrozenSet.Create(StringComparer.OrdinalIgnoreCase,
        ".mkv", ".mp4", ".m4v", ".avi", ".mov", ".wmv", ".ts", ".m2ts", ".mts", ".webm", ".mpg", ".mpeg",
        ".flv", ".ogv", ".3gp", ".iso");

    /// <summary>Audio files of a music library (<see cref="Music.TagReader"/>).</summary>
    public static readonly FrozenSet<string> AudioExtensions = FrozenSet.Create(StringComparer.OrdinalIgnoreCase,
        ".mp3", ".flac", ".m4a", ".m4b", ".aac", ".ogg", ".oga", ".opus", ".wav", ".wma", ".alac", ".aif", ".aiff", ".ape", ".wv");

    public static readonly FrozenSet<string> ImageExtensions = FrozenSet.Create(StringComparer.OrdinalIgnoreCase,
        ".jpg", ".jpeg", ".png", ".webp");

    /// <summary>Folders never walked: NAS/OS junk and metadata stores of other servers.</summary>
    public static readonly FrozenSet<string> SkippedFolders = FrozenSet.Create(StringComparer.OrdinalIgnoreCase,
        "@eaDir", "#recycle", "$RECYCLE.BIN", "System Volume Information", "lost+found", ".actors", "extrafanart",
        "extrathumbs", ".trickplay");

    /// <summary>Folders that hold sidecars, not videos (episode thumbs, subtitles).</summary>
    public static readonly FrozenSet<string> SidecarFolders = FrozenSet.Create(StringComparer.OrdinalIgnoreCase,
        "metadata", "Subs", "Subtitles");

    /// <summary>A folder containing one of these files is ignored with everything below it.</summary>
    public static readonly FrozenSet<string> IgnoreMarkers = FrozenSet.Create(StringComparer.OrdinalIgnoreCase,
        ".ignore", ".stroopwafelcastignore", LegacyNames.IgnoreMarker);

    private static readonly FrozenDictionary<string, ExtraType> ExtrasFolders = new Dictionary<string, ExtraType>(StringComparer.OrdinalIgnoreCase)
    {
        ["extras"] = ExtraType.Other,
        ["extra"] = ExtraType.Other,
        ["other"] = ExtraType.Other,
        ["others"] = ExtraType.Other,
        ["featurettes"] = ExtraType.Featurette,
        ["featurette"] = ExtraType.Featurette,
        ["trailers"] = ExtraType.Trailer,
        ["trailer"] = ExtraType.Trailer,
        ["behind the scenes"] = ExtraType.BehindTheScenes,
        ["deleted scenes"] = ExtraType.DeletedScene,
        ["interviews"] = ExtraType.Interview,
        ["scenes"] = ExtraType.Scene,
        ["shorts"] = ExtraType.Short,
        ["samples"] = ExtraType.Sample,
        ["sample"] = ExtraType.Sample,
        ["clips"] = ExtraType.Clip,
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A video file: a video extension, or a DVD's VIDEO_TS.IFO, which stands for its whole VIDEO_TS folder (the VOBs are
    /// never videos of their own: menus and parts of titles would become versions).
    /// </summary>
    public static bool IsVideo(string fileName) =>
        VideoExtensions.Contains(Path.GetExtension(fileName)) || Path.GetFileName(fileName).Equals("VIDEO_TS.IFO", StringComparison.OrdinalIgnoreCase);

    public static bool IsImage(string fileName) => ImageExtensions.Contains(Path.GetExtension(fileName));

    public static bool IsAudio(string fileName) => AudioExtensions.Contains(Path.GetExtension(fileName));

    public static bool IsNfo(string fileName) => Path.GetExtension(fileName).Equals(".nfo", StringComparison.OrdinalIgnoreCase);

    public static bool IsHidden(string name) => name.StartsWith('.');

    /// <summary>The extra type a folder name stands for, or null when it isn't an extras folder.</summary>
    public static ExtraType? ExtrasFolderType(string folderName) =>
        ExtrasFolders.TryGetValue(folderName.Trim(), out var type) ? type : null;

    /// <summary>Extras marked by a file name suffix ("Movie-trailer.mkv") or a bare name ("trailer.mkv").</summary>
    public static ExtraType? ExtraSuffixType(string fileNameWithoutExtension)
    {
        var name = fileNameWithoutExtension.Trim();
        if (name.Equals("trailer", StringComparison.OrdinalIgnoreCase)) return ExtraType.Trailer;
        if (name.Equals("sample", StringComparison.OrdinalIgnoreCase)) return ExtraType.Sample;

        var m = ExtraSuffixRegex().Match(name);
        if (!m.Success) return null;
        return m.Groups["kind"].Value.ToLowerInvariant() switch
        {
            "trailer" => ExtraType.Trailer,
            "sample" => ExtraType.Sample,
            "featurette" => ExtraType.Featurette,
            "behindthescenes" => ExtraType.BehindTheScenes,
            "deleted" or "deletedscene" => ExtraType.DeletedScene,
            "interview" => ExtraType.Interview,
            "scene" => ExtraType.Scene,
            "short" => ExtraType.Short,
            "clip" => ExtraType.Clip,
            _ => ExtraType.Other,
        };
    }

    // "-trailer", ".trailer", "_trailer" or " - trailer" at the end of the name. No bare space: "Movie Trailer Park" is a title.
    [GeneratedRegex(@"(?:[-._]| - )(?<kind>trailer|sample|featurette|behindthescenes|deletedscene|deleted|interview|scene|short|clip|other|extra)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExtraSuffixRegex();
}
