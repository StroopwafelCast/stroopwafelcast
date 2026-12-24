using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using StroopwafelCast.Core.IO;

namespace StroopwafelCast.Core.Probing;

/// <summary>
/// Finds ffmpeg, ffprobe and vainfo: the configured folder (portable jellyfin-ffmpeg in dev, the image's .deb) first, then the
/// folder that ships next to the app (the Windows package's <c>ffmpeg\</c>), then PATH. <c>.exe</c> on Windows.
/// </summary>
public sealed class FfmpegLocator(string? ffmpegDir, string? besideApp = null)
{
    private readonly Lazy<string?> _ffprobe = new(() => Find(ffmpegDir, besideApp, "ffprobe"));
    private readonly Lazy<string?> _ffmpeg = new(() => Find(ffmpegDir, besideApp, "ffmpeg"));
    private readonly Lazy<string?> _version = new(() => ReadVersion(Find(ffmpegDir, besideApp, "ffprobe")));

    private readonly Lazy<string?> _vainfo = new(() => Find(ffmpegDir, besideApp, "vainfo"));

    public string? FfprobePath => _ffprobe.Value;
    public string? FfmpegPath => _ffmpeg.Value;

    /// <summary>vainfo: in the image next to ffmpeg (jellyfin-ffmpeg's .deb), else on PATH; null without it (VAAPI decodes nothing then).</summary>
    public string? VainfoPath => _vainfo.Value;

    /// <summary>"8.1.3-Jellyfin", or null when ffprobe is missing.</summary>
    public string? Version => _version.Value;

    /// <summary>
    /// The AAC encoder to use where the sound matters: Fraunhofer's when this ffmpeg has it (jellyfin-ffmpeg does), else ffmpeg's own,
    /// which adds clearly more noise at the same bitrate.
    /// </summary>
    public string AacEncoder => _aac.Value;

    private readonly Lazy<string> _aac = new(() => HasFraunhofer(Find(ffmpegDir, besideApp, "ffmpeg")) ? "libfdk_aac" : "aac");

    private static bool HasFraunhofer(string? ffmpeg)
    {
        if (ffmpeg is null) return false;
        try
        {
            using var process = Process.Start(new ProcessStartInfo(ffmpeg, ["-hide_banner", "-v", "quiet", "-encoders"])
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            }.Utf8());
            return process is not null && process.StandardOutput.ReadToEnd().Contains(" libfdk_aac ", StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            return false;
        }
    }

