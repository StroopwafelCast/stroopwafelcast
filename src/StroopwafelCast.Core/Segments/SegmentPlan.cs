using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using StroopwafelCast.Core.Trickplay;

namespace StroopwafelCast.Core.Segments;

/// <summary>How dark a keyframe is: its time (file-relative seconds) and the share of nearly black pixels (0–100).</summary>
public sealed record DarkSample(double Time, int Black);

/// <summary>
/// The ffmpeg runs of the intro and credits pass, and what they print. Two Chromaprint fingerprints per episode, both
/// of the sound only: the head (the first quarter, at most 10 minutes: cold opens run up to 7 here) and the tail (the
/// last quarter, at most 5 minutes). Then, only for an episode whose credits the sound didn't give, how dark the tail's
/// keyframes are (decoded alone, like seek previews).
/// </summary>
public static partial class SegmentPlan
{
    /// <summary>
    /// The time one fingerprint point stands for: Chromaprint resamples to 11025 Hz and steps 1365 samples (a 4096-sample
    /// frame with two thirds overlap).
    /// </summary>
    public const double PointSeconds = 1365.0 / 11025;

    public static double HeadSeconds(double duration) => Math.Min(duration * 0.25, 600);

    public static double TailStart(double duration) => Math.Max(0, duration - Math.Min(duration * 0.25, 300));

    /// <summary>The fingerprint of <paramref name="length"/> seconds of a stream from <paramref name="start"/> (raw uint32s on stdout).</summary>
    public static List<string> Fingerprint(string path, int audioIndex, double start, double length, bool quick)
    {
        var args = new List<string> { "-nostdin", "-hide_banner", "-v", "error" };
        if (quick) args.AddRange(["-probesize", "32768", "-analyzeduration", "0"]);
        if (start > 0) args.AddRange(["-ss", Seconds(start)]);
        args.AddRange(["-t", Seconds(length), "-i", "file:" + path, "-map", $"0:{audioIndex}", "-vn", "-sn", "-dn",
            "-ac", "2", "-f", "chromaprint", "-fp_format", "raw", "pipe:1"]);
        return args;
    }

    /// <summary>
    /// How dark each keyframe from <paramref name="start"/> on is: scaled down, then ffmpeg's blackframe filter at a luma of
    /// 24 or less, which logs every frame at info level (stderr, read by <see cref="ParseDark"/>).
    /// </summary>
    public static List<string> Darkness(string path, int videoIndex, double start, bool quick)
    {
        var args = new List<string> { "-nostdin", "-hide_banner", "-nostats", "-v", "info" };
        if (quick) args.AddRange(["-probesize", "32768", "-analyzeduration", "0"]);
        args.AddRange(["-skip_frame", "nokey"]);
        if (start > 0) args.AddRange(["-ss", Seconds(start)]);
        args.AddRange(["-i", "file:" + path, "-map", $"0:{videoIndex}", "-an", "-sn", "-dn",
            "-vf", "scale=160:-2,blackframe=amount=0:threshold=24", "-f", "null", "-"]);
        return args;
    }

    /// <summary>A cut is a frame this different from the one before (ffmpeg's scene score, 0–1; hard cuts score well over).</summary>
    public const double CutScore = 0.3;

    /// <summary>
    /// The scene cuts in <paramref name="length"/> seconds from <paramref name="start"/>: every frame decoded (a cut needn't
    /// be a keyframe), scaled down to 8-bit and scored; showinfo logs each cut's first frame, with its planes' averages, at
    /// info level (stderr, read by <see cref="ParseCuts"/>).
    /// </summary>
    public static List<string> SceneCuts(string path, int videoIndex, double start, double length, bool quick)
    {
        var args = new List<string> { "-nostdin", "-hide_banner", "-nostats", "-v", "info" };
        if (quick) args.AddRange(["-probesize", "32768", "-analyzeduration", "0"]);
        if (start > 0) args.AddRange(["-ss", Seconds(start)]);
        args.AddRange(["-t", Seconds(length), "-i", "file:" + path, "-map", $"0:{videoIndex}", "-an", "-sn", "-dn",
            "-vf", $"scale=160:-2,format=yuv420p,select='gt(scene,{CutScore.ToString(CultureInfo.InvariantCulture)})',showinfo",
            "-f", "null", "-"]);
        return args;
    }

    /// <summary>
    /// The cuts from showinfo's log, in time order, at file times (its times start at the seek), each with how its first
    /// frame looks: the averages of Y, U and V and Y's spread.
    /// </summary>
    public static List<SceneCut> ParseCuts(string log, double start)
    {
        static double Number(string s) => double.Parse(s, CultureInfo.InvariantCulture);
        return CutLine().Matches(log)
            .Where(m => Number(m.Groups[1].Value) >= 0)
            .Select(m => new SceneCut(Math.Round(start + Number(m.Groups[1].Value), 3),
                [Number(m.Groups[2].Value), Number(m.Groups[3].Value), Number(m.Groups[4].Value), Number(m.Groups[5].Value)]))
            .OrderBy(c => c.Time).ToList();
    }

    /// <summary>Whether a container's header says enough to skip ffmpeg's stream probing (as for seek previews).</summary>
    public static bool QuickOpen(string? container) => TrickplayPlan.QuickOpen(container);

    /// <summary>A fingerprint as ffmpeg wrote it (little-endian uint32s; a partial last point is dropped).</summary>
    public static uint[] Points(ReadOnlySpan<byte> raw)
    {
        var whole = raw[..(raw.Length / 4 * 4)];
        var points = MemoryMarshal.Cast<byte, uint>(whole).ToArray();
        if (!BitConverter.IsLittleEndian)
            for (var i = 0; i < points.Length; i++) points[i] = System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(points[i]);
        return points;
    }

    /// <summary>The keyframes' darkness from blackframe's log, in time order, at file times (its times start at the seek).</summary>
    public static List<DarkSample> ParseDark(string log, double start)
    {
        var samples = new List<DarkSample>();
        foreach (Match m in BlackLine().Matches(log))
        {
            if (!int.TryParse(m.Groups[1].Value, CultureInfo.InvariantCulture, out var black)) continue;
            if (!double.TryParse(m.Groups[2].Value, CultureInfo.InvariantCulture, out var t) || t < 0) continue;
            samples.Add(new DarkSample(Math.Round(start + t, 3), black));
        }
        samples.Sort((a, b) => a.Time.CompareTo(b.Time));
        return samples;
    }

    private static string Seconds(double s) => s.ToString("0.###", CultureInfo.InvariantCulture);

    [GeneratedRegex(@"pblack:(\d+) pts:-?\d+ t:(-?[\d.]+)")]
    private static partial Regex BlackLine();

    [GeneratedRegex(@"Parsed_showinfo\S* @ \S+\] n:\s*\d+ pts:\s*-?\d+\s+pts_time:(-?[\d.]+).*?mean:\[(\d+) (\d+) (\d+)\] stdev:\[([\d.]+)")]
    private static partial Regex CutLine();
}
