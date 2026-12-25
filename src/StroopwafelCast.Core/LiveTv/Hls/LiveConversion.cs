using System.Diagnostics;
using System.Globalization;
using System.Threading.Channels;
using StroopwafelCast.Core.LiveTv.Tuners;
using StroopwafelCast.Core.Playback;
using StroopwafelCast.Core.Probing;
using Microsoft.Extensions.Logging;
using StroopwafelCast.Core.IO;

namespace StroopwafelCast.Core.LiveTv.Hls;

/// <summary>What a conversion's ffmpeg reads.</summary>
public abstract record ConversionInput
{
    /// <summary>
    /// MPEG-TS bytes the owner writes (<see cref="LiveConversion.Write"/>): the first ~1.2 s is probed, then replayed
    /// into ffmpeg's stdin, so nothing is lost. <paramref name="NothingArrived"/> is thrown when nothing came.
    /// </summary>
    public sealed record Piped(Func<Exception> NothingArrived) : ConversionInput;

    /// <summary>
    /// Inputs ffmpeg opens itself (an HLS stream): the options before each <c>-i</c>, then <c>-i</c> and its value.
    /// ffprobe reads <paramref name="ProbeArgs"/> (the first input). <paramref name="AudioMap"/>: the sound comes from
    /// another input (an HLS audio rendition), mapped like this; the picture is the first input's.
    /// </summary>
    public sealed record Opened(IReadOnlyList<string> InputArgs, IReadOnlyList<string> ProbeArgs, string? AudioMap = null) : ConversionInput;
}

/// <summary>The streams a conversion keeps, and ffmpeg's <c>-map</c> for each. <paramref name="Teletext"/>: read for subtitles.</summary>
public sealed record ConversionChoice(ProbeStream Video, ProbeStream Audio, string VideoMap, string AudioMap, TeletextChoice? Teletext = null);

/// <summary>The input's teletext: ffmpeg's <c>-map</c>, and its language (ISO 639-2).</summary>
public sealed record TeletextChoice(string Map, string? Language);

/// <summary>Where conversions live and what they share.</summary>
public sealed record ConversionHost(
    FfmpegLocator Locator,
    TranscodeHardware Hardware,
    TranscodeSlots Slots,
    TimeProvider Time,
    ILogger Logger);

/// <summary>A conversion's settings: the window (minutes of rewind) and the bitrate cap of a transcode.</summary>
public sealed record ConversionSettings(int PauseMinutes, int MaxrateKbps, TimeSpan FirstSegmentTimeout);

/// <summary>A live conversion now, for the admin.</summary>
public sealed record ConversionStatus(DateTime StartedAt, int Viewers, long BytesIn, long BytesOut, string? Summary, bool InputLost, long DiskBytes);

/// <summary>
/// One live channel as our own HLS: one ffmpeg writing 2 s MPEG-TS segments with a sliding window into
/// <see cref="Folder"/>, shared by every viewer (<see cref="HlsStreams{T}"/>). The owner opens the input (a tuner's
/// service, an HTTP MPEG-TS stream, an HLS stream ffmpeg reads itself); this class probes it, picks copy or transcode
/// (<see cref="LiveTranscode"/>: H.264 the browser plays is copied and takes no transcode slot), runs ffmpeg, falls
/// back to the CPU when the GPU can't start, restarts into the same playlist (<c>append_list</c>, a discontinuity)
/// after ffmpeg exits or the input was interrupted, and gives up after 3 failures a minute.
/// </summary>
public abstract class LiveConversion : IHlsStream
{
    private const int ProbeBytes = 3 * 1024 * 1024;
    private static readonly TimeSpan ProbeTime = TimeSpan.FromSeconds(1.2);
    private static readonly TimeSpan ViewerWindow = TimeSpan.FromSeconds(30);

