using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace StroopwafelCast.Core.LiveTv;

/// <summary>An ad break in a live stream, in wall-clock time (what the player shows is dated by the playlist).</summary>
public sealed record AdBreak(DateTime Start, DateTime End);

/// <summary>What a playlist is: a master (variants) or a media playlist, and whether it has ended (VOD).</summary>
public sealed record HlsInfo(bool IsPlaylist, bool IsMaster, bool HasEndList, double Duration);

public static partial class HlsPlaylist
{
    public static HlsInfo Inspect(string text)
    {
        var body = text.TrimStart('﻿', ' ', '\t', '\r', '\n');
        if (!body.StartsWith("#EXTM3U", StringComparison.Ordinal)) return new HlsInfo(false, false, false, 0);
        var master = false;
        var ended = false;
        double duration = 0;
        foreach (var raw in body.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("#EXT-X-STREAM-INF", StringComparison.Ordinal)) master = true;
            else if (line.StartsWith("#EXT-X-ENDLIST", StringComparison.Ordinal)) ended = true;
            else if (line.StartsWith("#EXTINF:", StringComparison.Ordinal))
            {
                var value = line[8..];
                var comma = value.IndexOf(',');
                if (double.TryParse(comma >= 0 ? value[..comma] : value, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
                    duration += seconds;
            }
        }
        return new HlsInfo(true, master, ended, duration);
    }

    /// <summary>A media playlist's EXT-X-TARGETDURATION in seconds, if it has one.</summary>
    public static double? TargetDuration(string text)
    {
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("#EXT-X-TARGETDURATION:", StringComparison.Ordinal)
                && double.TryParse(line[22..], NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && seconds > 0)
                return seconds;
        }
        return null;
    }

    /// <summary>Codecs every browser StroopwafelCast plays live TV in can decode (H.264, AAC, text tracks).</summary>
    private static readonly string[] CommonCodecs = ["avc1", "avc3", "mp4a", "wvtt", "stpp"];

    [GeneratedRegex("([A-Z0-9-]+)=(\"[^\"]*\"|[^,]*)")]
    private static partial Regex Attribute();

    private static Dictionary<string, string> Attributes(string line)
    {
        var colon = line.IndexOf(':');
        var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
        if (colon < 0) return attributes;
        foreach (Match m in Attribute().Matches(line[(colon + 1)..]))
            attributes[m.Groups[1].Value] = m.Groups[2].Value.Trim('"');
        return attributes;
    }

    /// <summary>
    /// A master playlist whose every variant names a codec browsers can't decode (HEVC, AC-3, E-AC-3…): StroopwafelCast
    /// converts such a channel. Variants without CODECS are taken as playable.
    /// </summary>
    public static bool NeedsConversion(string text)
    {
        var variants = Variants(text.Split('\n'));
        return variants.Count > 0 && variants.All(v => !Common(v.Attributes));
    }

    private static List<(int Tag, int Uri, Dictionary<string, string> Attributes)> Variants(string[] lines)
    {
        var variants = new List<(int Tag, int Uri, Dictionary<string, string> Attributes)>();
        for (var i = 0; i < lines.Length; i++)
        {
            if (!lines[i].TrimStart().StartsWith("#EXT-X-STREAM-INF:", StringComparison.Ordinal)) continue;
            var uri = i + 1;
            while (uri < lines.Length && (lines[uri].Trim().Length == 0 || lines[uri].TrimStart().StartsWith('#'))) uri++;
            if (uri < lines.Length) variants.Add((i, uri, Attributes(lines[i].Trim())));
            i = uri;
        }
        return variants;
    }

    private static bool Common(Dictionary<string, string> a) =>
        a.GetValueOrDefault("CODECS") is not { } codecs
        || codecs.Split(',').All(c => CommonCodecs.Any(k => c.Trim().StartsWith(k, StringComparison.OrdinalIgnoreCase)));

