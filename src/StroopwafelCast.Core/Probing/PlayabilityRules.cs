using StroopwafelCast.Core.Entities;

namespace StroopwafelCast.Core.Probing;

/// <summary>
/// Estimates direct play in Chrome/Firefox on Linux for a probed file. The first thing that fails wins: container,
/// then video, then the default audio track (browsers play the picture silently when they can't decode the audio).
/// </summary>
public static class PlayabilityRules
{
    private static readonly HashSet<string> Containers = new(StringComparer.OrdinalIgnoreCase) { "mp4", "mkv", "webm", "mov" };
    private static readonly HashSet<string> VideoCodecs = new(StringComparer.OrdinalIgnoreCase) { "h264", "vp8", "vp9", "av1" };
    private static readonly HashSet<string> AudioCodecs = new(StringComparer.OrdinalIgnoreCase) { "aac", "mp3", "opus", "vorbis", "flac" };

    /// <summary>Short container name from the file extension ("Movie.m4v" → "mp4").</summary>
    public static string ContainerOf(string fileName) => Path.GetExtension(fileName).TrimStart('.').ToLowerInvariant() switch
    {
        "mp4" or "m4v" => "mp4",
        "mkv" => "mkv",
        "webm" => "webm",
        "mov" => "mov",
        "ts" or "m2ts" or "mts" => "ts",
        "mpg" or "mpeg" => "mpeg",
        var other => other,
    };

    public static Playability Evaluate(string container, ProbeResult probe)
    {
        if (!Containers.Contains(container))
            return Playability.ContainerUnsupported;

        if (probe.Video is { } video && !IsPlayableVideo(video))
            return Playability.VideoUnsupported;

        if (probe.DefaultAudio is { } audio && !AudioCodecs.Contains(audio.Codec ?? ""))
            return Playability.AudioUnsupported;

        return Playability.DirectPlay;
    }

    private static bool IsPlayableVideo(ProbeStream video)
    {
        if (!VideoCodecs.Contains(video.Codec ?? "")) return false;
        if (!string.Equals(video.Codec, "h264", StringComparison.OrdinalIgnoreCase)) return true;
        // Browsers decode 8-bit 4:2:0 H.264 only: High 10 and 4:2:2/4:4:4 profiles fail.
        if (video.BitDepth is > 8) return false;
        var profile = video.Profile ?? "";
        return !profile.Contains("10", StringComparison.Ordinal) && !profile.Contains("4:2:2", StringComparison.Ordinal) && !profile.Contains("4:4:4", StringComparison.Ordinal);
    }

    /// <summary>"HDR10" / "HLG" from the transfer characteristics, else null.</summary>
    public static string? HdrOf(ProbeStream? video) => video?.ColorTransfer switch
    {
        "smpte2084" => "HDR10",
        "arib-std-b67" => "HLG",
        _ => null,
    };
}
