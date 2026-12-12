using ATL;

namespace StroopwafelCast.Core.Music;

/// <summary>
/// Reads audio files' tags and embedded pictures with ATL.NET, always through a stream opened with
/// <see cref="FileAccess.Read"/>: media folders are never written to.
/// </summary>
public static class TagReader
{
    /// <summary>Raise when what's read changes: every file's tags are then read again once, on the next scan.</summary>
    public const int Version = 2;

    static TagReader()
    {
        // The rules decide what an untagged file is called, not the library.
        Settings.UseFileNameWhenNoTitle = false;
        // ID3v2.3 has no way to hold several artists: a "/" is part of the name (AC/DC), as Platenkast found.
        Settings.ID3v2_separatev2v3Values = false;
        Settings.OutputStacktracesToConsole = false;
        Settings.DisplayValueSeparator = Separator;
    }

    /// <summary>What ATL puts between the values of a multi-value field.</summary>
    private const char Separator = '\u001f';

    /// <summary>The tags of one file; <see cref="AudioTags.Unreadable"/> when it can't be read as audio.</summary>
    public static AudioTags Read(string path)
    {
        try
        {
            using var stream = Open(path);
            var track = new Track(stream, MimeOf(path));
            if (track.AudioFormat is null || track.AudioFormat.ID < 0 || track.DurationMs <= 0 && track.Bitrate <= 0)
                return new AudioTags { Unreadable = true };
            var extra = track.AdditionalFields ?? new Dictionary<string, string>();
            return new AudioTags
            {
                Title = Clean(track.Title),
                Artists = Values(track.Artist),
                Album = Clean(track.Album),
                AlbumArtists = Values(track.AlbumArtist),
                SortArtist = Clean(track.SortArtist),
                SortAlbumArtist = Clean(track.SortAlbumArtist),
                Track = track.TrackNumber is > 0 and var t ? t : null,
                Disc = track.DiscNumber is > 0 and var d ? d : null,
                Year = track.Year is > 0 and < 10000 and var y ? y : null,
                Genres = Values(track.Genre),
                Compilation = new[] { "TCMP", "COMPILATION", "cpil", "WM/IsCompilation" }
                    .Any(k => extra.TryGetValue(k, out var v) && v.Trim() is "1" or "true" or "True"),
                DurationMs = (long)Math.Round(track.DurationMs),
                Bitrate = track.Bitrate > 0 ? track.Bitrate * 1000L : null,
                SampleRate = track.SampleRate > 0 ? (int)track.SampleRate : null,
                Channels = track.ChannelsArrangement?.NbChannels is > 0 and var c ? c : null,
                Codec = CodecOf(path, track),
                HasPicture = track.EmbeddedPictures.Count > 0,
                TrackGain = TrackGainOf(extra),
                TrackPeak = Number(Field(extra, "REPLAYGAIN_TRACK_PEAK")) is > 0 and < 100 and var peak ? peak : null,
            };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // ATL throws all kinds of things at broken files; the file is still listed under its name.
            return new AudioTags { Unreadable = true };
        }
    }

