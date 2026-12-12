using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.IO;
using StroopwafelCast.Core.Probing;

namespace StroopwafelCast.Core.Playback;

/// <summary>A download's predicted size at one Quality size (1440, 1080, 720 or 480).</summary>
public sealed record DownloadSize(int Height, long Bytes);

/// <summary>
/// What a file is made of, for predicting a download's size: its length and size, its video and audio streams, and the
/// bitrate of each stream that says (bits per second by stream index: an MP4's own, or a Matroska file's BPS tag).
/// </summary>
public sealed record SizeInputs(
    double Duration, long FileBytes, ProbeStream? Video, IReadOnlyList<ProbeStream> Audio, IReadOnlyDictionary<int, long> Rates);

/// <summary>
/// Predicts how big a download comes out (docs/downloads.md, "Sizes"): the audio by its tracks (a copied track keeps its
/// bitrate, a converted one gets the AAC rate), the video copied as it is or transcoded. A transcode starts from the
/// source's own bitrate, scaled by how much more H.264 needs than the source's codec and by the share of the pixels
/// left, at most what a constant-quality encode of that size usually takes, and is then corrected by how the last
/// conversions on this server came out against their predictions (per encoder and source codec), kept in data/.
/// </summary>
public sealed class DownloadSizes(FfmpegLocator locator, StroopwafelCastPaths paths, ILogger<DownloadSizes> logger)
{
    /// <summary>The ratios kept per encoder and source codec, the newest last.</summary>
    public const int Kept = 20;

    /// <summary>Ratios needed before they correct a prediction.</summary>
    public const int Enough = 3;

    /// <summary>The MP4 boxes around the streams (fragment headers, the index gap): about 1%.</summary>
    public const double Overhead = 1.01;

    private readonly string _file = Path.Combine(paths.DataDir, "download-sizes.json");
    private readonly ConcurrentDictionary<string, IReadOnlyDictionary<int, long>> _rates = new();
    private readonly Lock _lock = new();
    private Dictionary<string, List<double>>? _ratios;

    /// <summary>
    /// The bits H.264 needs for a picture as good as this codec's, per bit of the source: a modern codec packs more in
    /// each bit, an old one less.
    /// </summary>
    public static double CodecFactor(string? codec) => codec switch
    {
        "h264" => 1.0,
        "hevc" => 1.6,
        "av1" => 1.9,
        "vp9" => 1.5,
        "vp8" => 1.0,
        "vc1" or "wmv3" => 0.8,
        "mpeg4" or "msmpeg4v3" => 0.75,
        "mpeg2video" or "mpeg1video" => 0.5,
        _ => 1.0,
    };

    /// <summary>
    /// What a constant-quality H.264 encode of a film usually takes at this size, in kbit/s: 4 Mbit/s at 1080p and 24
    /// frames, less than in proportion for smaller pictures (their pixels carry more detail each).
    /// </summary>
    public static double TypicalKbps(int width, int height, double frameRate) =>
        4000 * Math.Pow(width * (double)height / (1920 * 1080), 0.75) * (Math.Clamp(frameRate, 10, 120) / 24);

    /// <summary>An audio track's bitrate when the file doesn't say: what such tracks usually have.</summary>
    public static long TypicalAudioBps(ProbeStream audio)
    {
        var channels = audio.Channels is > 0 ? audio.Channels.Value : 2;
        var many = channels > 2;
        return 1000L * (audio.Codec switch
        {
            "aac" => many ? 384 : 160,
            "ac3" => many ? 448 : 192,
            "eac3" => many ? 640 : 256,
            "dts" => audio.Profile?.Contains("MA", StringComparison.Ordinal) == true ? 3500 : many ? 1509 : 768,
            "truehd" => 3500,
            "flac" => 450 * channels,
            "opus" => 48 * channels,
            "vorbis" => 64 * channels,
            "mp3" or "mp2" => 192,
            var c when c?.StartsWith("pcm_", StringComparison.Ordinal) == true => 48 * 16 * channels,
            _ => many ? 448 : 192,
        });
    }

    /// <summary>What a converted track becomes (Remuxer: 128k mono, else 192k stereo).</summary>
    public static long AacBps(ProbeStream audio) => audio.Channels == 1 ? 128_000 : 192_000;

    /// <summary>The audio's bytes in the download: each track copied at its bitrate, or converted to AAC.</summary>
    public static long AudioBytes(SizeInputs file, Func<ProbeStream, bool> converts) =>
        (long)(file.Audio.Sum(a => converts(a) ? AacBps(a) : file.Rates.GetValueOrDefault(a.Index, TypicalAudioBps(a))) * file.Duration / 8);

