using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipelines;
using StroopwafelCast.Core.Activity;
using StroopwafelCast.Core.Probing;
using Microsoft.Extensions.Logging;
using StroopwafelCast.Core.IO;

namespace StroopwafelCast.Core.Playback;

/// <summary>
/// What to stream: the source from <paramref name="Start"/> (file-relative seconds; a keyframe when the video is
/// copied, any time when it's transcoded), with this audio track; <paramref name="Transcode"/> re-encodes the video.
/// </summary>
/// <remarks>
/// A disc (<see cref="PlaybackSource.Piped"/>) is piped into ffmpeg from the picture at or before the start that decoding
/// can begin at; <paramref name="DiscSkip"/> is how far past it the start is (a transcode decodes and drops up to there).
/// </remarks>
/// <remarks>
/// <paramref name="Whole"/>: a whole file for a download instead of a stream (<see cref="DownloadConversions"/>): every
/// audio track, no chapters (the app has them from the playback info), a fragmented MP4 written to a file.
/// </remarks>
public sealed record RemuxRequest(PlaybackSource Source, double Start, ProbeStream Audio, bool ConvertAudio, TranscodeRequest? Transcode = null,
    double DiscSkip = 0, WholeFile? Whole = null);

/// <summary>A whole file for a download: its audio tracks (each copied or converted to AAC) and where it's written.</summary>
public sealed record WholeFile(IReadOnlyList<WholeFileTrack> Tracks, string Output);

public sealed record WholeFileTrack(ProbeStream Audio, bool Convert);

public sealed class RemuxException(string message, bool busy = false) : Exception(message)
{
    /// <summary>A stream or transcode slot isn't free (503), as opposed to ffmpeg failing (500).</summary>
    public bool Busy { get; } = busy;
}

/// <summary>
/// Streams a file as fragmented MP4 through ffmpeg: the video copied (remux) or transcoded to H.264 (NVENC, VAAPI or the
/// CPU, see <see cref="TranscodePlan"/>), the audio copied or converted to stereo AAC. One process per stream, sent in
/// one response or, for the player, in parts (<see cref="RemuxProcess.CopyAsync"/>); a request the player abandons
/// ends it. A player sends a session id: a new request for the same session (a seek, another track, another
/// quality) ends the previous process first. A user has at most <see cref="MaxStreamsPerUser"/> streams (one per phone
/// app, and a player that went silent gives up its place), and the server at most
/// <see cref="TranscodeCapability.MaxTranscodes"/> transcodes.
/// </summary>
public sealed class Remuxer(FfmpegLocator locator, TranscodeHardware hardware, TranscodeSlots slots, ActivityTracker activity, ILogger<Remuxer> logger) : IAsyncDisposable
{
    public const int MaxStreamsPerUser = 2;
    private static readonly TimeSpan SlotWait = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan FirstChunkTimeout = TimeSpan.FromSeconds(60);

    /// <summary>
    /// A transcode the player stopped reading (paused) lets go of its GPU session, ~0.4 GB of video memory and its slot
    /// after this; resuming starts a new one (half a second). A copied stream costs little and waits longer.
    /// </summary>
    public static TimeSpan TranscodeIdleTimeout { get; set; } = TimeSpan.FromMinutes(3);

    /// <summary>
    /// A player reports every 15 s while it's open. One silent for longer than this was closed without a word (an app that
    /// was swiped away), or is a hidden tab that's paused: that starts a new stream on play.
    /// </summary>
    public static TimeSpan SilentAfter { get; set; } = TimeSpan.FromSeconds(40);

    private readonly ConcurrentDictionary<string, RemuxProcess> _streams = new();

    public bool IsAvailable => locator.FfmpegPath is not null;

    public int Running => _streams.Count;

    /// <summary>One of this user's streams, by <see cref="RemuxProcess.Id"/> (the player asking for its next part).</summary>
    public RemuxProcess? Find(Guid userId, string id)
    {
        var user = userId.ToString("N") + ":";
        return _streams.FirstOrDefault(s => s.Key.StartsWith(user, StringComparison.Ordinal) && s.Value.Id == id).Value;
    }