    /// <summary>
    /// Keeps one variant of a master playlist, so every viewer of a channel plays the same upstream stream: the best
    /// one (highest bandwidth) up to 1080p in codecs every browser decodes, else the best there is
    /// (<paramref name="anyCodec"/>: the best up to 1080p whatever its codecs, for a conversion). Renditions
    /// (EXT-X-MEDIA) of groups the kept variant doesn't use are dropped, and so are I-frame playlists (trick play).
    /// A media playlist comes back as it is.
    /// </summary>
    public static string PinBestVariant(string text, bool anyCodec = false)
    {
        var lines = text.Split('\n');
        var variants = Variants(lines);
        if (variants.Count == 0) return text;
        var best = Best(variants, anyCodec);

        var groups = new HashSet<(string, string)>();
        foreach (var (type, attribute) in new[] { ("AUDIO", "AUDIO"), ("VIDEO", "VIDEO"), ("SUBTITLES", "SUBTITLES"), ("CLOSED-CAPTIONS", "CLOSED-CAPTIONS") })
            if (best.Attributes.GetValueOrDefault(attribute) is { } group) groups.Add((type, group));
        var dropped = variants.Where(v => v.Tag != best.Tag).SelectMany(v => new[] { v.Tag, v.Uri }).ToHashSet();

        var output = new StringBuilder(text.Length);
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (dropped.Contains(i) || line.StartsWith("#EXT-X-I-FRAME-STREAM-INF", StringComparison.Ordinal)) continue;
            if (line.StartsWith("#EXT-X-MEDIA:", StringComparison.Ordinal))
            {
                var media = Attributes(line);
                if (!groups.Contains((media.GetValueOrDefault("TYPE") ?? "", media.GetValueOrDefault("GROUP-ID") ?? ""))) continue;
            }
            output.Append(lines[i]);
            if (i < lines.Length - 1) output.Append('\n');
        }
        return output.ToString();
    }

    private static (int Tag, int Uri, Dictionary<string, string> Attributes) Best(
        List<(int Tag, int Uri, Dictionary<string, string> Attributes)> variants, bool anyCodec)
    {
        static long Bandwidth(Dictionary<string, string> a) =>
            long.TryParse(a.GetValueOrDefault("BANDWIDTH") ?? a.GetValueOrDefault("AVERAGE-BANDWIDTH"), NumberStyles.None, CultureInfo.InvariantCulture, out var b) ? b : 0;
        static int Height(Dictionary<string, string> a) =>
            a.GetValueOrDefault("RESOLUTION") is { } r && r.Split('x') is [_, var h] && int.TryParse(h, NumberStyles.None, CultureInfo.InvariantCulture, out var height) ? height : 0;
        var common = anyCodec ? variants : variants.Where(v => Common(v.Attributes)).ToList();
        var pool = common.Where(v => Height(v.Attributes) <= 1080).ToList() is { Count: > 0 } upTo1080 ? upTo1080 : common.Count > 0 ? common : variants;
        return pool.OrderByDescending(v => Bandwidth(v.Attributes)).ThenByDescending(v => Height(v.Attributes)).First();
    }

    /// <summary>
    /// For a conversion: the best variant up to 1080p whatever its codecs (its media playlist's URL), and the audio
    /// rendition it plays with when that's a playlist of its own (the default one of its group, else the first).
    /// Null for a media playlist.
    /// </summary>
    /// <param name="anyCodec">False: H.264/AAC variants first, as the relay pins them (a recording of a relayed channel copies rather than transcodes).</param>
    public static (Uri Variant, Uri? Audio)? BestVariantUris(string text, Uri baseUri, bool anyCodec = true)
    {
        var lines = text.Split('\n');
        var variants = Variants(lines);
        if (variants.Count == 0) return null;
        var best = Best(variants, anyCodec);
        if (!Uri.TryCreate(baseUri, lines[best.Uri].Trim(), out var variant)) return null;
        Uri? audio = null;
        if (best.Attributes.GetValueOrDefault("AUDIO") is { } group)
        {
            var renditions = lines.Select(l => l.Trim()).Where(l => l.StartsWith("#EXT-X-MEDIA:", StringComparison.Ordinal)).Select(Attributes)
                .Where(m => m.GetValueOrDefault("TYPE") == "AUDIO" && m.GetValueOrDefault("GROUP-ID") == group && m.ContainsKey("URI"))
                .ToList();
            var chosen = renditions.FirstOrDefault(m => m.GetValueOrDefault("DEFAULT") == "YES") ?? renditions.FirstOrDefault();
            if (chosen is not null && Uri.TryCreate(baseUri, chosen["URI"], out var rendition)) audio = rendition;
        }
        return (variant, audio);
    }

    /// <summary>
    /// Low-latency HLS tags (parts, preload hints, blocking reloads) removed: every viewer then reloads the same
    /// playlist URL, which the server can share, and plays it as normal HLS (hls.js runs with low latency off too).
    /// </summary>
    public static string WithoutLowLatency(string text)
    {
        if (!text.Contains("#EXT-X-PART", StringComparison.Ordinal) && !text.Contains("#EXT-X-SERVER-CONTROL", StringComparison.Ordinal)
            && !text.Contains("#EXT-X-PRELOAD-HINT", StringComparison.Ordinal) && !text.Contains("#EXT-X-RENDITION-REPORT", StringComparison.Ordinal))
            return text;
        string[] tags = ["#EXT-X-PART:", "#EXT-X-PART-INF", "#EXT-X-PRELOAD-HINT", "#EXT-X-RENDITION-REPORT", "#EXT-X-SERVER-CONTROL"];
        return string.Join('\n', text.Split('\n').Where(l => !tags.Any(t => l.TrimStart().StartsWith(t, StringComparison.Ordinal))));
    }

    /// <summary>
    /// The ad breaks in a live media playlist, as wall-clock spans: segments between <c>#EXT-X-CUE-OUT</c> and
    /// <c>#EXT-X-CUE-IN</c> (SCTE-35 style), and the segments a provider fills its breaks with when no ad comes (Pluto's
    /// own clips and ad bumpers: its free sessions leave ads to Pluto's player, so other players get those). Times are
    /// <c>#EXT-X-PROGRAM-DATE-TIME</c> plus the segment durations, carried over discontinuities the way players do;
    /// none without a date.
    /// </summary>
    public static List<AdBreak> AdBreaks(string text)
    {
        var breaks = new List<AdBreak>();
        DateTime? date = null;
        double duration = 0;
        var cue = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("#EXT-X-PROGRAM-DATE-TIME:", StringComparison.Ordinal))
            {
                if (DateTimeOffset.TryParse(line[25..], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)) date = at.UtcDateTime;
            }
            else if (line.StartsWith("#EXTINF:", StringComparison.Ordinal))
            {
                var value = line[8..];
                var comma = value.IndexOf(',');
                double.TryParse(comma >= 0 ? value[..comma] : value, NumberStyles.Float, CultureInfo.InvariantCulture, out duration);
            }
            else if (line.StartsWith("#EXT-X-CUE-IN", StringComparison.Ordinal)) cue = false;
            else if (line.StartsWith("#EXT-X-CUE-OUT", StringComparison.Ordinal)) cue = true; // also -CONT
            else if (line.Length > 0 && line[0] != '#')
            {
                if (date is { } start)
                {
                    var end = start.AddSeconds(duration);
                    if (cue || FillerSegment().IsMatch(line))
                    {
                        if (breaks.Count > 0 && breaks[^1].End >= start.AddMilliseconds(-100)) breaks[^1] = breaks[^1] with { End = end };
                        else breaks.Add(new AdBreak(start, end));
                    }
                    date = end;
                }
                duration = 0;
            }
        }
        return breaks;
    }

    /// <summary>Segments that stand in for ads: Pluto's owned clips and bumpers in its ad pods, ad creatives.</summary>
    [GeneratedRegex(@"ad_?-?bumper|pluto_tv_oando/clip/|/creatives?/|/_ad/", RegexOptions.IgnoreCase)]
    private static partial Regex FillerSegment();

    /// <summary>A playlist by its first bytes, for upstreams that send text/plain or octet-stream.</summary>
    public static bool LooksLikePlaylist(ReadOnlySpan<byte> start)
    {
        var text = Encoding.UTF8.GetString(start).TrimStart('﻿', ' ', '\t', '\r', '\n');
        return text.StartsWith("#EXTM3U", StringComparison.Ordinal);
    }
}

