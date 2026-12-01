using System.Text;

namespace StroopwafelCast.Core.Music;

/// <summary>
/// The .m3u/.m3u8 files in a music folder: read-only playlists everyone sees. An entry is a path relative to the
/// playlist (`../Various Artists/…`), or an absolute path from wherever it was made (another computer, another mount),
/// matched by the longest end of it that names exactly one song here. Case doesn't matter; `\` is `/`.
/// </summary>
public static class FolderPlaylists
{
    public static bool IsPlaylist(string fileName) =>
        Path.GetExtension(fileName).ToLowerInvariant() is ".m3u" or ".m3u8";

    /// <summary>The entries of a playlist file, as written (comments, #EXTINF lines and blank lines left out).</summary>
    public static List<string> Read(string path)
    {
        var bytes = File.ReadAllBytes(path);
        string text;
        try
        {
            text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            text = Encoding.Latin1.GetString(bytes); // an old .m3u in the system's code page
        }
        return Parse(text);
    }

    public static List<string> Parse(string text) =>
        text.TrimStart('﻿').Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .Select(l => l.StartsWith("file://", StringComparison.OrdinalIgnoreCase) ? Uri.UnescapeDataString(l[7..]) : l)
            .ToList();

    /// <summary>
    /// The library path (relative to its folder, as stored) an entry names, or null. <paramref name="known"/> maps every
    /// song's lower-cased relative path to the path itself.
    /// </summary>
    public static string? Resolve(string playlistPath, string entry, IReadOnlyDictionary<string, string> known)
    {
        var path = entry.Replace('\\', '/');
        if (path.Contains("://", StringComparison.Ordinal)) return null; // a stream, not a file
        var absolute = path.StartsWith('/') || (path.Length > 2 && path[1] == ':' && path[2] == '/');
        if (!absolute)
        {
            var dir = playlistPath.Contains('/') ? playlistPath[..playlistPath.LastIndexOf('/')] : "";
            if (Normalize(dir.Length == 0 ? path : $"{dir}/{path}") is { } relative && known.TryGetValue(relative.ToLowerInvariant(), out var hit))
                return hit;
        }

        // From somewhere else: the longest end of the path that names exactly one song here.
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries).Where(p => p is not "." and not "..").ToList();
        for (var take = parts.Count; take >= 1; take--)
        {
            var suffix = string.Join('/', parts.Skip(parts.Count - take)).ToLowerInvariant();
            if (known.TryGetValue(suffix, out var exact)) return exact;
            string? only = null;
            var count = 0;
            foreach (var (lower, actual) in known)
            {
                if (!lower.EndsWith("/" + suffix, StringComparison.Ordinal)) continue;
                only = actual;
                if (++count > 1) break;
            }
            if (count == 1) return only;
            if (count > 1) return null; // ambiguous: shorter ends only match more
        }
        return null;
    }

    /// <summary>"a/b/../c" → "a/c"; null when it climbs out of the library folder.</summary>
    private static string? Normalize(string path)
    {
        var stack = new List<string>();
        foreach (var part in path.Split('/'))
        {
            if (part is "" or ".") continue;
            if (part == "..")
            {
                if (stack.Count == 0) return null;
                stack.RemoveAt(stack.Count - 1);
            }
            else stack.Add(part);
        }
        return string.Join('/', stack);
    }
}