    /// <summary>The stream a player session has now (Administration → System → Activity), or null.</summary>
    public RemuxProcess? Of(Guid userId, string session) => _streams.GetValueOrDefault($"{userId:N}:{session}");

    /// <summary>Transcodes running on the server (films and live TV).</summary>
    public int Transcoding => slots.Running;

    /// <summary>
    /// How far before <c>-ss</c> ffmpeg seeks when a stream has B-frames and the container seeks by decode time
    /// (<c>3 * AV_TIME_BASE / 23</c> µs in fftools/ffmpeg_demux.c), so the keyframe it lands on is at or before the start.
    /// </summary>
    private const double SeekStepBack = 0.130434;

    /// <summary>The copy (remux/audio) arguments; transcodes come from <see cref="TranscodePlan.Arguments"/>.</summary>
    public static List<string> Arguments(RemuxRequest r)
    {
        if (r.Source.Disc is not null) throw new RemuxException("A disc is always converted.");
        var video = r.Source.Video ?? throw new RemuxException("The file has no video stream.");
        var args = new List<string> { "-nostdin", "-hide_banner", "-v", "error" };
        if (r.Source.Bluray is not null)
        {
            // Starts at a keyframe already (BlurayStream), and holds only what's asked for.
            args.AddRange([.. BlurayInput(r), "-map", "0:v:0", .. AudioMaps(r, "0:a:0"), "-c:v", "copy"]);
            if (video.Codec == "hevc") args.AddRange(["-tag:v", "hvc1"]);
            AddAudioAndOutput(args, r);
            return args;
        }
        if (r.Start > 0)
        {
            var seek = r.Start + 0.001; // just past the keyframe, so rounding never lands on the one before
            // Matroska seeks by presentation time but doesn't say so, and ffmpeg steps back there too. That landed an MKV
            // stream one keyframe early: the copied video started seconds before the converted audio and the player's
            // clock, so the picture ran behind the sound until the next seek. Asking for that much later lands on the
            // keyframe; the offset puts the clock (and where the converted audio starts) back at the start.
            if (StepsBackBeforeSeeking(r.Source))
                args.AddRange(["-ss", Seconds(seek + SeekStepBack), "-itsoffset", Seconds(SeekStepBack)]);
            else
                args.AddRange(["-ss", Seconds(seek)]);
        }
        args.AddRange(["-i", "file:" + r.Source.FullPath]);
        args.AddRange(["-map", $"0:{video.Index}", .. AudioMaps(r, $"0:{r.Audio.Index}"), "-c:v", "copy"]);
        if (video.Codec == "hevc") args.AddRange(["-tag:v", "hvc1"]);
        AddAudioAndOutput(args, r);
        return args;
    }

    /// <summary>
    /// A Blu-ray's film on stdin. ffmpeg reads ahead until it knows every track (with DTS-HD: until the limit); the sound comes up to a second
    /// after the picture it belongs to, which is 10 MB of an Ultra HD disc.
    /// </summary>
    internal static List<string> BlurayInput(RemuxRequest r) => r.Whole is null
        ? ["-analyzeduration", "1500000", "-probesize", "40000000", "-f", "mpegts", "-i", "pipe:0"]
        : ["-analyzeduration", "30000000", "-probesize", "200000000", "-f", "mpegts", "-i", "pipe:0"];

    /// <summary>
    /// Whether ffmpeg seeks <see cref="SeekStepBack"/> early in a file where that lands on the wrong keyframe: Matroska
    /// with B-frames. MP4 is marked as seeking by presentation time, so ffmpeg doesn't step back; AVI and MPEG-TS seek by
    /// decode time, where stepping back is right.
    /// </summary>
    private static bool StepsBackBeforeSeeking(PlaybackSource source) =>
        source.File.Container is "mkv" or "webm" && source.Streams.Any(s => s.VideoDelay > 0);

