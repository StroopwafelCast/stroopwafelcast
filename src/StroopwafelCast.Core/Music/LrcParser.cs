using System.Globalization;
using System.Text.RegularExpressions;

namespace StroopwafelCast.Core.Music;

/// <summary>A line of synced lyrics: when it starts (ms into the song) and its words (empty: a gap without words).</summary>
public sealed record LyricLine(long StartMs, string Text);

/// <summary>
/// Reads LRC, the text format of synced lyrics (<c>.lrc</c> files, LRCLIB, and what some taggers put in a file's
/// plain lyrics): <c>[mm:ss.xx]words</c>, several times on one line for a repeated chorus, an <c>[offset:±ms]</c> tag,
/// other tags (<c>[ar:…]</c>) skipped, and enhanced LRC's word times (<c>&lt;mm:ss.xx&gt;</c>) dropped.
/// </summary>
public static partial class LrcParser
{
    [GeneratedRegex(@"^\[(\d{1,3}):(\d{1,2})(?:[.:](\d{1,3}))?\]")]
    private static partial Regex Stamp();

    [GeneratedRegex(@"^\[offset:\s*([+-]?\d+)\s*\]", RegexOptions.IgnoreCase)]
    private static partial Regex Offset();

    [GeneratedRegex(@"<\d{1,3}:\d{1,2}(?:[.:]\d{1,3})?>")]
    private static partial Regex WordStamp();

    /// <summary>Whether this text is LRC: at least two lines that start with a time.</summary>
    public static bool IsLrc(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var count = 0;
        foreach (var line in text.AsSpan().EnumerateLines())
            if (Stamp().IsMatch(line.TrimStart().ToString()) && ++count >= 2) return true;
        return false;
    }

    /// <summary>The timed lines in time order; empty when there are none.</summary>
    public static List<LyricLine> Parse(string? text)
    {
        var lines = new List<LyricLine>();
        if (string.IsNullOrWhiteSpace(text)) return lines;
        long offset = 0;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim().TrimEnd('\r');
            if (Offset().Match(line) is { Success: true } o)
            {
                offset = long.Parse(o.Groups[1].Value, CultureInfo.InvariantCulture);
                continue;
            }
            var starts = new List<long>();
            while (Stamp().Match(line) is { Success: true } m)
            {
                starts.Add(Milliseconds(m));
                line = line[m.Length..];
            }
            if (starts.Count == 0) continue;
            var words = WordStamp().Replace(line, "").Trim();
            lines.AddRange(starts.Select(s => new LyricLine(s, words)));
        }
        // A positive offset shows the words sooner.
        return lines.Select(l => l with { StartMs = Math.Max(0, l.StartMs - offset) })
            .OrderBy(l => l.StartMs).ToList();
    }

    /// <summary>The words of timed lines as plain text, a line each (gaps left out).</summary>
    public static string ToPlain(IEnumerable<LyricLine> lines) =>
        string.Join('\n', lines.Select(l => l.Text).Where(t => t.Length > 0));

    private static long Milliseconds(Match m)
    {
        var minutes = long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        var seconds = long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        var fraction = m.Groups[3].Success ? m.Groups[3].Value : "";
        // .5 is half a second, .50 too, .500 too.
        var ms = fraction.Length == 0 ? 0 : long.Parse(fraction.PadRight(3, '0')[..3], CultureInfo.InvariantCulture);
        return (minutes * 60 + seconds) * 1000 + ms;
    }
}

/// <summary>Lyrics read from a file or a <c>.lrc</c>: the timed lines when known, and the words as plain text.</summary>
public sealed record FileLyrics(List<LyricLine>? Synced, string Plain);