    private readonly ConversionHost _host;
    private readonly ConversionSettings _settings;
    private readonly int _queueItems;
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource _firstSegment = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly List<DateTime> _failures = [];
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly List<byte[]> _probeBuffer = [];
    private Channel<byte[]> _queue;
    private ConversionInput? _input;
    private ConversionChoice? _choice;
    private IDisposable? _slot;
    private HlsFfmpeg? _ffmpeg;
    private TranscodeCapability? _hardware;
    private bool _copy;
    private TeletextChoice? _teletext;
    private bool _teletextTimes; // its own times are usable
    private LiveSubtitles? _subtitles;
    private TranscodeOutput? _output;
    private Task? _stopping;
    private DateTime _startedAt;
    private DateTime? _lostAt;
    private long _bytesIn, _bytesOut, _dropped;
    private volatile bool _probing = true;
    private int _probeSize;

    /// <param name="queueItems">
    /// Chunks waiting for ffmpeg: a tuner writes 188-byte packets and drops when full (it can't wait), an HTTP input
    /// writes up to 64 KB at a time and waits.
    /// </param>
    protected LiveConversion(string folder, string name, ConversionHost host, ConversionSettings settings, int queueItems)
    {
        Folder = folder;
        Name = name;
        _host = host;
        _settings = settings;
        _queueItems = queueItems;
        _queue = NewQueue();
        Viewers = new HlsViewers(Linger, UnusedLinger);
    }

    /// <summary>A stream that has served a segment lingers this long after its last request (background tabs reload once a minute).</summary>
    public static TimeSpan Linger { get; set; } = TimeSpan.FromMinutes(3);

    /// <summary>A stream nobody fetched, or whose viewers all left, stops after this.</summary>
    public static TimeSpan UnusedLinger { get; set; } = TimeSpan.FromSeconds(10);

    public string Folder { get; }
    public string Name { get; }
    public string Prefix { get; } = Guid.NewGuid().ToString("N")[..8];
    public Task FirstSegment => _firstSegment.Task;
    public bool IsEnded => _stop.IsCancellationRequested;
    public HlsViewers Viewers { get; }
    protected ILogger Logger => _host.Logger;
    protected DateTime Now => _host.Time.GetUtcNow().UtcDateTime;
    protected CancellationToken Stopping => _stop.Token;

    /// <summary>The input is interrupted right now (a tuner's signal, an HTTP stream reconnecting).</summary>
    public bool InputIsLost => _lostAt is not null;

    /// <summary>Why the stream stopped (null while it runs): what a recording notes when it had to follow another one.</summary>
    public string? StopReason { get; private set; }

    /// <summary>It transcodes (holds a transcode slot); false while starting and when the picture is copied.</summary>
    public bool Transcodes => _slot is not null;

    /// <summary>The input comes through the app (raw MPEG-TS, a tuner's packets), so <see cref="TapInput"/> sees it all; not when ffmpeg reads a URL.</summary>
    public bool InputPiped => _input is ConversionInput.Piped;

    /// <summary>The channel has teletext, so players get a subtitle track (<see cref="LiveSubtitles"/>); it may stay empty.</summary>
    public bool HasTeletext => _subtitles is not null;

    /// <summary>The channel's teletext has subtitles: known once the first subtitle page came.</summary>
    public bool HasSubtitles => _subtitles is { Seen: true };

    public async Task<string?> TextAsync(string name, CancellationToken ct)
    {
        if (_subtitles is not { } subtitles || _output is not { } output) return null;
        return name switch
        {
            LiveSubtitles.MasterName => subtitles.Master(output),
            LiveSubtitles.PlaylistName => ReadPlaylist() is { } playlist ? LiveSubtitles.Playlist(playlist) : null,
            _ => await subtitles.SegmentAsync(Folder, name, ct),
        };
    }