    private static string Seconds(double seconds) => seconds.ToString("0.######", CultureInfo.InvariantCulture);

    /// <summary>The audio a stream maps (<paramref name="input"/>, the chosen track), or every track of a whole file.</summary>
    /// <remarks>
    /// A disc's whole title comes through the pipe with every audio stream, in the order ffmpeg finds them: each is mapped
    /// by its MPEG id instead.
    /// </remarks>
    internal static List<string> AudioMaps(RemuxRequest r, string input) =>
        r.Whole is { } whole
            ? [.. whole.Tracks.SelectMany(t => new[] { "-map", r.Source.Disc is { } disc
                ? "0:i:0x" + disc.FfmpegAudioId(t.Audio.Index).ToString("x", CultureInfo.InvariantCulture)
                : r.Source.Bluray is { } bluray ? $"0:a:{bluray.AudioPosition(whole.Tracks.Select(x => x.Audio.Index), t.Audio.Index)}"
                : $"0:{t.Audio.Index}" })]
            : ["-map", input];

    /// <summary>The audio codec and the fragmented-MP4 output, shared by copies and transcodes.</summary>
    internal static void AddAudioAndOutput(List<string> args, RemuxRequest r)
    {
        if (r.Whole is { } whole)
        {
            AddWholeFileAudioAndOutput(args, r, whole);
            return;
        }
        if (r.ConvertAudio)
            args.AddRange(r.Audio.Channels == 1 ? ["-c:a", "aac", "-b:a", "128k", "-ac", "1"] : ["-c:a", "aac", "-b:a", "192k", "-ac", "2"]);
        else args.AddRange(["-c:a", "copy"]);
        // MPEG-TS (a TV recording) carries AAC in ADTS frames, which MP4 only takes through aac_adtstoasc (without it ffmpeg
        // stops at the first packet: "Malformed AAC bitstream"). The filter learns the audio's settings from that first
        // packet, so the header waits for the first fragment (delay_moov): written before it, the header had no audio
        // config and Chrome refused the stream.
        var adts = !r.ConvertAudio && r.Audio.Codec == "aac" && r.Source.File.Container == "ts";
        if (adts) args.AddRange(["-bsf:a", "aac_adtstoasc"]);
        // A Blu-ray's copied AC-3 too says its settings only in its first packet.
        var waits = adts || !r.ConvertAudio && r.Source.Bluray is not null;
        args.AddRange([
            "-sn", "-dn", "-map_metadata", "-1", "-map_chapters", "-1",
            "-max_muxing_queue_size", "4096", "-avoid_negative_ts", "make_zero",
            "-f", "mp4", "-movflags", waits ? "frag_keyframe+empty_moov+default_base_moof+delay_moov" : "frag_keyframe+empty_moov+default_base_moof",
            "-frag_duration", "2000000",
            "pipe:1",
        ]);
    }

