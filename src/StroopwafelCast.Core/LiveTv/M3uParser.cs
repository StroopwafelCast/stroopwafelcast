using StroopwafelCast.Core.Entities;

namespace StroopwafelCast.Core.LiveTv;

/// <summary>One channel line of an M3U playlist, with the tags that came before its URL.</summary>
public sealed record M3uEntry(
    string Name,
    string Url,
    IReadOnlyDictionary<string, string> Attributes,
    string? UserAgent,
    string? Referrer)
{
    public string? Attribute(string key) =>
        Attributes.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

    public string? TvgId => Attribute("tvg-id");
    public string? TvgName => Attribute("tvg-name");
    public string? Logo => Attribute("tvg-logo") ?? Attribute("logo");
    public string? Group => Attribute("group-title") ?? Attribute("#extgrp");

    /// <summary>The number the playlist gives the channel: tvg-chno, else a numeric channel-id or channel-number.</summary>
    public string? Number =>
        Attribute("tvg-chno") is { } chno ? chno
        : new[] { Attribute("channel-id"), Attribute("channel-number") }.FirstOrDefault(ChannelNumbering.IsNumber);

    /// <summary>What the stream is when the source knows (an Xtream account's HLS or MPEG-TS links), else told by the URL.</summary>
    public ChannelKind? KnownKind { get; init; }

    public ChannelKind Kind => KnownKind ?? M3uParser.KindOf(Url);
}

public sealed record M3uPlaylist(IReadOnlyList<string> GuideUrls, IReadOnlyList<M3uEntry> Entries);

/// <summary>
/// Reads M3U/M3U8 playlists the way IPTV players do: #EXTINF attributes (Jellyfin's set: tvg-id, tvg-name,
/// tvg-logo/logo, group-title, tvg-chno, channel-id), #EXTGRP, #EXTVLCOPT user agent and referrer, and the header's
/// guide URLs (url-tvg, x-tvg-url). Lenient: a BOM, CRLF, blank lines, a missing #EXTM3U or #EXTINF are fine.
/// </summary>
public static class M3uParser
{
    /// <summary>More than any provider lists: a playlist within its 32 MB could name millions, and take gigabytes.</summary>
    public const int MaxEntries = 300_000;

    private static readonly string[] GuideAttributes = ["url-tvg", "x-tvg-url", "tvg-url"];
    private static readonly string[] UnsupportedExtensions = [".mpd", ".mp4", ".mkv", ".flv", ".avi", ".mp3", ".aac"];

    /// <summary>A PLS playlist (<c>[playlist]</c>, <c>File1=</c>, <c>Title1=</c>), as internet radio links often are.</summary>
    public static bool IsPls(string text) => text.TrimStart('\uFEFF', ' ', '\r', '\n', '\t').StartsWith("[playlist]", StringComparison.OrdinalIgnoreCase);

