using System.Globalization;
using StroopwafelCast.Core.Probing;

namespace StroopwafelCast.Core.Playback;

/// <summary>
/// RFC 6381 codec strings for <c>canPlayType</c>/<c>mediaCapabilities</c> ("avc1.640028", "hvc1.2.4.L153.B0",
/// "mp4a.40.2"). Levels come from the probe (version 2); files probed earlier get one estimated from the resolution,
/// which is enough for a browser's yes/no.
/// </summary>
public static class CodecStrings
{
    private static readonly HashSet<string> SafeAudio = ["aac", "mp3", "opus", "flac", "vorbis"];
    private static readonly HashSet<string> CopyableAudio = ["aac", "mp3", "opus", "flac"];

    /// <summary>
    /// Audio a browser might decode (it's still asked). AC-3, E-AC-3, DTS and TrueHD never are: Chrome and Firefox play
    /// such files without sound and without an error, so they're always converted.
    /// </summary>
    public static bool IsBrowserSafeAudio(string? codec) => codec is not null && SafeAudio.Contains(codec);

    /// <summary>Audio that can be copied into fragmented MP4 as is.</summary>
    public static bool CanCopyAudio(string? codec) => codec is not null && CopyableAudio.Contains(codec);

    public static string? Video(ProbeStream v) => v.Codec switch
    {
        "h264" => H264(v),
        "hevc" => Hevc(v),
        "vp9" => Vp9(v),
        "av1" => Av1(v),
        "vp8" => "vp8",
        _ => null,
    };

    public static string? Audio(ProbeStream a) => a.Codec switch
    {
        "aac" => a.Profile switch
        {
            "HE-AAC" => "mp4a.40.5",
            "HE-AACv2" => "mp4a.40.29",
            _ => "mp4a.40.2",
        },
        "mp3" => "mp4a.6B",
        "opus" => "opus",
        "flac" => "flac",
        "vorbis" => "vorbis",
        "ac3" => "ac-3",
        "eac3" => "ec-3",
        "dts" => "dtsc",
        "truehd" => "mlpa",
        _ => null,
    };

    /// <summary>avc1.PPCCLL: profile_idc, constraint flags, level_idc (ffprobe's level is level_idc, e.g. 41 = 4.1).</summary>
    private static string H264(ProbeStream v)
    {
        var profile = v.Profile switch
        {
            "Constrained Baseline" => "42E0",
            "Baseline" => "4200",
            "Main" => "4D00",
            "Extended" => "5800",
            "High 10" or "High 10 Intra" => "6E00",
            "High 4:2:2" or "High 4:2:2 Intra" => "7A00",
            "High 4:4:4 Predictive" or "High 4:4:4 Intra" => "F400",
            _ => "6400", // High
        };
        var level = v.Level ?? (v.Height switch
        {
            <= 576 => 30,
            <= 720 => 31,
            <= 1080 => 40,
            <= 1440 => 50,
            _ => 51,
        });
        return $"avc1.{profile}{level.ToString("X2", CultureInfo.InvariantCulture)}";
    }

    /// <summary>hvc1.{profile}.{compat}.L{level}.B0 (Main and Main 10 cover the library; anything else reads as Main 10).</summary>
    private static string Hevc(ProbeStream v)
    {
        var main = v.Profile == "Main" && (v.BitDepth ?? 8) == 8;
        var level = v.Level ?? (v.Height switch
        {
            <= 720 => 93,
            <= 1080 => 120,
            _ => 153,
        });
        return main ? $"hvc1.1.6.L{level}.B0" : $"hvc1.2.4.L{level}.B0";
    }

    private static string Vp9(ProbeStream v)
    {
        var profile = v.Profile switch
        {
            "Profile 1" => "01",
            "Profile 2" => "02",
            "Profile 3" => "03",
            _ => "00",
        };
        // ffprobe usually reports -99 for VP9; estimate from the resolution.
        var level = v.Level is > 0 and < 100 ? v.Level.Value : v.Height <= 1080 ? 40 : 51;
        return $"vp09.{profile}.{level:00}.{v.BitDepth ?? 8:00}";
    }

    /// <summary>av01.{profile}.{seq_level_idx}{tier}.{depth}; seq_level_idx 8 = level 4.0, 12 = 5.0.</summary>
    private static string Av1(ProbeStream v)
    {
        var profile = v.Profile switch
        {
            "High" => 1,
            "Professional" => 2,
            _ => 0,
        };
        var level = v.Level is >= 0 and < 32 ? v.Level.Value : v.Height <= 1080 ? 8 : 12;
        return $"av01.{profile}.{level:00}M.{v.BitDepth ?? 8:00}";
    }
}