    /// <summary>
    /// A download's audio and output: each track copied or converted to AAC (stereo 192k, mono 128k) in the order they
    /// were mapped, track languages kept, a fragmented MP4 written as ffmpeg goes (the app downloads it while it grows, and
    /// writes the seek index into it at the end, docs/downloads.md). No chapters: the
    /// MP4 muxer writes them as a text track, and Media3 can't seek in a file with one (the app has them anyway).
    /// Copied AAC from MPEG-TS goes through aac_adtstoasc, as for streams, per track.
    /// </summary>
    private static void AddWholeFileAudioAndOutput(List<string> args, RemuxRequest r, WholeFile whole)
    {
        var ts = r.Source.File.Container == "ts";
        for (var i = 0; i < whole.Tracks.Count; i++)
        {
            var (audio, convert) = (whole.Tracks[i].Audio, whole.Tracks[i].Convert);
            var n = i.ToString(CultureInfo.InvariantCulture);
            if (convert)
                args.AddRange(audio.Channels == 1
                    ? [$"-c:a:{n}", "aac", $"-b:a:{n}", "128k", $"-ac:a:{n}", "1"]
                    : [$"-c:a:{n}", "aac", $"-b:a:{n}", "192k", $"-ac:a:{n}", "2"]);
            else
            {
                args.AddRange([$"-c:a:{n}", "copy"]);
                if (ts && audio.Codec == "aac") args.AddRange([$"-bsf:a:{n}", "aac_adtstoasc"]);
            }
            // A disc's pipe carries no languages: the disc's own (two letters there, three in an MP4), for the player's list.
            if (r.Source.Piped && Languages.FromCode(audio.Language) is { } language)
                args.AddRange([$"-metadata:s:a:{n}", $"language={language.Code}"]);
        }
        args.AddRange([
            // Only the file's own tags go: "-map_metadata -1" took the tracks' languages too, which the player lists.
            "-sn", "-dn", "-map_metadata:g", "-1", "-map_chapters", "-1",
            "-max_muxing_queue_size", "4096", "-avoid_negative_ts", "make_zero",
            // Fragments that each start on a keyframe (the app's index says so), written as ffmpeg goes, so the app downloads
            // the file while it grows. The header waits for the first fragment: copied AC-3, and ADTS audio from MPEG-TS,
            // only say their settings in their first packets (nothing waits for a download's first bytes).
            "-f", "mp4", "-movflags", "frag_keyframe+empty_moov+default_base_moof+delay_moov",
            "-progress", "pipe:2", "-stats_period", "2",
            "file:" + whole.Output,
        ]);
    }

    /// <summary>
    /// Starts ffmpeg and waits for its first bytes, so a file it can't handle fails here (with its message). A GPU
    /// transcode that fails before its first byte for another reason than a full GPU is tried once more on the CPU.
    /// </summary>
    /// <param name="app">Which phone app asks, or null for a browser. An app plays one thing, so its other streams end.</param>
    public async Task<RemuxProcess> StartAsync(RemuxRequest request, Guid userId, string session, string? app, CancellationToken ct)
    {
        var ffmpeg = locator.FfmpegPath ?? throw new RemuxException("ffmpeg isn't available.");
        if (request.Source.Piped)
        {
            // Where the pipe will start: the picture at or before the start (a few reads).
            try
            {
                var (probe, startTime) = request.Source.OpenPipe(request);
                await probe.DisposeAsync();
                request = request with { DiscSkip = Math.Max(0, request.Start - startTime) };
            }
            catch (Exception ex) when (ex is Discs.DvdException or IOException)
            {
                throw new RemuxException($"The disc couldn't be read: {ex.Message}");
            }
        }
        var user = userId.ToString("N");
        var key = $"{user}:{session}";
        if (_streams.TryRemove(key, out var previous)) await previous.DisposeAsync();

        if (app is not null)
            foreach (var (_, left) in _streams.Where(s => s.Value.App == app)) await left.StopAsync("the app started another stream");

        var waitUntil = DateTime.UtcNow + SlotWait;
        while (_streams.Where(s => s.Key.StartsWith(user, StringComparison.Ordinal)).ToList() is { Count: >= MaxStreamsPerUser } playing)
        {
            var (silent, quiet) = playing.Select(s => (s.Value, For: activity.SilentFor(userId, s.Key[(user.Length + 1)..]) ?? s.Value.Age)).MaxBy(s => s.For);
            if (quiet > SilentAfter)
            {
                await silent.StopAsync("its player is gone, and another one started");
                continue;
            }
            if (DateTime.UtcNow > waitUntil) throw new RemuxException("Too many streams are playing.", busy: true);
            await Task.Delay(100, ct);
        }

        if (request.Transcode is null) return await RunAsync(ffmpeg, Arguments(request), request, key, app, null, ct);

        var capability = await hardware.GetAsync(ct);
        var slot = await slots.TakeAsync(capability.MaxTranscodes, ct);
        void Release() => slot.Dispose();
        try
        {
            var args = TranscodePlan.Arguments(request, capability, out var output);
            try
            {
                return await RunAsync(ffmpeg, args, request, key, app, new TranscodeRun(output, Release), ct);
            }
            catch (RemuxException ex) when (!ex.Busy && capability.Encoder != TranscodeEncoder.Cpu && !ct.IsCancellationRequested)
            {
                logger.LogWarning("The GPU couldn't transcode {Path}; trying the CPU", request.Source.File.RelativePath);
                var cpuArgs = TranscodePlan.Arguments(request, capability.OnCpu(), out var cpuOutput);
                return await RunAsync(ffmpeg, cpuArgs, request, key, app, new TranscodeRun(cpuOutput, Release), ct);
            }
        }
        catch
        {
            Release();
            throw;
        }
    }

