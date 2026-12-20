using System.Globalization;
using System.Text;

namespace StroopwafelCast.Core.Playback.Hls;

/// <summary>The two playlists of a converted film (<see cref="FilmStream"/>).</summary>
public static class HlsPlaylist
{
    public const string Master = "master.m3u8", Media = "index.m3u8", Init = "init.mp4";

    /// <summary>The longest segment, in seconds, as the playlist says it (it may not change while the playlist grows).</summary>
    public const int TargetDuration = 6;

    public static string SegmentName(int number) => $"{number.ToString(CultureInfo.InvariantCulture)}.m4s";

    /// <summary>
    /// The one variant, with its size: AVPlayer tells the app the picture's size only from here. No CODECS: a string that
    /// is a little wrong (a level above what the phone claims) makes AVPlayer refuse a stream that it can play.
    /// </summary>
    public static string MasterOf(RemuxRequest request, TranscodeOutput? output)
    {
        var video = request.Source.Video!;
        var (width, height) = output is null ? TranscodePlan.DisplaySize(video) : (output.Width, output.Height);
        var file = request.Source.File;
        var seconds = request.Source.Duration;
        var bandwidth = output is not null ? (output.MaxrateKbps + 192) * 1000L
            : seconds > 0 && file.Size > 0 ? (long)(file.Size * 8 / seconds * 1.5) : 10_000_000;
        // The transcode is SDR; a copy keeps its HDR, which the phone shows as such only when the playlist says so.
        var range = output is not null ? null : video.ColorTransfer switch { "smpte2084" => "PQ", "arib-std-b67" => "HLG", _ => null };
        var info = string.Create(CultureInfo.InvariantCulture, $"BANDWIDTH={bandwidth}");
        if (width > 0 && height > 0) info += string.Create(CultureInfo.InvariantCulture, $",RESOLUTION={width}x{height}");
        if (range is not null) info += ",VIDEO-RANGE=" + range;
        return $"#EXTM3U\n#EXT-X-VERSION:7\n#EXT-X-STREAM-INF:{info}\n{Media}\n";
    }

    /// <summary>
    /// The segments from the first. The playlist grows (EVENT) until <paramref name="ended"/>. A player starts a growing
    /// playlist near its end, as for live TV. EXT-X-START says otherwise, but the iPhone does not follow it: see
    /// <see cref="StartCount"/>.
    /// </summary>
    public static string MediaOf(IReadOnlyList<double> durations, bool ended)
    {
        var text = new StringBuilder("#EXTM3U\n#EXT-X-VERSION:7\n")
            .Append(CultureInfo.InvariantCulture, $"#EXT-X-TARGETDURATION:{TargetDuration}\n")
            .Append("#EXT-X-MEDIA-SEQUENCE:0\n#EXT-X-PLAYLIST-TYPE:EVENT\n#EXT-X-START:TIME-OFFSET=0,PRECISE=YES\n")
            .Append(CultureInfo.InvariantCulture, $"#EXT-X-MAP:URI=\"{Init}\"\n");
        for (var i = 0; i < durations.Count; i++)
            text.Append(CultureInfo.InvariantCulture, $"#EXTINF:{durations[i]:0.######},\n{SegmentName(i)}\n");
        if (ended) text.Append("#EXT-X-ENDLIST\n");
        return text.ToString();
    }

    /// <summary>
    /// How many segments a player may see before it starts. A player starts a growing playlist three target durations
    /// before its end: in a playlist that is no longer than that, this is the first segment.
    /// </summary>
    public static int StartCount(IReadOnlyList<double> durations)
    {
        var (count, total) = (0, 0.0);
        while (count < durations.Count && (total += durations[count]) <= 3 * TargetDuration) count++;
        return count;
    }
}