    private static string? Find(string? dir, string? besideApp, string name)
    {
        if (OperatingSystem.IsWindows()) name += ".exe";
        var path = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        foreach (var folder in new[] { dir, besideApp }.Concat(path))
        {
            if (string.IsNullOrWhiteSpace(folder)) continue;
            var candidate = Path.Combine(folder, name);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static string? ReadVersion(string? ffprobe)
    {
        if (ffprobe is null) return null;
        try
        {
            using var process = Process.Start(new ProcessStartInfo(ffprobe, ["-version"])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            }.Utf8());
            if (process is null) return null;
            var firstLine = process.StandardOutput.ReadLine() ?? "";
            if (!process.WaitForExit(5000)) process.Kill(entireProcessTree: true);
            // "ffprobe version 8.1.3-Jellyfin Copyright (c) ..."
            var parts = firstLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return parts.Length >= 3 && parts[1] == "version" ? parts[2] : "unknown";
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            return null;
        }
    }
}

public sealed record ProbeStream(
    int Index,
    string Type,
    string? Codec,
    string? Profile,
    string? Language,
    string? Title,
    bool Default,
    bool Forced,
    int? Channels,
    string? ChannelLayout,
    int? Width,
    int? Height,
    int? BitDepth,
    string? PixelFormat,
    string? ColorTransfer,
    // Probe version 2 (M4); rows probed earlier read these as null (see MediaFile.ProbeVersion).
    int? Level = null,
    double? FrameRate = null,
    string? CodecTag = null,
    int? DvProfile = null,
    // Probe version 3 (M6, for transcoding): "progressive", "tt"…, or "unknown" (AVI, TS); "64:45"; clockwise degrees
    // the picture must be turned for display (0, 90, 180, 270).
    string? FieldOrder = null,
    string? SampleAspectRatio = null,
    int? Rotation = null,
    // Probe version 4: frames of reordering delay (ffprobe's has_b_frames, ffmpeg's codecpar video_delay); above 0
    // with B-frames. ffmpeg seeks earlier when a stream has it (see Remuxer.Arguments).
    int? VideoDelay = null);

/// <summary>A chapter as ffprobe reports it: absolute seconds (like every ffprobe time) and its title, if any.</summary>
public sealed record ProbeChapter(double Start, double End, string? Title);

/// <param name="StartTime">The file's own start time in seconds (ffprobe times are absolute; ffmpeg's -ss is relative to this).</param>
/// <param name="Chapters">Probe version 5: the file's chapters (Matroska, MP4), in ffprobe's order.</param>
public sealed record ProbeResult(string? FormatName, long? DurationTicks, long? Bitrate, IReadOnlyList<ProbeStream> Streams, double? StartTime = null,
    IReadOnlyList<ProbeChapter>? Chapters = null)
{
    /// <summary>The main video stream (cover art stored as a picture stream is skipped).</summary>
    public ProbeStream? Video => Streams.FirstOrDefault(s => s.Type == "video");

    /// <summary>The audio track a browser plays by default: the default-flagged one, else the first.</summary>
    public ProbeStream? DefaultAudio =>
        Streams.FirstOrDefault(s => s.Type == "audio" && s.Default) ?? Streams.FirstOrDefault(s => s.Type == "audio");
}

public sealed class ProbeException(string message) : Exception(message);

/// <summary>Runs ffprobe on one file (no shell; paths with ; &amp; ？ are safe) and parses its JSON.</summary>
public sealed class FfprobeService(FfmpegLocator locator)
{
    /// <summary>What a probe records; files probed with an older version are probed again before they're played.</summary>
    public const int CurrentVersion = 5;

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    public bool IsAvailable => locator.FfprobePath is not null;

    public async Task<ProbeResult> ProbeAsync(string path, CancellationToken ct)
    {
        var ffprobe = locator.FfprobePath ?? throw new ProbeException("ffprobe not found.");
        var psi = new ProcessStartInfo(ffprobe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in new[] { "-v", "error", "-print_format", "json", "-show_format", "-show_streams", "-show_chapters" })
            psi.ArgumentList.Add(arg);
        psi.ArgumentList.Add(Path.GetFullPath(path)); // absolute, so a name starting with '-' is never an option

        using var process = Process.Start(psi.Utf8()) ?? throw new ProbeException("Could not start ffprobe.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            var json = await stdout;
            var errors = await stderr;
            if (process.ExitCode != 0)
                throw new ProbeException(FirstLine(errors) ?? $"ffprobe exited with code {process.ExitCode}.");
            return Parse(json);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            if (ct.IsCancellationRequested) throw;
            throw new ProbeException($"ffprobe took longer than {Timeout.TotalSeconds:0} s.");
        }
    }

    /// <summary>
    /// Probes a stream that has no file of its own (a Blu-ray's film): fed to ffprobe until it has seen enough to know every
    /// track. Its sound starts up to a second after its picture, which is 10 MB of an Ultra HD disc.
    /// </summary>
    public async Task<ProbeResult> ProbePipeAsync(Stream input, string format, CancellationToken ct)
    {
        var ffprobe = locator.FfprobePath ?? throw new ProbeException("ffprobe not found.");
        var psi = new ProcessStartInfo(ffprobe,
            ["-v", "error", "-analyzeduration", "5000000", "-probesize", "64000000", "-print_format", "json", "-show_format", "-show_streams",
             "-f", format, "-i", "pipe:0"])
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
        };
        using var process = Process.Start(psi.Utf8()) ?? throw new ProbeException("Could not start ffprobe.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
        var feed = FeedAsync(input, process, timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            var json = await stdout;
            var errors = await stderr;
            await feed;
            // Cut off in the middle, so its messages about damage mean nothing as long as it found streams.
            var result = process.ExitCode == 0 ? Parse(json) : null;
            return result is { Streams.Count: > 0 } ? result : throw new ProbeException(FirstLine(errors) ?? "ffprobe found no streams.");
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            if (ct.IsCancellationRequested) throw;
            throw new ProbeException($"ffprobe took longer than {Timeout.TotalSeconds:0} s.");
        }
    }