    private async Task<RemuxProcess> RunAsync(string ffmpeg, List<string> args, RemuxRequest request, string key, string? app, TranscodeRun? transcode, CancellationToken ct)
    {
        var piped = request.Source.Piped;
        var psi = new ProcessStartInfo(ffmpeg)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = piped, UseShellExecute = false,
            CreateNoWindow = true,
        };
        if (transcode is not null) args.InsertRange(args.IndexOf("pipe:1"), ["-progress", "pipe:2", "-stats_period", "5"]);
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        var process = Process.Start(psi.Utf8()) ?? throw new RemuxException("Could not start ffmpeg.");
        try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        if (piped) _ = Task.Run(() => PipeAsync(process, request, logger), CancellationToken.None);

        var stream = new RemuxProcess(process, transcode, request.Start)
        {
            IdleTimeout = transcode is null ? RemuxProcess.DefaultIdleTimeout : TranscodeIdleTimeout,
            App = app,
        };
        // Only this stream's entry: a newer one for the same session may already be there.
        stream.OnRemove = () => _streams.TryRemove(new KeyValuePair<string, RemuxProcess>(key, stream));
        _streams[key] = stream;
        try
        {
            using var first = CancellationTokenSource.CreateLinkedTokenSource(ct);
            first.CancelAfter(FirstChunkTimeout);
            await stream.ReadFirstChunkAsync(first.Token);
        }
        catch (Exception ex)
        {
            stream.Quiet = true; // never started: no "stopped" line
            await stream.DisposeAsync();
            if (ex is OperationCanceledException && ct.IsCancellationRequested) throw;
            var message = stream.ErrorTail is { Length: > 0 } tail ? tail : ex.Message;
            logger.LogWarning("ffmpeg couldn't stream {Path}: {Error}", request.Source.File.RelativePath, message);
            if (transcode is not null && IsGpuBusy(message))
                throw new RemuxException("Too many videos are being converted right now. Try again in a moment.", busy: true);
            throw new RemuxException($"ffmpeg couldn't stream this file: {message}");
        }
        if (transcode is not null)
        {
            var o = transcode.Output;
            logger.LogInformation("Transcoding {Path} at {Start}: {Summary}, {Encoder}{Decode}", request.Source.File.RelativePath,
                Clock(request.Start), o.Summary, TranscodeCapability.LogName(o.Encoder),
                o.Encoder != TranscodeEncoder.Cpu && !o.GpuDecode ? " (decoded on the CPU)" : "");
            stream.OnStopped = (elapsed, position, speed, reason) => logger.LogInformation(
                "Stopped transcoding {Path} after {Elapsed}: up to {Position}, {Speed} real time ({Reason})",
                request.Source.File.RelativePath, Clock(elapsed.TotalSeconds), Clock(position), speed is { } x ? $"{x:0.#}×" : "?", reason);
        }
        return stream;
    }

    /// <summary>
    /// Feeds a disc's title or film into ffmpeg's stdin. ffmpeg's own pace holds it back (the player reads ahead only so far, then
    /// ffmpeg stops reading); when ffmpeg goes away the write fails and this ends.
    /// </summary>
    /// <remarks>A whole title for a download (<see cref="RemuxRequest.Whole"/>) comes with every audio stream.</remarks>
    public static async Task PipeAsync(Process process, RemuxRequest request, ILogger logger)
    {
        try
        {
            await using var input = request.Source.OpenPipe(request).Stream;
            await input.CopyToAsync(process.StandardInput.BaseStream, 256 * 1024);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // ffmpeg ended (a seek replaced it, the player left): nothing to do
        }
        catch (Exception ex) when (ex is Discs.DvdException or UnauthorizedAccessException)
        {
            logger.LogWarning("Reading the disc {Path} failed: {Error}", request.Source.File.RelativePath, ex.Message);
        }
        finally
        {
            try { process.StandardInput.Close(); } catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
        }
    }

    /// <summary>NVENC's session limit or a GPU out of memory: busy, not a reason to load the CPU with it.</summary>
    public static bool IsGpuBusy(string error) =>
        error.Contains("OpenEncodeSessionEx failed", StringComparison.Ordinal)
        || error.Contains("incompatible client key", StringComparison.Ordinal)
        || error.Contains("No capable devices found", StringComparison.Ordinal)
        || error.Contains("CUDA_ERROR_OUT_OF_MEMORY", StringComparison.Ordinal);

    private static string Clock(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture) : t.ToString(@"m\:ss", CultureInfo.InvariantCulture);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var stream in _streams.Values) await stream.DisposeAsync();
    }
}

