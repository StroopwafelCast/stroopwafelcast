using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace StroopwafelCast.Core.Playback;

public enum SidecarFormat
{
    Srt,
    MicroDvd,
    Ass,
    Vtt,
    /// <summary>Picture subtitles (VobSub .idx/.sub, PGS .sup): listed, but they need transcoding.</summary>
    Image,
}

/// <summary>A subtitle file that goes with a video. <paramref name="RelativePath"/> is relative to the video's folder.</summary>
public sealed record Sidecar(string Key, string RelativePath, SidecarFormat Format, Language? Language, string Label, bool Forced, bool Sdh);

/// <summary>
/// Finds the subtitle files that belong to a video, the way they're named on the NAS: next to the video with its name
/// ("Iron Man (2008).srt", "My Cousin Vinny (1992) English.srt"), language-only names ("English.eng.srt",
/// "English [Forced].eng.srt"), or in Subs/ folders ("Subs/Dut.srt", "Subs/European Spanish.spa.srt",
/// "Subs/&lt;episode&gt;/2_English.srt"). When the folder has one video (extras don't count) every subtitle file in it is
/// that video's; otherwise a file must start with the video's name.
/// </summary>
public static partial class SidecarMatcher
{
    private static readonly string[] SubFolders = ["subs", "subtitles"];
    private static readonly HashSet<string> SdhWords = new(StringComparer.OrdinalIgnoreCase) { "sdh", "hi", "cc" };

    public static bool IsSubtitle(string fileName) =>
        Path.GetExtension(fileName).ToLowerInvariant() is ".srt" or ".sub" or ".ass" or ".ssa" or ".vtt" or ".sup";

    /// <param name="videoFile">The video's file name.</param>
    /// <param name="folderFiles">File names in the video's folder.</param>
    /// <param name="subFolderFiles">Files in its Subs/Subtitles folders (and their subfolders), relative to the video's folder ("Subs/Dut.srt").</param>
    /// <param name="videosInFolder">Main videos in the folder (extras don't count).</param>
    /// <param name="readHead">Reads the first bytes of a file (relative path), to tell MicroDVD from VobSub .sub.</param>
    public static IReadOnlyList<Sidecar> Match(
        string videoFile, IReadOnlyCollection<string> folderFiles, IReadOnlyCollection<string> subFolderFiles, int videosInFolder,
        Func<string, string?>? readHead = null)
    {
        var videoBase = Path.GetFileNameWithoutExtension(videoFile);
        var alone = videosInFolder <= 1;
        var idx = folderFiles.Concat(subFolderFiles)
            .Where(f => f.EndsWith(".idx", StringComparison.OrdinalIgnoreCase))
            .Select(f => f[..^4])
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var candidates = new List<(string Path, string Remainder)>();
        foreach (var file in folderFiles.Where(IsSubtitle))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (StartsWithVideo(name, videoBase)) candidates.Add((file, name[videoBase.Length..]));
            else if (alone) candidates.Add((file, name));
        }
        foreach (var file in subFolderFiles.Where(IsSubtitle))
        {
            var parts = file.Split('/');
            if (parts.Length < 2 || !SubFolders.Contains(parts[0], StringComparer.OrdinalIgnoreCase)) continue;
            var name = Path.GetFileNameWithoutExtension(parts[^1]);
            // Subs/<episode name>/2_English.srt (a common release layout): the folder names the video.
            var folder = parts.Length > 2 ? parts[^2] : null;
            if (folder is not null && string.Equals(folder, videoBase, StringComparison.OrdinalIgnoreCase)) candidates.Add((file, name));
            else if (StartsWithVideo(name, videoBase)) candidates.Add((file, name[videoBase.Length..]));
            else if (alone && folder is null) candidates.Add((file, name));
        }

        var result = new List<Sidecar>();
        foreach (var (path, remainder) in candidates.OrderBy(c => c.Path.Count(ch => ch == '/')).ThenBy(c => c.Path, StringComparer.OrdinalIgnoreCase))
        {
            var format = FormatOf(path, idx, readHead);
            var (language, label, forced, sdh) = Describe(remainder);
            result.Add(new Sidecar(KeyOf(path), path, format, language, label, forced, sdh));
        }