    /// <summary>Most of a pipe ffprobe is given: more than its probe size, so the end never comes before it's done.</summary>
    private const long MaxFeed = 80_000_000;

    private static async Task FeedAsync(Stream input, Process process, CancellationToken ct)
    {
        await Task.Yield();
        var buffer = new byte[256 * 1024];
        try
        {
            for (long fed = 0; fed < MaxFeed && !ct.IsCancellationRequested;)
            {
                var n = input.Read(buffer);
                if (n == 0) break;
                fed += n;
                try
                {
                    await process.StandardInput.BaseStream.WriteAsync(buffer.AsMemory(0, n), ct);
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException)
                {
                    return; // it has seen enough and left
                }
            }
        }
        finally
        {
            try { process.StandardInput.Close(); } catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
        }
    }

    private static string? FirstLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();

    public static ProbeResult Parse(string json)
    {
        var doc = JsonSerializer.Deserialize(json, FfprobeJsonContext.Default.FfprobeOutput) ?? throw new ProbeException("Empty ffprobe output.");
        var streams = new List<ProbeStream>();
        foreach (var s in doc.Streams ?? [])
        {
            if (s.Disposition?.AttachedPic == 1) continue; // embedded cover art
            var type = s.CodecType ?? "unknown";
            int? bitDepth = Int(s.BitsPerRawSample) ?? (s.PixFmt?.Contains("p10", StringComparison.Ordinal) == true ? 10
                : s.PixFmt?.Contains("p12", StringComparison.Ordinal) == true ? 12
                : type == "video" && s.PixFmt is not null ? 8 : null);
            streams.Add(new ProbeStream(s.Index, type, s.CodecName, s.Profile,
                s.Tags?.GetValueOrDefault("language"), s.Tags?.GetValueOrDefault("title"),
                s.Disposition?.Default == 1, s.Disposition?.Forced == 1,
                s.Channels, s.ChannelLayout, s.Width, s.Height, type == "video" ? bitDepth : null, s.PixFmt, s.ColorTransfer,
                s.Level is > 0 ? s.Level : null,
                type == "video" ? Rate(s.AvgFrameRate) ?? Rate(s.RFrameRate) : null,
                s.CodecTagString is { Length: > 0 } tag && !tag.StartsWith('[') ? tag : null,
                s.SideDataList?.FirstOrDefault(d => d.DvProfile is not null)?.DvProfile,
                type == "video" ? s.FieldOrder : null,
                type == "video" && s.SampleAspectRatio is { } sar && sar != "0:1" ? sar : null,
                type == "video" ? Rotation(s.SideDataList) : null,
                type == "video" ? s.HasBFrames : null));
        }
        var duration = Double(doc.Format?.Duration);
        var chapters = (doc.Chapters ?? [])
            .Select(c => (Start: Double(c.StartTime), End: Double(c.EndTime), Title: c.Tags?.GetValueOrDefault("title")))
            .Where(c => c.Start is not null)
            .Select(c => new ProbeChapter(c.Start!.Value, c.End ?? c.Start!.Value, string.IsNullOrWhiteSpace(c.Title) ? null : c.Title.Trim()))
            .ToList();
        return new ProbeResult(doc.Format?.FormatName,
            duration is { } d ? (long)Math.Round(d * TimeSpan.TicksPerSecond) : null,
            Long(doc.Format?.BitRate), streams, Double(doc.Format?.StartTime), chapters);
    }

    /// <summary>
    /// The Display Matrix's rotation as clockwise degrees to turn the picture for display: ffprobe reports the matrix's
    /// counter-clockwise angle (a phone video shot upright says -90, meaning turn it 90° clockwise).
    /// </summary>
    private static int? Rotation(List<FfprobeSideData>? sideData)
    {
        if (sideData?.FirstOrDefault(d => d.Rotation is not null) is not { Rotation: { } rotation }) return null;
        var clockwise = ((-(int)Math.Round(rotation / 90.0) * 90) % 360 + 360) % 360;
        return clockwise == 0 ? null : clockwise;
    }