/// <summary>A part was asked for while another request still reads the stream.</summary>
public sealed class PartInProgressException() : Exception("This stream is already being read.");

/// <summary>A transcode's output and how to give its slot back.</summary>
internal sealed record TranscodeRun(TranscodeOutput Output, Action Release);

/// <summary>One running ffmpeg. Disposing kills it (and anything it started) and reaps it.</summary>
public sealed class RemuxProcess : IAsyncDisposable
{
    /// <summary>A write the client hasn't taken for this long (paused for ages, gone without closing) ends a copied stream.</summary>
    public static TimeSpan DefaultIdleTimeout { get; set; } = TimeSpan.FromMinutes(10);

    private static readonly HashSet<string> ProgressKeys =
    [
        "frame", "fps", "bitrate", "total_size", "out_time_us", "out_time_ms", "out_time", "dup_frames", "drop_frames", "speed", "progress",
    ];

    /// <summary>
    /// How much of ffmpeg's output is read ahead of the player (a part is at most 8 MB). With the next part already
    /// here when it's asked for, its download runs at the connection's speed, not at ffmpeg's: a transcode on a small
    /// GPU makes a 480p part at a few times real time, and timing that read a fast connection as a slow one.
    /// </summary>
    public const int ReadAhead = 8 << 20;

    private readonly Process _process;
    private readonly Stream _stdout;
    private readonly Task _stderrPump;
    private readonly Queue<string> _stderr = new();
    /// <summary>ffmpeg's output read ahead (at most <see cref="ReadAhead"/>; ffmpeg waits while it's full).</summary>
    private readonly Pipe _ahead = new(new PipeOptions(
        pauseWriterThreshold: ReadAhead, resumeWriterThreshold: ReadAhead * 3 / 4, minimumSegmentSize: 64 * 1024,
        useSynchronizationContext: false));
    private readonly Task _pump;
    private long _queued;
    private readonly SemaphoreSlim _reading = new(1, 1);
    private readonly TranscodeRun? _transcode;
    private readonly double _start;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private CancellationTokenSource? _betweenParts;
    private int _disposed;
    private double _outTime;
    private double? _speed;
    private string _stopReason = "the player stopped";