    /// <summary>The source's video bitrate: its own, else what the file's size leaves after its audio.</summary>
    public static long SourceVideoBps(SizeInputs file)
    {
        if (file.Video is { } v && file.Rates.TryGetValue(v.Index, out var own) && own > 0) return own;
        if (file.Duration <= 0) return 0;
        var audio = file.Audio.Sum(a => file.Rates.GetValueOrDefault(a.Index, TypicalAudioBps(a)));
        var total = file.FileBytes * 8 / file.Duration;
        // A file that says less than its audio needs (a wrong duration): at least a tenth of it is picture.
        return (long)Math.Max(total * 0.1, total - audio);
    }

    /// <summary>The picture a transcode makes at a Quality size: as wide as the box allows (on the CPU, at most 1080p).</summary>
    public static (int Width, int Height) OutputSize(ProbeStream video, int height, TranscodeEncoder encoder)
    {
        var (boxWidth, boxHeight) = TranscodePlan.QualityBox(height) ?? throw new ArgumentOutOfRangeException(nameof(height));
        if (encoder == TranscodeEncoder.Cpu)
            (boxWidth, boxHeight) = (Math.Min(boxWidth, TranscodePlan.CpuMaxWidth), Math.Min(boxHeight, TranscodePlan.CpuMaxHeight));
        var (w, h) = TranscodePlan.DisplaySize(video);
        return TranscodePlan.Fit(w, h, boxWidth, boxHeight);
    }

    /// <summary>The transcoded video's bytes before any correction: the source's bitrate scaled, at most the usual.</summary>
    public static double RawVideoBytes(SizeInputs file, int height, TranscodeEncoder encoder)
    {
        var video = file.Video ?? throw new ArgumentException("The file has no video.", nameof(file));
        var (sourceWidth, sourceHeight) = TranscodePlan.DisplaySize(video);
        var (width, outHeight) = OutputSize(video, height, encoder);
        var share = Math.Min(1, width * (double)outHeight / Math.Max(1, sourceWidth * (double)sourceHeight));
        var fromSource = SourceVideoBps(file) * CodecFactor(video.Codec) * Math.Pow(share, 0.75);
        var typical = TypicalKbps(width, outHeight, video.FrameRate ?? 25) * 1000;
        return Math.Min(fromSource, typical) * file.Duration / 8;
    }

    /// <summary>
    /// A download's bytes at a Quality size: the predicted video, corrected and held to the size's bitrate cap, plus
    /// the audio and the MP4's boxes.
    /// </summary>
    public static long Predict(SizeInputs file, int height, TranscodeEncoder encoder, Func<ProbeStream, bool> converts, double correction)
    {
        var (width, outHeight) = OutputSize(file.Video!, height, encoder);
        var cap = TranscodePlan.MaxrateKbps(width, outHeight, height) * 1000.0 * file.Duration / 8;
        var video = Math.Min(cap, RawVideoBytes(file, height, encoder) * correction);
        return (long)((video + AudioBytes(file, converts)) * Overhead);
    }

    /// <summary>A download with the video copied: the source's video, plus the audio and the MP4's boxes.</summary>
    public static long PredictCopy(SizeInputs file, Func<ProbeStream, bool> converts) =>
        (long)((SourceVideoBps(file) * file.Duration / 8 + AudioBytes(file, converts)) * Overhead);

    /// <summary>Whether a download converts this track: one an MP4 can't hold, or one the phone can't play.</summary>
    public static Func<ProbeStream, bool> Converts(IReadOnlyCollection<string>? playable) => a =>
        !DownloadTarget.CanCopy(a.Codec)
        || (playable is not null && !(a.Codec ?? "").StartsWith("pcm_", StringComparison.Ordinal) && !playable.Contains(a.Codec ?? ""));

    private static string Key(TranscodeEncoder encoder, string? codec) =>
        $"{TranscodeCapability.LogName(encoder).ToLowerInvariant()}:{codec ?? "unknown"}";

    /// <summary>
    /// How much the last conversions came out over (above 1) or under their predictions: the median of those from this
    /// codec with this encoder, else of everything this encoder made, else 1.
    /// </summary>
    public double Correction(TranscodeEncoder encoder, string? codec)
    {
        lock (_lock)
        {
            var ratios = Ratios();
            if (ratios.TryGetValue(Key(encoder, codec), out var own) && own.Count >= Enough) return Median(own);
            var prefix = Key(encoder, null)[..^"unknown".Length];
            var all = ratios.Where(r => r.Key.StartsWith(prefix, StringComparison.Ordinal)).SelectMany(r => r.Value).ToList();
            return all.Count >= Enough ? Median(all) : 1;
        }
    }