    /// <summary>The file's cover (the front cover, else the first picture), or null when it has none.</summary>
    public static byte[]? ReadPicture(string path)
    {
        try
        {
            using var stream = Open(path);
            var track = new Track(stream, MimeOf(path));
            var pictures = track.EmbeddedPictures;
            var picture = pictures.FirstOrDefault(p => p.PicType == PictureInfo.PIC_TYPE.Front) ?? pictures.FirstOrDefault();
            return picture?.PictureData is { Length: > 0 } data ? data : null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>
    /// The lyrics in a file's tags (ID3's USLT and SYLT, Vorbis and MP4 lyrics fields), read when asked for, never in a
    /// scan: synced ones when there are any (plain lyrics that are really LRC count), else plain text. Null when there are none.
    /// </summary>
    public static FileLyrics? ReadLyrics(string path)
    {
        try
        {
            using var stream = Open(path);
            var track = new Track(stream, MimeOf(path));
            string? plain = null;
            foreach (var info in track.Lyrics ?? [])
            {
                if (info.SynchronizedLyrics is { Count: > 0 } phrases)
                {
                    var lines = phrases.Select(p => new LyricLine(Math.Max(0, p.TimestampStart), p.Text?.Trim() ?? ""))
                        .OrderBy(l => l.StartMs).ToList();
                    if (lines.Any(l => l.Text.Length > 0)) return new FileLyrics(lines, LrcParser.ToPlain(lines));
                }
                var text = info.UnsynchronizedLyrics?.Replace("\r\n", "\n").Trim('\0', ' ', '\n', '\r');
                if (string.IsNullOrWhiteSpace(text)) continue;
                if (LrcParser.IsLrc(text) && LrcParser.Parse(text) is { Count: > 0 } parsed) return new FileLyrics(parsed, LrcParser.ToPlain(parsed));
                plain ??= text;
            }
            return plain is null ? null : new FileLyrics(null, plain);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    private static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096);

    /// <summary>The media type of an audio file by its extension: what the browser is told, and what ATL reads it as.</summary>
    public static string MimeOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".mp3" => "audio/mpeg",
        ".flac" => "audio/flac",
        ".m4a" or ".m4b" or ".mp4" or ".alac" => "audio/mp4",
        ".aac" => "audio/aac",
        ".ogg" or ".oga" => "audio/ogg",
        ".opus" => "audio/ogg",
        ".wav" => "audio/wav",
        ".wma" => "audio/x-ms-wma",
        ".aif" or ".aiff" => "audio/aiff",
        ".ape" => "audio/x-ape",
        ".wv" => "audio/x-wavpack",
        _ => "application/octet-stream",
    };

    private static string? CodecOf(string path, Track track)
    {
        var lossless = track.CodecFamily == ATL.AudioData.AudioDataIOFactory.CF_LOSSLESS;
        var format = track.AudioFormat.ShortName ?? "";
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".mp3" => "mp3",
            ".flac" => "flac",
            ".m4a" or ".m4b" or ".mp4" or ".alac" => lossless ? "alac" : "aac",
            ".aac" => "aac",
            ".opus" => "opus",
            ".ogg" or ".oga" => format.Contains("opus", StringComparison.OrdinalIgnoreCase) ? "opus"
                : format.Contains("flac", StringComparison.OrdinalIgnoreCase) ? "flac" : "vorbis",
            ".wma" => lossless ? "wmalossless" : "wmav2",
            ".wav" or ".aif" or ".aiff" => "pcm",
            ".ape" => "ape",
            ".wv" => "wavpack",
            _ => null,
        };
    }

    /// <summary>
    /// The ReplayGain track gain: REPLAYGAIN_TRACK_GAIN ("-7.85 dB") in ID3's TXXX, Vorbis comments, APE and MP4's
    /// iTunes fields, else Opus's R128_TRACK_GAIN (Q7.8 to −23 LUFS, so 5 dB more to ReplayGain's −18).
    /// </summary>
    private static double? TrackGainOf(IDictionary<string, string> extra)
    {
        if (Number(Field(extra, "REPLAYGAIN_TRACK_GAIN")) is { } gain && Math.Abs(gain) < 60) return gain;
        if (int.TryParse(Field(extra, "R128_TRACK_GAIN")?.Trim(), System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out var q78))
            return Math.Round(q78 / 256.0 + 5, 2);
        return null;
    }

    /// <summary>A field by its name, whatever its case and format prefix ("----:com.apple.iTunes:replaygain_track_gain").</summary>
    private static string? Field(IDictionary<string, string> extra, string name)
    {
        foreach (var (key, value) in extra)
        {
            var colon = key.LastIndexOf(':');
            if (key.AsSpan(colon + 1).Equals(name, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(value)) return value;
        }
        return null;
    }

    /// <summary>The number a field starts with ("-7.85 dB", "+1,2 dB", "0.988"), or null.</summary>
    private static double? Number(string? value)
    {
        if (value is null) return null;
        var text = value.Trim().Replace(',', '.');
        var end = 0;
        while (end < text.Length && (char.IsDigit(text[end]) || text[end] is '.' or '-' or '+')) end++;
        return double.TryParse(text.AsSpan(0, end), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture,
            out var n) && double.IsFinite(n) ? n : null;
    }

    private static string? Clean(string? value)
    {
        var trimmed = value?.Replace(Separator, ';').Trim().TrimEnd('\0').Trim();
        return string.IsNullOrWhiteSpace(trimmed) ? null : trimmed;
    }

    private static List<string> Values(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? []
            : value.Split(Separator).Select(v => v.Trim().TrimEnd('\0').Trim()).Where(v => v.Length > 0).Distinct().ToList();
}