    internal RemuxProcess(Process process, TranscodeRun? transcode = null, double start = 0)
    {
        _process = process;
        _transcode = transcode;
        _start = start;
        _stdout = process.StandardOutput.BaseStream;
        // Always drain stderr: a full pipe would stall ffmpeg. Transcodes also report progress there (-progress).
        _stderrPump = Task.Run(async () =>
        {
            while (await process.StandardError.ReadLineAsync() is { } line)
            {
                var eq = line.IndexOf('=');
                if (eq > 0 && ProgressKeys.Contains(line[..eq]) || eq > 0 && line.StartsWith("stream_", StringComparison.Ordinal))
                {
                    ReadProgress(line[..eq], line[(eq + 1)..]);
                    continue;
                }
                lock (_stderr)
                {
                    _stderr.Enqueue(line);
                    if (_stderr.Count > 20) _stderr.Dequeue();
                }
            }
        });
        _pump = Task.Run(PumpAsync);
    }

    /// <summary>Reads ffmpeg's output into <see cref="_ahead"/> until it's full, then waits for the player to take some.</summary>
    private async Task PumpAsync()
    {
        var writer = _ahead.Writer;
        Exception? error = null;
        try
        {
            while (true)
            {
                var read = await _stdout.ReadAsync(writer.GetMemory(64 * 1024));
                if (read == 0) break;
                writer.Advance(read);
                Interlocked.Add(ref _queued, read);
                var flush = await writer.FlushAsync();
                if (flush.IsCompleted || flush.IsCanceled) break; // disposed
            }
        }
        catch (Exception ex)
        {
            error = ex;
        }
        await writer.CompleteAsync(error);
    }

    private void ReadProgress(string key, string value)
    {
        if (key == "out_time_us" && long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var us) && us > 0)
            Volatile.Write(ref _outTime, us / 1_000_000.0);
        else if (key == "speed" && value.EndsWith('x')
            && double.TryParse(value[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var x))
            _speed = x;
    }

    /// <summary>
    /// A write the client hasn't taken for this long, or this long without a request for the next part, ends the stream
    /// (see <see cref="Remuxer.TranscodeIdleTimeout"/>).
    /// </summary>
    public TimeSpan IdleTimeout { get; init; } = DefaultIdleTimeout;

    /// <summary>The phone app it plays in (<see cref="Remuxer.StartAsync"/>), or null.</summary>
    internal string? App { get; init; }

    internal TimeSpan Age => _clock.Elapsed;

    /// <summary>Ends it, with a reason for the log.</summary>
    internal async Task StopAsync(string reason)
    {
        _stopReason = reason;
        await DisposeAsync();
    }

    internal Action? OnRemove { get; set; }

    /// <summary>Called once when a transcode ends: wall time, the file position reached, ffmpeg's speed, why.</summary>
    internal Action<TimeSpan, double, double?, string>? OnStopped { get; set; }

    /// <summary>Set for a process that never started streaming: it gets no "stopped" line.</summary>
    internal bool Quiet { get; set; }

    /// <summary>What a transcode produces (null for copies).</summary>
    public TranscodeOutput? Transcode => _transcode?.Output;

    /// <summary>How fast a transcode runs (× real time, from ffmpeg's progress every 5 s), or null.</summary>
    public double? Speed => _speed;

    public int ProcessId => _process.Id;

    public string ErrorTail
    {
        get
        {
            lock (_stderr) return string.Join(' ', _stderr).Trim();
        }
    }

    /// <summary>Ended before its time (replaced, idle, the server stops), rather than at the end of the film.</summary>
    internal bool Stopped => Volatile.Read(ref _disposed) == 1;

    internal async Task ReadFirstChunkAsync(CancellationToken ct)
    {
        var first = await _ahead.Reader.ReadAsync(ct);
        var empty = first.Buffer.IsEmpty; // only when ffmpeg ended without writing anything
        _ahead.Reader.AdvanceTo(first.Buffer.Start); // kept for the first part
        if (empty)
        {
            await _process.WaitForExitAsync(ct);
            await _stderrPump;
            throw new RemuxException(ErrorTail.Length > 0 ? ErrorTail : $"ffmpeg exited with code {_process.ExitCode}.");
        }
    }