    public static M3uPlaylist ParsePls(TextReader reader)
    {
        var files = new SortedDictionary<int, string>();
        var titles = new Dictionary<int, string>();
        while (reader.ReadLine() is { } raw)
        {
            var line = raw.Trim();
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim();
            if (value.Length == 0) continue;
            if (key.StartsWith("File", StringComparison.OrdinalIgnoreCase) && int.TryParse(key[4..], out var file))
            {
                if (files.Count >= MaxEntries) throw new LiveTvException($"The playlist has more than {MaxEntries} channels.");
                files[file] = value;
            }
            else if (key.StartsWith("Title", StringComparison.OrdinalIgnoreCase) && int.TryParse(key[5..], out var title)) titles[title] = value;
        }
        var entries = files.Select(f => new M3uEntry(titles.GetValueOrDefault(f.Key) ?? NameFromUrl(f.Value), f.Value,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), null, null)).ToList();
        return new M3uPlaylist([], entries);
    }

    public static M3uPlaylist Parse(TextReader reader)
    {
        var guideUrls = new List<string>();
        var entries = new List<M3uEntry>();
        Dictionary<string, string>? attributes = null;
        string? name = null, group = null, userAgent = null, referrer = null;

        var first = true;
        while (reader.ReadLine() is { } raw)
        {
            var line = (first ? raw.TrimStart('﻿') : raw).Trim();
            first = false;
            if (line.Length == 0) continue;

            if (line.StartsWith("#EXTM3U", StringComparison.OrdinalIgnoreCase))
            {
                var header = ParseAttributes(line, 7, out _);
                foreach (var key in GuideAttributes)
                    if (header.TryGetValue(key, out var urls))
                        foreach (var url in urls.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                            if (!guideUrls.Contains(url, StringComparer.Ordinal))
                                guideUrls.Add(url);
            }
            else if (line.StartsWith("#EXTINF:", StringComparison.OrdinalIgnoreCase))
            {
                attributes = ParseExtInf(line[8..], out name);
            }
            else if (line.StartsWith("#EXTGRP:", StringComparison.OrdinalIgnoreCase))
            {
                group = line[8..].Trim();
            }
            else if (line.StartsWith("#EXTVLCOPT:", StringComparison.OrdinalIgnoreCase))
            {
                var option = line[11..];
                var eq = option.IndexOf('=');
                if (eq <= 0) continue;
                var value = option[(eq + 1)..].Trim();
                switch (option[..eq].Trim().ToLowerInvariant())
                {
                    case "http-user-agent":
                        userAgent = value;
                        break;
                    case "http-referrer" or "http-referer":
                        referrer = value;
                        break;
                }
            }
            else if (!line.StartsWith('#'))
            {
                var attrs = attributes ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (group is not null && !attrs.ContainsKey("group-title")) attrs["#extgrp"] = group;
                var entryName = !string.IsNullOrWhiteSpace(name) ? name.Trim()
                    : attrs.TryGetValue("tvg-name", out var tvgName) && !string.IsNullOrWhiteSpace(tvgName) ? tvgName.Trim()
                    : NameFromUrl(line);
                if (entries.Count >= MaxEntries) throw new LiveTvException($"The playlist has more than {MaxEntries} channels.");
                entries.Add(new M3uEntry(entryName, line, attrs, NullIfEmpty(userAgent), NullIfEmpty(referrer)));
                attributes = null;
                name = group = userAgent = referrer = null;
            }
        }
        return new M3uPlaylist(guideUrls, entries);
    }

    /// <summary>
    /// <c>.ts</c> links are raw MPEG-TS; DASH and file URLs (and non-HTTP schemes) can't be played; everything else is
    /// tried as HLS (a link that sends MPEG-TS anyway is found out on its first play, <see cref="TvChannel.SniffedKind"/>).
    /// </summary>
    public static ChannelKind KindOf(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return ChannelKind.Unsupported;
        var extension = Path.GetExtension(uri.AbsolutePath).ToLowerInvariant();
        return extension == ".ts" ? ChannelKind.Ts : UnsupportedExtensions.Contains(extension) ? ChannelKind.Unsupported : ChannelKind.Hls;
    }

    /// <summary>
    /// "-1 tvg-id="x" group-title="A, B",Name": skips the duration, reads the attributes, and takes the name after the
    /// first comma outside quotes (Jellyfin takes the last comma, which breaks names like "News, Weather" less often than
    /// it breaks attribute values with commas; ours handles both).
    /// </summary>
    private static Dictionary<string, string> ParseExtInf(string rest, out string? name)
    {
        var i = 0;
        while (i < rest.Length && rest[i] != ',' && !char.IsWhiteSpace(rest[i])) i++; // the duration
        var attributes = ParseAttributes(rest, i, out var end);
        name = end < rest.Length && rest[end] == ',' ? rest[(end + 1)..].Trim() : null;
        return attributes;
    }

    /// <summary>Reads key=value pairs (values quoted with " or ', or bare) from <paramref name="start"/> until a comma outside quotes.</summary>
    private static Dictionary<string, string> ParseAttributes(string text, int start, out int end)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var i = start;
        while (i < text.Length)
        {
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            if (i >= text.Length || text[i] == ',') break;
            var keyStart = i;
            while (i < text.Length && text[i] != '=' && text[i] != ',' && !char.IsWhiteSpace(text[i])) i++;
            var key = text[keyStart..i];
            if (i >= text.Length || text[i] != '=')
                continue; // a bare word: not an attribute
            i++; // '='
            string value;
            if (i < text.Length && text[i] is '"' or '\'')
            {
                var quote = text[i++];
                var close = text.IndexOf(quote, i);
                if (close < 0) close = text.Length;
                value = text[i..close];
                i = Math.Min(text.Length, close + 1);
            }
            else
            {
                var valueStart = i;
                while (i < text.Length && text[i] != ',' && !char.IsWhiteSpace(text[i])) i++;
                value = text[valueStart..i];
            }
            if (key.Length > 0) result[key] = value;
        }
        end = i;
        return result;
    }

    private static string NameFromUrl(string url)
    {
        var path = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.AbsolutePath : url;
        var file = Path.GetFileNameWithoutExtension(path.TrimEnd('/'));
        return string.IsNullOrWhiteSpace(file) ? url : Uri.UnescapeDataString(file);
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