    private string? ReadPlaylist()
    {
        try
        {
            return SharedFile.ReadAllText(Path.Combine(Folder, HlsFfmpeg.PlaylistName));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private Action<byte[]>[] _taps = [];

    /// <summary>
    /// Hands every chunk of the input to <paramref name="tap"/> as it comes, before conversion (a recording made as
    /// broadcast shares the connection); called on the input's thread, so it must not block. Disposing stops it.
    /// </summary>
    public IDisposable TapInput(Action<byte[]> tap)
    {
        lock (_tapsGate) _taps = [.. _taps, tap];
        return new Untap(this, tap);
    }

    private readonly Lock _tapsGate = new();

    private sealed class Untap(LiveConversion owner, Action<byte[]> tap) : IDisposable
    {
        public void Dispose()
        {
            lock (owner._tapsGate) owner._taps = owner._taps.Where(t => t != tap).ToArray();
        }
    }

    private void Tapped(byte[] chunk)
    {
        foreach (var tap in Volatile.Read(ref _taps)) tap(chunk);
    }

    // ---- What the owner provides ------------------------------------------------------------------------------------

    /// <summary>Opens the input (a tuner, a connection) and says what ffmpeg reads. Throws with the reason to show.</summary>
    protected abstract Task<ConversionInput> OpenAsync(CancellationToken ct);

    /// <summary>Lets go of the input (the tuner, the connection). Called once, when the stream stops.</summary>
    protected abstract ValueTask CloseAsync();

    /// <summary>For the start line in the log: "from Simulated tuner", "from host.example".</summary>
    protected abstract string Origin { get; }

    /// <summary>Checks the probed sample before converting (a tuner: is it encrypted?).</summary>
    protected virtual void CheckSample()
    {
    }

    /// <summary>Errors whose message the player shows as they are; anything else becomes "couldn't be started: …".</summary>
    protected virtual bool IsExpected(Exception ex) => ex is ChannelUnavailableException or RemuxException { Busy: true };

    /// <summary>The input ended for good (checked every 250 ms): the stream stops with this reason.</summary>
    protected virtual string? EndedReason => null;

    /// <summary>The picture and the sound to keep: the first video, the first audio with channels (by stream index).</summary>
    protected virtual ConversionChoice Choose(ProbeResult probe)
    {
        var video = probe.Video ?? throw new ChannelUnavailableException("The stream has no picture this player can use.");
        var audio = probe.Streams.FirstOrDefault(s => s.Type == "audio" && s.Channels > 0) ?? probe.Streams.FirstOrDefault(s => s.Type == "audio")
                    ?? throw new ChannelUnavailableException("The stream has no sound.");
        var teletext = probe.Streams.FirstOrDefault(s => s.Codec == "dvb_teletext");
        return new ConversionChoice(video, audio, $"0:{video.Index}", $"0:{audio.Index}",
            teletext is null ? null : new TeletextChoice($"0:{teletext.Index}", teletext.Language?.Split(',')[0]));
    }

    // ---- Input --------------------------------------------------------------------------------------------------------

    /// <summary>A chunk of MPEG-TS for ffmpeg (the probe first); dropped when ffmpeg can't keep up. For inputs that can't wait.</summary>
    protected void Write(byte[] chunk)
    {
        if (_stop.IsCancellationRequested || chunk.Length == 0) return;
        Interlocked.Add(ref _bytesIn, chunk.Length);
        Tapped(chunk);
        if (Probe(chunk)) return;
        if (!_queue.Writer.TryWrite(chunk) && Interlocked.Increment(ref _dropped) % 1000 == 1)
            Logger.LogWarning("Live TV: {Channel}: the conversion can't keep up, data dropped", Name);
    }

    /// <summary>A chunk of MPEG-TS for ffmpeg, waiting while ffmpeg catches up (the connection then waits too).</summary>
    protected async ValueTask WriteAsync(byte[] chunk, CancellationToken ct)
    {
        if (_stop.IsCancellationRequested || chunk.Length == 0) return;
        Interlocked.Add(ref _bytesIn, chunk.Length);
        Tapped(chunk);
        if (Probe(chunk)) return;
        try
        {
            await _queue.Writer.WriteAsync(chunk, ct);
        }
        catch (ChannelClosedException)
        {
            // stopping, or the queue was replaced by a restart: the chunk is lost, as with a dropped packet
        }
    }

    /// <summary>Keeps the chunk for the probe while it's being taken; once that's full, chunks go to the queue (after it).</summary>
    private bool Probe(byte[] chunk)
    {
        if (!_probing) return false;
        lock (_gate)
        {
            if (!_probing || _probeSize >= ProbeBytes) return false;
            _probeBuffer.Add(chunk);
            _probeSize += chunk.Length;
            return true;
        }
    }

    /// <summary>The input was interrupted: ffmpeg is stopped and started again into the same playlist once it's back.</summary>
    protected void InputLost()
    {
        lock (_gate) _lostAt ??= Now;
    }

    protected void InputBack()
    {
        lock (_gate) _lostAt = null;
    }

    // ---- Lifecycle ----------------------------------------------------------------------------------------------------

    public void Start()
    {
        _startedAt = Now;
        _ = Task.Run(RunAsync);
    }

    private async Task RunAsync()
    {
        try
        {
            await StartStreamAsync(_stop.Token);
        }
        catch (Exception ex)
        {
            var expected = IsExpected(ex);
            var message = expected ? ex.Message
                : ex is OperationCanceledException ? "The stream was stopped."
                : "The channel couldn't be started: " + ex.Message;
            if (!expected && ex is not OperationCanceledException) Logger.LogWarning(ex, "Live TV: {Channel} couldn't be started", Name);
            _firstSegment.TrySetException(expected ? ex : new ChannelUnavailableException(message));
            await StopAsync(message);
        }
    }

    private async Task StartStreamAsync(CancellationToken ct)
    {
        var ffmpeg = _host.Locator.FfmpegPath ?? throw new ChannelUnavailableException("ffmpeg isn't available on the server.");
        _input = await OpenAsync(ct);

        byte[]? sample = null;
        ProbeResult probe;
        if (_input is ConversionInput.Piped piped)
        {
            // The first second (also replayed into ffmpeg, so nothing is lost); what comes after waits in the queue.
            var probeClock = Stopwatch.StartNew();
            while (probeClock.Elapsed < ProbeTime + TimeSpan.FromSeconds(2))
            {
                lock (_gate)
                    if (_probeSize >= ProbeBytes || (probeClock.Elapsed >= ProbeTime && _probeSize > 0))
                        break;
                await Task.Delay(50, ct);
            }
            lock (_gate)
            {
                sample = [.. _probeBuffer.SelectMany(b => b)];
                _probeBuffer.Clear();
                _probing = false;
            }
            if (sample.Length == 0) throw piped.NothingArrived();
            CheckSample();
            probe = await ProbeAsync(["-f", "mpegts", "-i", "pipe:0"], sample, ct);
        }
        else
        {
            _probing = false;
            probe = await ProbeAsync(((ConversionInput.Opened)_input).ProbeArgs, null, ct);
        }
        if (_input is ConversionInput.Opened { AudioMap: { } audioMap })
        {
            // The sound is another input: assumed stereo (it's converted to AAC anyway).
            var video = probe.Video ?? throw new ChannelUnavailableException("The stream has no picture this player can use.");
            _choice = new ConversionChoice(video, new ProbeStream(0, "audio", null, null, null, null, true, false, 2, "stereo", null, null, null, null, null),
                $"0:{video.Index}", audioMap);
        }
        else _choice = Choose(probe);

        if (_input is ConversionInput.Piped && _choice.Teletext is { } teletext)
        {
            _teletext = teletext;
            _teletextTimes = LiveSubtitles.HasGoodTimes(sample);
            _subtitles = new LiveSubtitles(teletext.Language, maxCues: Math.Max(500, _settings.PauseMinutes * 60));
        }
        _copy = LiveTranscode.CanCopy(_choice.Video);
        if (!_copy)
        {
            var capability = await _host.Hardware.GetAsync(ct);
            _slot = await _host.Slots.TakeAsync(capability.MaxTranscodes, ct);
            _hardware = capability;
        }
        Directory.CreateDirectory(Folder);
        try
        {
            await LaunchAsync(ffmpeg, sample, append: false, ct);
        }
        catch (ChannelUnavailableException) when (!_copy && _hardware is { Encoder: not TranscodeEncoder.Cpu } && !ct.IsCancellationRequested && !BusyGpu)
        {
            Logger.LogWarning("The GPU couldn't convert {Channel}; trying the CPU", Name);
            _hardware = _hardware.OnCpu();
            await LaunchAsync(ffmpeg, sample, append: false, ct);
        }
        Logger.LogInformation("Live TV: streaming {Channel} {Origin} ({Summary}, {Encoder}) in {Seconds:0.0} s",
            Name, Origin, _output?.Summary, _copy ? "copied" : TranscodeCapability.LogName(_hardware?.Encoder ?? TranscodeEncoder.Cpu), _clock.Elapsed.TotalSeconds);
        _ = WatchAsync();
    }

    private bool BusyGpu => _ffmpeg?.IsGpuBusy ?? false;

    private Channel<byte[]> NewQueue() => Channel.CreateBounded<byte[]>(new BoundedChannelOptions(_queueItems)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.Wait, // Write drops (TryWrite fails), WriteAsync waits
    });

    private async Task<ProbeResult> ProbeAsync(IReadOnlyList<string> input, byte[]? sample, CancellationToken ct)
    {
        var ffprobe = _host.Locator.FfprobePath ?? throw new ChannelUnavailableException("ffprobe isn't available on the server.");
        var psi = new ProcessStartInfo(ffprobe)
        {
            RedirectStandardInput = sample is not null, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
        };
        foreach (var arg in new[] { "-v", "error", "-analyzeduration", "2000000", "-probesize", ProbeBytes.ToString(CultureInfo.InvariantCulture) })
            psi.ArgumentList.Add(arg);
        foreach (var arg in input) psi.ArgumentList.Add(arg);
        foreach (var arg in new[] { "-print_format", "json", "-show_streams" }) psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi.Utf8()) ?? throw new ChannelUnavailableException("Could not start ffprobe.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(sample is null ? 20 : 10));
        var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
        if (sample is not null)
        {
            try
            {
                await process.StandardInput.BaseStream.WriteAsync(sample, timeout.Token);
                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // ffprobe had enough
            }
        }
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(true); } catch (InvalidOperationException) { }
            throw new ChannelUnavailableException("The channel couldn't be read in time.");
        }
        var json = await stdout;
        var errors = await stderr;
        try
        {
            return FfprobeService.Parse(json);
        }
        catch (Exception ex) when (ex is ProbeException or System.Text.Json.JsonException)
        {
            throw new ChannelUnavailableException("The channel's stream couldn't be read"
                                                  + (errors.Trim() is { Length: > 0 } e ? $": {LiveTvHttp.Redact(e.Split('\n')[^1])}" : "."));
        }
    }

    private async Task LaunchAsync(string ffmpeg, byte[]? prefill, bool append, CancellationToken ct)
    {
        var window = Math.Max(30, _settings.PauseMinutes * 60 / LiveTranscode.SegmentSeconds);
        var input = _input switch
        {
            ConversionInput.Opened opened => opened.InputArgs,
            _ when _teletext is not null && _teletextTimes => ["-fix_teletext_pts", "0", .. LiveTranscode.PipedInput],
            _ => LiveTranscode.PipedInput,
        };
        var args = LiveTranscode.Arguments(new LiveTranscodeInput(input, _choice!.VideoMap, _choice.AudioMap, _copy, _teletext?.Map), _choice.Video, _choice.Audio,
            _hardware ?? new TranscodeCapability(TranscodeEncoder.Cpu, null, 1), _settings.MaxrateKbps, Folder, Prefix, window, append, out var output);
        _output = output;
        ChannelReader<byte[]>? reader = null;
        if (_input is ConversionInput.Piped)
        {
            if (append)
            {
                // A fresh queue for the new ffmpeg: what the old one left (before an interruption) would be a jump in time.
                var old = _queue;
                _queue = NewQueue();
                old.Writer.TryComplete();
            }
            reader = _queue.Reader;
        }
        var teletext = _teletext is null ? null : _subtitles?.StartRun(append && ReadPlaylist() is { } playlist ? LiveSubtitles.NextSegment(playlist) : 0);
        var process = HlsFfmpeg.Start(ffmpeg, args, reader, prefill, teletext);
        _ffmpeg = process;
        if (append) return;
        await process.WaitForFirstSegmentAsync(Folder, _settings.FirstSegmentTimeout, "The channel took too long to start.", ct);
        _firstSegment.TrySetResult();
    }

    private string ErrorTail => _ffmpeg?.ErrorTail ?? "";

    /// <summary>Restarts the conversion after ffmpeg exits or the input was interrupted; gives up after 3 failures a minute.</summary>
    private async Task WatchAsync()
    {
        var ct = _stop.Token;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(250, ct);
                if (EndedReason is { } ended)
                {
                    await StopAsync(ended);
                    return;
                }
                var process = _ffmpeg?.Process;
                // The input went (a tuner's signal, a dropped connection): the conversion starts again when it's back,
                // after a discontinuity, rather than carrying a time jump players may stall on.
                var gap = _lostAt is not null;
                if (process is { HasExited: false } && !gap) continue;
                if (gap)
                {
                    HlsFfmpeg.Kill(process);
                    while (_lostAt is not null && !ct.IsCancellationRequested)
                    {
                        if (EndedReason is { } reason)
                        {
                            await StopAsync(reason);
                            return;
                        }
                        await Task.Delay(250, ct);
                    }
                }
                else
                {
                    var now = Now;
                    _failures.RemoveAll(f => now - f > TimeSpan.FromMinutes(1));
                    _failures.Add(now);
                    Logger.LogWarning("Live TV: the conversion of {Channel} stopped: {Error}", Name, ErrorTail is { Length: > 0 } tail ? tail : "no message");
                    // The channel stopped sending teletext: go on without it.
                    if (_teletext is not null && ErrorTail.Contains("matches no streams", StringComparison.Ordinal)) _teletext = null;
                    if (_failures.Count >= 3)
                    {
                        await StopAsync("the conversion kept failing");
                        return;
                    }
                }
                if (ct.IsCancellationRequested) return;
                Logger.LogInformation("Live TV: restarting the conversion of {Channel}", Name);
                try
                {
                    await LaunchAsync(_host.Locator.FfmpegPath!, null, append: true, ct);
                }
                catch (ChannelUnavailableException ex)
                {
                    Logger.LogWarning("Live TV: {Channel} couldn't restart: {Message}", Name, ex.Message);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    public void Served(long bytes) => Interlocked.Add(ref _bytesOut, bytes);

    public ConversionStatus Status()
    {
        var viewers = Viewers.Count(Now, ViewerWindow);
        long disk = 0;
        try
        {
            if (Directory.Exists(Folder)) disk = new DirectoryInfo(Folder).EnumerateFiles().Sum(f => f.Length);
        }
        catch (IOException)
        {
        }
        return new ConversionStatus(_startedAt, viewers, Interlocked.Read(ref _bytesIn), Interlocked.Read(ref _bytesOut), _output?.Summary,
            _lostAt is not null, disk);
    }

    public Task StopAsync(string reason)
    {
        lock (_gate)
        {
            if (_stopping is not null) return _stopping;
            StopReason = reason;
            _stopping = Task.Run(async () =>
            {
                await _stop.CancelAsync();
                _firstSegment.TrySetException(new ChannelUnavailableException("The stream was stopped."));
                _ = _firstSegment.Task.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                _queue.Writer.TryComplete();
                if (_ffmpeg is { } process) await process.StopAsync();
                try
                {
                    await CloseAsync();
                }
                catch (Exception ex)
                {
                    Logger.LogDebug(ex, "Live TV: closing the input of {Channel} failed", Name);
                }
                _slot?.Dispose();
                try
                {
                    if (Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
                if (_output is not null)
                    Logger.LogInformation("Live TV: stopped {Channel} after {Minutes:0.0} min ({Speed}): {Reason}", Name, _clock.Elapsed.TotalMinutes,
                        _ffmpeg?.Speed is { } s ? $"{s:0.0}×" : "speed unknown", reason);
            });
            return _stopping;
        }
    }
}