/// <summary>Raw MPEG-TS, told by its type or by its sync bytes (0x47 every 188 bytes).</summary>
public static class MpegTs
{
    /// <summary>Enough bytes to see three packet starts from any offset.</summary>
    public const int SniffBytes = 188 * 4;

    public static bool IsTsType(string? mediaType) =>
        mediaType is not null && (mediaType.Equals("video/mp2t", StringComparison.OrdinalIgnoreCase) || mediaType.Equals("video/mpeg-ts", StringComparison.OrdinalIgnoreCase));

    /// <summary>Sync bytes at the same offset in two packets (three when there are enough bytes), from any offset in the first.</summary>
    public static bool LooksLikeTs(ReadOnlySpan<byte> data)
    {
        for (var offset = 0; offset < 188 && offset + 188 < data.Length; offset++)
        {
            if (data[offset] != 0x47 || data[offset + 188] != 0x47) continue;
            if (offset + 376 < data.Length && data[offset + 376] != 0x47) continue;
            return true;
        }
        return false;
    }
}

/// <summary>
/// Rewrites every URI in an HLS playlist (URI lines and URI="…" attributes of KEY, MAP, MEDIA, I-FRAME-STREAM-INF,
/// PART, PRELOAD-HINT, RENDITION-REPORT, SESSION-KEY, SESSION-DATA) through <c>map</c>, after resolving it against the
/// playlist's final URL (after redirects). Non-HTTP URIs (skd:, data:) are kept. Content steering is dropped: the
/// player would otherwise fetch the steering manifest around the proxy.
/// </summary>
public static partial class HlsRewriter
{
    [GeneratedRegex("URI=\"([^\"]*)\"")]
    private static partial Regex UriAttribute();

    public static string Rewrite(string text, Uri baseUri, Func<Uri, string> map)
    {
        var output = new StringBuilder(text.Length * 2);
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var trimmed = line.Trim();
            if (trimmed.StartsWith("#EXT-X-CONTENT-STEERING", StringComparison.Ordinal)) continue;
            if (trimmed.Length == 0)
                output.Append(line);
            else if (trimmed.StartsWith('#'))
                output.Append(UriAttribute().Replace(line, m => $"URI=\"{Map(m.Groups[1].Value, baseUri, map)}\""));
            else
                output.Append(Map(trimmed, baseUri, map));
            output.Append('\n');
        }
        if (!text.EndsWith('\n')) output.Length--; // keep the original ending
        return output.ToString();
    }

    private static string Map(string value, Uri baseUri, Func<Uri, string> map) =>
        Uri.TryCreate(baseUri, value, out var absolute) && (absolute.Scheme == Uri.UriSchemeHttp || absolute.Scheme == Uri.UriSchemeHttps)
            ? map(absolute)
            : value;
}