        // Two "English" files (e.g. an .srt and a .sub of the same film) stay apart in the menu.
        foreach (var group in result.GroupBy(s => s.Label, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            var n = 1;
            foreach (var sidecar in group.Skip(1))
                result[result.IndexOf(sidecar)] = sidecar with { Label = $"{sidecar.Label} ({++n})" };
        }
        return result;
    }

    /// <summary>"x" + a short hash of the path: stable while the file stays where it is.</summary>
    public static string KeyOf(string relativePath) =>
        "x" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(relativePath.ToLowerInvariant())))[..10];

    /// <summary>The name starts with the video's name and then a separator (or ends): "Pilot.en" yes, "Pilot2" no.</summary>
    private static bool StartsWithVideo(string name, string videoBase) =>
        name.StartsWith(videoBase, StringComparison.OrdinalIgnoreCase)
        && (name.Length == videoBase.Length || name[videoBase.Length] is '.' or ' ' or '_' or '-' or '[' or '(');

    private static SidecarFormat FormatOf(string path, HashSet<string> idx, Func<string, string?>? readHead)
    {
        switch (Path.GetExtension(path).ToLowerInvariant())
        {
            case ".srt": return SidecarFormat.Srt;
            case ".ass" or ".ssa": return SidecarFormat.Ass;
            case ".vtt": return SidecarFormat.Vtt;
            case ".sup": return SidecarFormat.Image;
            default: // .sub: VobSub when it has an .idx (or is binary), else MicroDVD text ("{1}{1}23.976")
                if (idx.Contains(path[..^4])) return SidecarFormat.Image;
                var head = readHead?.Invoke(path);
                return head is null || head.TrimStart('﻿', ' ', '\r', '\n').StartsWith('{') ? SidecarFormat.MicroDvd : SidecarFormat.Image;
        }
    }

    /// <summary>
    /// Language, label and flags from what's left of the name: " English", ".eng", "English [Forced].eng", "SDH.eng",
    /// "European Spanish.spa", "2_English", "Deutsch.ger". Codes are read from the end; two-letter codes only when
    /// dot-separated (".en."), so words like "is" or "no" in a title don't count.
    /// </summary>
    internal static (Language? Language, string Label, bool Forced, bool Sdh) Describe(string rest)
    {
        var tokens = TokenRegex().Matches(rest).Select(m => m.Value).ToList();
        var forced = tokens.Any(t => t.Equals("forced", StringComparison.OrdinalIgnoreCase));
        var sdh = tokens.Any(SdhWords.Contains);
        var dotTokens = rest.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // A code only counts at the end (before flags and numbers): "Ice Age.srt" isn't Icelandic, "Movie.ice.srt" is.
        Language? language = null;
        var codeToken = -1;
        var last = tokens.FindLastIndex(t => !IsFlag(t) && !t.All(char.IsDigit));
        if (last >= 0 && (tokens[last].Length == 3 || (tokens[last].Length == 2 && dotTokens.Contains(tokens[last]))))
        {
            language = Languages.FromCode(tokens[last]);
            if (language is not null) codeToken = last;
        }

        // The words before the code ("European Spanish", "Portuguese Brazilian") describe the track.
        var words = tokens.Where((t, i) => i != codeToken && !IsFlag(t) && !t.All(char.IsDigit)).ToList();
        Language? named = null;
        foreach (var w in words)
            named ??= Languages.FromName(w);
        if (words.Count >= 2) named ??= Languages.FromName(string.Join(' ', words));
        language ??= named;

        string label;
        if (language is null) label = "Subtitles";
        else if (named is not null && words.Count > 1 && words.Count <= 3 && codeToken >= 0)
            label = string.Join(' ', words); // "European Spanish", "Latin America Spanish"
        else label = language.Name;
        if (sdh) label += " (SDH)";
        if (forced) label += " (Forced)";
        return (language, label, forced, sdh);
    }

    private static bool IsFlag(string token) => SdhWords.Contains(token) || token.Equals("forced", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex TokenRegex();
}