    /// <summary>A transcode came out at <paramref name="bytes"/>: keeps how that compares with its prediction.</summary>
    public void Learn(SizeInputs file, int height, TranscodeEncoder encoder, Func<ProbeStream, bool> converts, long bytes)
    {
        if (file.Video is null || file.Duration < 60) return;
        var predicted = RawVideoBytes(file, height, encoder);
        var video = bytes / Overhead - AudioBytes(file, converts);
        if (predicted <= 0 || video <= 0) return;
        var ratio = Math.Clamp(video / predicted, 0.1, 10);
        lock (_lock)
        {
            var ratios = Ratios();
            var key = Key(encoder, file.Video.Codec);
            if (!ratios.TryGetValue(key, out var list)) ratios[key] = list = [];
            list.Add(Math.Round(ratio, 4));
            if (list.Count > Kept) list.RemoveRange(0, list.Count - Kept);
            try
            {
                Directory.CreateDirectory(paths.DataDir);
                var temp = _file + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(ratios, DownloadSizesJson.Default.DictionaryStringListDouble));
                File.Move(temp, _file, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning("Could not keep the download size ratios: {Message}", ex.Message);
            }
        }
        logger.LogInformation("A download conversion came out at {Ratio:0.00}× its prediction ({Key})", ratio, Key(encoder, file.Video.Codec));
    }

    private Dictionary<string, List<double>> Ratios()
    {
        if (_ratios is not null) return _ratios;
        try
        {
            if (File.Exists(_file))
                return _ratios = JsonSerializer.Deserialize(File.ReadAllText(_file), DownloadSizesJson.Default.DictionaryStringListDouble) ?? [];
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            logger.LogWarning("Could not read the download size ratios: {Message}", ex.Message);
        }
        return _ratios = [];
    }

    private static double Median(List<double> values)
    {
        var sorted = values.Order().ToList();
        var mid = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
    }

    /// <summary>What a source is made of, its streams' bitrates read once per file version (ffprobe, 0.1 s).</summary>
    public async Task<SizeInputs> InputsAsync(PlaybackSource source, CancellationToken ct)
    {
        var file = source.File;
        var version = FileVersion.Of(file.Id, file.Size, file.ModifiedAt);
        if (!_rates.TryGetValue(version, out var rates))
        {
            rates = source.Disc is null ? await ReadRatesAsync(source.FullPath, ct) : new Dictionary<int, long>();
            _rates[version] = rates;
        }
        return new SizeInputs(source.Duration, file.Size, source.Video, source.Audio.ToList(), rates);
    }

    /// <summary>Each stream's bitrate the file states: an MP4's bit_rate, a Matroska file's BPS tag (mkvmerge writes it).</summary>
    private async Task<IReadOnlyDictionary<int, long>> ReadRatesAsync(string path, CancellationToken ct)
    {
        var ffprobe = locator.FfprobePath;
        if (ffprobe is null || !File.Exists(path)) return new Dictionary<int, long>();
        var psi = new ProcessStartInfo(ffprobe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { "-v", "error", "-print_format", "json", "-show_entries", "stream=index,bit_rate:stream_tags=BPS,BPS-eng" })
            psi.ArgumentList.Add(arg);
        psi.ArgumentList.Add(Path.GetFullPath(path));
        try
        {
            using var process = Process.Start(psi.Utf8());
            if (process is null) return new Dictionary<int, long>();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            _ = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                if (ct.IsCancellationRequested) throw;
                return new Dictionary<int, long>();
            }
            return process.ExitCode == 0 ? ParseRates(await stdout) : new Dictionary<int, long>();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            return new Dictionary<int, long>();
        }
    }

    /// <summary>ffprobe's streams → bits per second by index (bit_rate, else the BPS tag).</summary>
    public static IReadOnlyDictionary<int, long> ParseRates(string json)
    {
        var rates = new Dictionary<int, long>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("streams", out var streams) || streams.ValueKind != JsonValueKind.Array) return rates;
            foreach (var s in streams.EnumerateArray())
            {
                if (!s.TryGetProperty("index", out var index) || !index.TryGetInt32(out var i)) continue;
                var rate = Number(s, "bit_rate");
                if (rate is null && s.TryGetProperty("tags", out var tags) && tags.ValueKind == JsonValueKind.Object)
                    rate = Number(tags, "BPS") ?? Number(tags, "BPS-eng");
                if (rate is > 0) rates[i] = rate.Value;
            }
        }
        catch (JsonException)
        {
        }
        return rates;
    }

    private static long? Number(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
        && long.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;
}

[System.Text.Json.Serialization.JsonSerializable(typeof(Dictionary<string, List<double>>))]
internal sealed partial class DownloadSizesJson : System.Text.Json.Serialization.JsonSerializerContext;