    /// <summary>This stream's id, for the player's requests for its next part (<see cref="Remuxer.Find"/>).</summary>
    public string Id { get; } = Guid.NewGuid().ToString("N");

    /// <summary>ffmpeg is done and everything it wrote has been sent.</summary>
    public bool Ended { get; private set; }

    /// <summary>
    /// Bytes read ahead and waiting to be sent: that much of the next part goes out at the connection's speed (the
    /// player times only those, <c>X-StroopwafelCast-Ready</c>).
    /// </summary>
    public long Ready => Interlocked.Read(ref _queued);

    /// <summary>
    /// Sends up to <paramref name="max"/> bytes: everything (<see cref="long.MaxValue"/>) or the next part. Fewer than asked
    /// means the end. Between parts ffmpeg's output is only read ahead up to <see cref="ReadAhead"/>, then ffmpeg waits
    /// for the player: that is the only backpressure that works in Firefox, whose fetch takes a response as fast as it
    /// comes whatever the page reads. A part not followed by another within <see cref="IdleTimeout"/>, or a write the
    /// player doesn't take for that long (paused for ages, gone without closing), ends the stream.
    /// </summary>
    public async Task<long> CopyAsync(Stream destination, long max, CancellationToken ct)
    {
        if (!_reading.Wait(0)) throw new PartInProgressException();
        try
        {
            if (Volatile.Read(ref _disposed) == 1) throw new ObjectDisposedException(nameof(RemuxProcess));
            _betweenParts?.Dispose(); // disposing never runs its callback
            _betweenParts = null;
            long sent = 0;
            var reader = _ahead.Reader;
            while (sent < max)
            {
                var result = await reader.ReadAsync(ct);
                var buffer = result.Buffer;
                if (buffer.IsEmpty && result.IsCompleted)
                {
                    reader.AdvanceTo(buffer.End);
                    Ended = true;
                    _stopReason = "the end";
                    break;
                }
                var take = buffer.Slice(0, Math.Min(buffer.Length, max - sent));
                long written = 0;
                try
                {
                    foreach (var segment in take)
                    {
                        using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        idle.CancelAfter(IdleTimeout);
                        await destination.WriteAsync(segment, idle.Token);
                        written += segment.Length;
                    }
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    _stopReason = $"paused for over {IdleTimeout.TotalMinutes:0} minutes";
                    throw;
                }
                finally
                {
                    reader.AdvanceTo(buffer.GetPosition(written));
                    Interlocked.Add(ref _queued, -written);
                }
                sent += written;
            }
            if (!Ended && max != long.MaxValue)
            {
                var timer = new CancellationTokenSource();
                timer.Token.Register(() =>
                {
                    if (!_reading.Wait(0)) return; // the next part came just now
                    try
                    {
                        _betweenParts = null; // not disposed from inside its own callback
                        _stopReason = $"no request for {IdleTimeout.TotalMinutes:0} minutes";
                        _ = DisposeAsync().AsTask(); // marked disposed before the next part can start
                    }
                    finally
                    {
                        _reading.Release();
                    }
                });
                timer.CancelAfter(IdleTimeout);
                _betweenParts = timer;
            }
            return sent;
        }
        finally
        {
            _reading.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        _betweenParts?.Dispose();
        OnRemove?.Invoke();
        if (_transcode is not null)
        {
            _transcode.Release();
            if (!Quiet) OnStopped?.Invoke(_clock.Elapsed, _start + Volatile.Read(ref _outTime), _speed, _stopReason);
        }
        try
        {
            if (!_process.HasExited) _process.Kill(entireProcessTree: true);
            using var reap = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await _process.WaitForExitAsync(reap.Token);
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
        }
        _ahead.Writer.CancelPendingFlush(); // a full read-ahead nobody will take
        try
        {
            await _pump.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (TimeoutException)
        {
        }
        _process.Dispose();
    }
}