    /// <summary>"24000/1001" → 23.976; "0/0" → null.</summary>
    private static double? Rate(string? s)
    {
        if (s is null) return null;
        var parts = s.Split('/');
        if (parts.Length != 2 || Double(parts[0]) is not { } n || Double(parts[1]) is not { } d || d == 0 || n == 0) return null;
        return Math.Round(n / d, 3);
    }

    private static int? Int(string? s) => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;
    private static long? Long(string? s) => long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;
    private static double? Double(string? s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
}

internal sealed class FfprobeOutput
{
    [JsonPropertyName("streams")] public List<FfprobeStream>? Streams { get; set; }
    [JsonPropertyName("format")] public FfprobeFormat? Format { get; set; }
    [JsonPropertyName("chapters")] public List<FfprobeChapter>? Chapters { get; set; }
}

/// <summary>Only the times and the title: the <c>id</c> is a 64-bit number in Matroska and isn't needed.</summary>
internal sealed class FfprobeChapter
{
    [JsonPropertyName("start_time")] public string? StartTime { get; set; }
    [JsonPropertyName("end_time")] public string? EndTime { get; set; }
    [JsonPropertyName("tags")] public Dictionary<string, string>? Tags { get; set; }
}

internal sealed class FfprobeStream
{
    [JsonPropertyName("index")] public int Index { get; set; }
    [JsonPropertyName("codec_type")] public string? CodecType { get; set; }
    [JsonPropertyName("codec_name")] public string? CodecName { get; set; }
    [JsonPropertyName("profile")] public string? Profile { get; set; }
    [JsonPropertyName("width")] public int? Width { get; set; }
    [JsonPropertyName("height")] public int? Height { get; set; }
    [JsonPropertyName("pix_fmt")] public string? PixFmt { get; set; }
    [JsonPropertyName("bits_per_raw_sample")] public string? BitsPerRawSample { get; set; }
    [JsonPropertyName("color_transfer")] public string? ColorTransfer { get; set; }
    [JsonPropertyName("channels")] public int? Channels { get; set; }
    [JsonPropertyName("channel_layout")] public string? ChannelLayout { get; set; }
    [JsonPropertyName("level")] public int? Level { get; set; }
    [JsonPropertyName("avg_frame_rate")] public string? AvgFrameRate { get; set; }
    [JsonPropertyName("r_frame_rate")] public string? RFrameRate { get; set; }
    [JsonPropertyName("codec_tag_string")] public string? CodecTagString { get; set; }
    [JsonPropertyName("side_data_list")] public List<FfprobeSideData>? SideDataList { get; set; }
    [JsonPropertyName("field_order")] public string? FieldOrder { get; set; }
    [JsonPropertyName("sample_aspect_ratio")] public string? SampleAspectRatio { get; set; }
    [JsonPropertyName("has_b_frames")] public int? HasBFrames { get; set; }
    [JsonPropertyName("disposition")] public FfprobeDisposition? Disposition { get; set; }
    [JsonPropertyName("tags")] public Dictionary<string, string>? Tags { get; set; }
}

internal sealed class FfprobeDisposition
{
    [JsonPropertyName("default")] public int Default { get; set; }
    [JsonPropertyName("forced")] public int Forced { get; set; }
    [JsonPropertyName("attached_pic")] public int AttachedPic { get; set; }
}

internal sealed class FfprobeSideData
{
    [JsonPropertyName("dv_profile")] public int? DvProfile { get; set; }
    [JsonPropertyName("rotation")] public double? Rotation { get; set; }
}

internal sealed class FfprobeFormat
{
    [JsonPropertyName("format_name")] public string? FormatName { get; set; }
    [JsonPropertyName("start_time")] public string? StartTime { get; set; }
    [JsonPropertyName("duration")] public string? Duration { get; set; }
    [JsonPropertyName("bit_rate")] public string? BitRate { get; set; }
}

[JsonSerializable(typeof(FfprobeOutput))]
[JsonSourceGenerationOptions(NumberHandling = JsonNumberHandling.AllowReadingFromString)]
internal sealed partial class FfprobeJsonContext : JsonSerializerContext;
