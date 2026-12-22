using System.Globalization;
using StroopwafelCast.Core.Playback;
using StroopwafelCast.Core.Probing;

namespace StroopwafelCast.Core.Trickplay;

/// <summary>
/// Seek previews (trickplay), pure: which moments of a video get a thumbnail, their size, and the ffmpeg that grabs
/// one. One ffmpeg per thumbnail, on the CPU: it seeks to the keyframe at or before the moment and decodes only that
/// (~0.1 s for an episode, ~0.4 s for a 47 GB film on the NAS); reading a whole file took longer, and starting CUDA costs
/// more than one keyframe.
/// </summary>
public static class TrickplayPlan
{
    /// <summary>Thumbnails per sheet: 10 × 10.</summary>
    public const int Columns = 10, Rows = 10, PerSheet = Columns * Rows;

    /// <summary>How many thumbnails a video gets: one per interval, the last covering the end.</summary>
    public static int Count(double duration, double interval) =>
        duration <= 0 || interval <= 0 ? 0 : Math.Max(1, (int)Math.Ceiling(duration / interval - 1e-9));

    /// <summary>
    /// The moment thumbnail <paramref name="index"/> shows: the middle of its interval (so the first isn't the black first
    /// frame), at most a second before the end. It stands for <c>[index · interval, (index + 1) · interval)</c>.
    /// </summary>
    public static double PointAt(int index, double interval, double duration) =>
        Math.Max(0, Math.Min(index * interval + interval / 2, duration - 1));

    /// <summary>
    /// The first round's thumbnail that shows a moment inside the second round's interval <paramref name="index"/>, so it
    /// needn't be made again; null when none does.
    /// </summary>
    public static int? FromFirstRound(int index, double interval, double firstInterval, double duration)
    {
        if (interval <= 0 || firstInterval <= 0) return null;
        var start = index * interval;
        var first = (int)Math.Floor(start / firstInterval + 1e-9);
        var at = PointAt(first, firstInterval, duration);
        return at >= start && at < start + interval ? first : null;
    }

    /// <summary>A thumbnail's size: the picture as shown (square pixels, turned), its long side <paramref name="size"/>.</summary>
    public static (int Width, int Height) Size(ProbeStream video, int size)
    {
        var (width, height) = TranscodePlan.DisplaySize(video);
        if (width <= 0 || height <= 0) return (size, Even(size * 9 / 16.0));
        var scale = size / (double)Math.Max(width, height);
        return (Even(width * scale), Even(height * scale));
    }

    /// <summary>
    /// The filters for one thumbnail: one field of an interlaced picture (a single frame gives a deinterlacer nothing to
    /// work with, and a field has no combing), scaled to square pixels, HDR tone-mapped as the CPU transcode does, RGBA.
    /// ffmpeg turns the picture itself (autorotation stays on).
    /// </summary>
    public static string Filters(ProbeStream video, int width, int height)
    {
        List<string> chain = [];
        if (video.FieldOrder is "tt" or "bb" or "tb" or "bt") chain.Add("field=top");
        chain.Add($"scale={width}:{height}:flags=lanczos");
        chain.Add("setsar=1");
        if (TranscodePlan.IsHdr(video)) chain.Add("tonemapx=tonemap=bt2390:p=bt709:t=bt709:m=bt709:format=yuv420p");
        chain.Add("format=rgba");
        return string.Join(',', chain);
    }

    /// <summary>
    /// Containers whose header describes every stream (Matroska, MP4): ffmpeg needn't read into the file to learn them.
    /// It does by default (up to 5 MB from the start): skipping that made thumbnails over SMB 10–35 % faster, the same
    /// pictures (a 1080p remux, an MP4, HDR10, Dolby Vision, an anamorphic rip).
    /// </summary>
    public static bool QuickOpen(string? container) => container is "mkv" or "webm" or "mp4" or "mov";

    /// <summary>
    /// ffmpeg's arguments for the thumbnail at <paramref name="at"/> (file-relative seconds): raw RGBA on stdout.
    /// <paramref name="quick"/>: open without reading into the file (<see cref="QuickOpen"/>).
    /// </summary>
    public static List<string> Arguments(string path, ProbeStream video, double at, string filters, bool quick = false)
    {
        List<string> args =
        [
            "-nostdin", "-hide_banner", "-v", "error",
            "-noaccurate_seek", "-ss", at.ToString("0.###", CultureInfo.InvariantCulture), "-skip_frame", "nokey",
        ];
        if (quick) args.AddRange(["-probesize", "32768", "-analyzeduration", "0"]);
        args.AddRange([
            "-i", $"file:{path}",
            "-map", $"0:{video.Index}", "-frames:v", "1", "-an", "-sn", "-dn",
            "-vf", filters, "-f", "rawvideo", "-pix_fmt", "rgba", "pipe:1",
        ]);
        return args;
    }

    /// <summary>
    /// ffmpeg's arguments for a disc title's thumbnail: the title from the VOBU at or before the moment on stdin
    /// (<see cref="Discs.DvdTitleStream"/>; a VOBU starts with its keyframe), raw RGBA on stdout. MPEG program streams
    /// have no header, so ffmpeg learns the picture from the first packs.
    /// </summary>
    /// <param name="format">ffmpeg's name of what's fed: "mpeg", or "mpegts" for a Blu-ray's one picture.</param>
    public static List<string> DiscArguments(string filters, string format = "mpeg") =>
    [
        "-nostdin", "-hide_banner", "-v", "error", "-skip_frame", "nokey",
        "-probesize", format == "mpeg" ? "1000000" : "20000000", "-analyzeduration", "0", "-f", format, "-i", "pipe:0",
        "-map", "0:v:0", "-frames:v", "1", "-an", "-sn", "-dn",
        "-vf", filters, "-f", "rawvideo", "-pix_fmt", "rgba", "pipe:1",
    ];

    /// <summary>How many thumbnails sheet <paramref name="sheet"/> holds.</summary>
    public static int TilesIn(int sheet, int total) => Math.Clamp(total - sheet * PerSheet, 0, PerSheet);

    private static int Even(double value) => Math.Max(2, (int)Math.Round(value / 2) * 2);
}
