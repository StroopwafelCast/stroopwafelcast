using System.Diagnostics;
using System.Globalization;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.LiveTv.Hls;
using StroopwafelCast.Core.LiveTv.Tuners;
using StroopwafelCast.Core.Playback;
using StroopwafelCast.Core.Probing;
using StroopwafelCast.Core.Radio.Internet;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace StroopwafelCast.Core.Radio;

/// <summary>Where a tuner station can be heard, as the hub and the pool need it.</summary>
public sealed record RadioReceptionInfo(RadioBand Band, long FrequencyHz, string Label, int? EnsembleId, ReceptionQuality Quality, double? SignalDb);

/// <summary>A station as the hub needs it: a stream URL (playlist) or a tuner with receptions.</summary>
public sealed record RadioStationInfo(
    Guid Id,
    string Name,
    string? StreamUrl,
    string? UserAgent,
    string? Referrer,
    string? DeviceKey,
    int? ServiceId,
    bool PreferFm,
    IReadOnlyList<RadioReceptionInfo> Receptions,
    IReadOnlyList<long>? FmNeighbours = null)
{
    public bool IsTuner => DeviceKey is not null;
}

/// <summary>A station streaming now, for the admin.</summary>
public sealed record RadioStreamStatus(Guid StationId, string StationName, DateTime StartedAt, int Listeners, long BytesOut, string? Source, bool Paused);

/// <summary>Opens a tuner station's sound (implemented by <see cref="RadioPool"/>).</summary>
public interface IRadioTuners
{
    Task<IRadioInput> OpenAsync(RadioStationInfo station, NowPlaying now, CancellationToken ct);
}

/// <summary>
/// Radio stations as HLS: one conversion per station (ffmpeg → AAC in half-second TS pieces, a 30-minute window in
/// data/cache/radio/{station}, listed by <see cref="RadioPieces"/>) shared by every listener. A tuner held by streams nobody listens to any more, or whose
/// listeners all paused (only playlist reloads for a minute), goes to whoever wants to listen now; a paused stream
/// keeps its buffer until then, or for 10 minutes.
/// </summary>
public sealed class RadioHub(
    IRadioTuners tuners,
    IHttpClientFactory http,
    FfmpegLocator locator,
    StroopwafelCastPaths paths,
    IOptions<StroopwafelCastOptions> options,
    TimeProvider time,
    RadioLogos logos,
    ILoggerFactory loggers) : IAsyncDisposable
{
    public static TimeSpan Linger { get; set; } = TimeSpan.FromMinutes(3);
    public static TimeSpan UnusedLinger { get; set; } = TimeSpan.FromSeconds(10);
    public static TimeSpan FirstSegmentTimeout { get; set; } = TimeSpan.FromSeconds(20);
    public static TimeSpan PausedAfter { get; set; } = TimeSpan.FromSeconds(60);
    public static TimeSpan PausedLimit { get; set; } = TimeSpan.FromMinutes(10);
    private const string TooLong = "The station took too long to start.";
    private static readonly TimeSpan ListenerWindow = TimeSpan.FromSeconds(30);

    private readonly ILogger _logger = loggers.CreateLogger<RadioHub>();
    private readonly HlsStreams<StationStream> _streams = new(Path.Combine(paths.CacheDir, "radio"), time, loggers.CreateLogger<RadioHub>());
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, NowPlaying> _nowPlaying = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> _sleep = new();

    public string Root => _streams.Root;
    private string FolderOf(Guid stationId) => Path.Combine(Root, stationId.ToString("N"));
    private RadioOptions Options => options.Value.Radio;
    private DateTime Now => time.GetUtcNow().UtcDateTime;

    public void ClearCache() => _streams.ClearCache();

    /// <summary>
    /// Starts the station's stream or joins it, once there is enough for a player with this buffer. Throws <see cref="StationUnavailableException"/>
    /// or <see cref="RadioTunerBusyException"/>; a tuner held only by abandoned or paused streams is taken over first.
    /// </summary>
    public async Task StartOrJoinAsync(RadioStationInfo station, string viewer, CancellationToken ct, RadioBuffer buffer = RadioBuffer.Normal)
    {
        StationStream stream;
        try
        {
            stream = await _streams.StartOrJoinAsync(station.Id, () => new StationStream(this, station), viewer, ct);
        }
        catch (RadioTunerBusyException busy) when (Idle(busy.DeviceKey, station, viewer) is { Count: > 0 } idle)
        {
            foreach (var other in idle) await other.StopAsync("a listener needed its tuner");
            stream = await _streams.StartOrJoinAsync(station.Id, () => new StationStream(this, station), viewer, ct);
        }
        try
        {
            await stream.Pieces.Ready(buffer).WaitAsync(FirstSegmentTimeout, ct);
        }
        catch (TimeoutException)
        {
            throw new StationUnavailableException(TooLong);
        }
    }

    private List<StationStream> Idle(string deviceKey, RadioStationInfo wanted, string viewer)
    {
        var now = Now;
        return _streams.All
            .Where(s => !s.IsEnded && s.Info.Id != wanted.Id && s.Info.DeviceKey == deviceKey
                        && (s.Viewers.IsAbandoned(viewer, now) || s.Viewers.IsPaused(now, PausedAfter)))
            .ToList();
    }

    public bool IsStreaming(Guid stationId) => _streams.IsStreaming(stationId);

    /// <summary>
    /// The station's playlist, counting the listener; null when it doesn't stream. <paramref name="part"/>: once it has this part (Small);
    /// <paramref name="query"/> and <paramref name="skip"/>: see <see cref="RadioPieces.Playlist"/>.
    /// </summary>
    public async Task<string?> PlaylistAsync(Guid stationId, RadioBuffer buffer, string viewer, CancellationToken ct, int? part = null, string query = "",
        bool skip = false)
    {
        if (_streams.Get(stationId) is not { } stream) return null;
        stream.Viewers.Touch(viewer, segment: false, Now);
        if (part is { } number)
        {
            await stream.Pieces.WaitForAsync(number, ct);
            if (stream.IsEnded) return null;
        }
        return stream.Pieces.Playlist(buffer, query, skip);
    }

    /// <summary>A segment of the station's playlists, counting the listener; null when it isn't there.</summary>
    public async Task<byte[]?> SegmentAsync(Guid stationId, string name, string viewer, CancellationToken ct)
    {
        if (_streams.Get(stationId) is not { } stream || await stream.Pieces.ReadAsync(name, ct) is not { } bytes) return null;
        stream.Viewers.Touch(viewer, segment: true, Now);
        stream.Served(bytes.Length);
        return bytes;
    }

    public void Leave(Guid stationId, string viewer) => _streams.Leave(stationId, viewer);

    /// <summary>
    /// A listener's sleep timer (whatever station it plays): after <paramref name="after"/>, its playlists end
    /// (<c>#EXT-X-ENDLIST</c>), so a player the page can't stop (Apple's own HLS with the screen locked) stops by itself.
    /// Null clears it.
    /// </summary>
    public void SetSleep(string viewer, TimeSpan? after)
    {
        if (after is { } a) _sleep[viewer] = Now + a;
        else _sleep.TryRemove(viewer, out _);
    }

    public bool IsAsleep(string viewer) => _sleep.TryGetValue(viewer, out var at) && Now >= at;

    private NowPlaying NewNowPlaying(RadioStationInfo station)
    {
        var now = new NowPlaying();
        // DAB+ slides: the station's logo is the one that keeps coming back.
        if (station.IsTuner) now.SlideChanged += slide => logos.Saw(station.Id, slide);
        return now;
    }

    /// <summary>What the station said it plays, while it streams (and for a while after).</summary>
    public NowPlaying? NowPlayingOf(Guid stationId) => _nowPlaying.GetValueOrDefault(stationId);

    public IReadOnlyList<RadioStreamStatus> Streams() =>
        _streams.All.Where(s => !s.IsEnded).Select(s => s.Status()).OrderBy(s => s.StationName, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Ends streams nobody listens to any more, and tuner streams paused too long (called every second).</summary>
    public void Sweep()
    {
        var now = Now;
        _streams.Sweep(s => s.Info.IsTuner && s.Viewers.SinceSegment(now) >= PausedLimit ? "paused for 10 minutes" : null);
        foreach (var (viewer, at) in _sleep)
            if (now - at > TimeSpan.FromHours(1)) _sleep.TryRemove(viewer, out _);
        foreach (var (id, _) in _nowPlaying)
            if (!_streams.IsStreaming(id) && _nowPlaying.TryGetValue(id, out var np) && np.Entries is { Count: > 0 } e && now - e[^1].At > TimeSpan.FromHours(2))
                _nowPlaying.TryRemove(id, out _);
    }

    public Task StopAsync(IEnumerable<Guid> stationIds, string reason) => _streams.StopAsync(stationIds, reason);

    public ValueTask DisposeAsync() => _streams.DisposeAsync();

    /// <summary>
    /// ffmpeg: the input (one audio stream) to AAC-LC stereo in TS pieces, each listed on stdout once it's complete. One muxer writes
    /// them all, so pieces put together are one stream.
    /// </summary>
    public static List<string> Arguments(IReadOnlyList<string> input, string encoder, int bitrateKbps, string files, int firstFile)
    {
        var args = new List<string> { "-hide_banner", "-nostats", "-loglevel", "warning", "-fflags", "+genpts+discardcorrupt" };
        args.AddRange(input);
        args.AddRange(["-map", "0:a:0", "-vn", "-sn", "-dn", "-map_metadata", "-1",
            "-c:a", encoder, "-b:a", bitrateKbps.ToString(CultureInfo.InvariantCulture) + "k", "-ac", "2", "-ar", "48000",
            "-af", "aresample=async=1000"]);
        args.AddRange(["-progress", "pipe:2", "-stats_period", "5",
            "-f", "segment", "-segment_time", RadioPieces.PieceSeconds.ToString(CultureInfo.InvariantCulture),
            "-segment_format", "mpegts", "-individual_header_trailer", "0", "-segment_format_options", "flush_packets=1",
            "-segment_list", "pipe:1", "-segment_list_type", "csv",
            "-segment_start_number", firstFile.ToString(CultureInfo.InvariantCulture), files]);
        return args;
    }

    // ---- One station --------------------------------------------------------------------------------------------

    private sealed class StationStream(RadioHub hub, RadioStationInfo station) : IHlsStream
    {
        private readonly ILogger _logger = hub._logger;
        private readonly Lock _gate = new();
        private readonly CancellationTokenSource _stop = new();
        private readonly List<DateTime> _failures = [];
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private IRadioInput? _input;
        private HlsFfmpeg? _ffmpeg;
        private Task? _stopping;
        private DateTime _startedAt;
        private long _bytesOut;

        public RadioStationInfo Info => station;
        public string Folder { get; } = hub.FolderOf(station.Id);
        public RadioPieces Pieces { get; } = new(hub.FolderOf(station.Id), HlsStreams<StationStream>.NewPrefix(), TimeSpan.FromMinutes(hub.Options.PauseMinutes));
        public Task FirstSegment => Pieces.Ready(RadioBuffer.Small);
        public bool IsEnded => _stop.IsCancellationRequested;
        public HlsViewers Viewers { get; } = new(Linger, UnusedLinger);
        private NowPlaying NowPlaying => hub._nowPlaying.GetOrAdd(station.Id, _ => hub.NewNowPlaying(station));

        public void Start()
        {
            _startedAt = hub.Now;
            _ = Task.Run(RunAsync);
        }

        private async Task RunAsync()
        {
            try
            {
                var ffmpeg = hub.FfmpegPath ?? throw new StationUnavailableException("ffmpeg isn't available on the server.");
                _input = await OpenInputAsync(_stop.Token);
                Directory.CreateDirectory(Folder);
                await LaunchAsync(ffmpeg, append: false, _stop.Token);
                _logger.LogInformation("Radio: streaming {Station} ({Source}) in {Seconds:0.0} s", station.Name, _input.Summary, _clock.Elapsed.TotalSeconds);
                _ = WatchAsync(ffmpeg);
            }
            catch (Exception ex)
            {
                var known = ex is StationUnavailableException or RadioTunerBusyException or ChannelUnavailableException or Sdr.RadioTunerException;
                var message = ex switch
                {
                    OperationCanceledException => "The stream was stopped.",
                    _ when known => ex.Message,
                    _ => "The station couldn't be started: " + ex.Message,
                };
                if (!known && ex is not OperationCanceledException) _logger.LogWarning(ex, "Radio: {Station} couldn't be started", station.Name);
                else if (ex is StationUnavailableException { Detail: { } detail })
                    _logger.LogInformation("Radio: {Station} couldn't be started: {Message} Decoder: {Detail}", station.Name, message, detail);
                else if (ex is not OperationCanceledException) _logger.LogInformation("Radio: {Station} couldn't be started: {Message}", station.Name, message);
                Pieces.Fail(ex is RadioTunerBusyException ? ex : new StationUnavailableException(message));

                await StopAsync(message);
            }
        }

        private async Task<IRadioInput> OpenInputAsync(CancellationToken ct)
        {
            if (station.IsTuner) return await hub.Tuners.OpenAsync(station, NowPlaying, ct);
            return await InternetInput.OpenAsync(hub.HttpFactory.CreateClient(RadioHttp.ClientName), station.StreamUrl!, station.UserAgent, station.Referrer,
                NowPlaying, hub.Time, ct);
        }

        private async Task LaunchAsync(string ffmpeg, bool append, CancellationToken ct)
        {
            var onPiece = Pieces.Begin(hub.Now);
            var args = Arguments(_input!.InputArgs, hub.AacEncoder, hub.Options.BitrateKbps, Pieces.FilePattern, Pieces.NextFile);
            _ffmpeg = HlsFfmpeg.Start(ffmpeg, args, _input.Data, onOutput: onPiece);
            if (append) return;
            await _ffmpeg.WaitForAsync(() => FirstSegment.IsCompleted, FirstSegmentTimeout, TooLong, ct);
        }

        /// <summary>Starts again (same playlist) when the input ends or ffmpeg exits; gives up after 3 failures a minute.</summary>
        private async Task WatchAsync(string ffmpeg)
        {
            var ct = _stop.Token;
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    await Task.Delay(250, ct);
                    var input = _input!;
                    if (!input.Ended.IsCancellationRequested && _ffmpeg is { HasExited: false }) continue;
                    var reason = input.Ended.IsCancellationRequested ? input.EndReason ?? "the input ended" : _ffmpeg?.ErrorTail is { Length: > 0 } t ? t : "ffmpeg stopped";
                    var now = hub.Now;
                    _failures.RemoveAll(f => now - f > TimeSpan.FromMinutes(1));
                    _failures.Add(now);
                    _logger.LogWarning("Radio: {Station} stopped ({Reason})", station.Name, reason);
                    if (_ffmpeg is { } old) await old.StopAsync();
                    await input.DisposeAsync();
                    if (_failures.Count >= 3)
                    {
                        await StopAsync("it kept failing: " + reason);
                        return;
                    }
                    await Task.Delay(TimeSpan.FromSeconds(_failures.Count), ct);
                    try
                    {
                        _input = await OpenInputAsync(ct);
                        await LaunchAsync(ffmpeg, append: true, ct);
                        _logger.LogInformation("Radio: {Station} continues ({Source})", station.Name, _input.Summary);
                    }
                    catch (Exception ex) when (ex is StationUnavailableException or RadioTunerBusyException or ChannelUnavailableException or Sdr.RadioTunerException)
                    {
                        await StopAsync(ex.Message);
                        return;
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        public void Served(long bytes) => Interlocked.Add(ref _bytesOut, bytes);

        public RadioStreamStatus Status()
        {
            var now = hub.Now;
            return new RadioStreamStatus(station.Id, station.Name, _startedAt, Viewers.Count(now, ListenerWindow), Interlocked.Read(ref _bytesOut),
                _input?.Summary, Viewers.IsPaused(now, PausedAfter));
        }

        public Task StopAsync(string reason)
        {
            lock (_gate)
            {
                if (_stopping is not null) return _stopping;
                _stopping = Task.Run(async () =>
                {
                    await _stop.CancelAsync();
                    Pieces.Fail(new StationUnavailableException("The stream was stopped."));
                    if (_ffmpeg is { } process) await process.StopAsync();
                    var report = _input?.Report;
                    if (_input is { } input) await input.DisposeAsync();
                    try
                    {
                        if (Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                    }
                    if (_ffmpeg is not null)
                        _logger.LogInformation("Radio: stopped {Station} after {Minutes:0.0} min: {Reason}{Report}", station.Name, _clock.Elapsed.TotalMinutes, reason,
                            report is null ? "" : $" ({report})");
                });
                return _stopping;
            }
        }
    }

    private string? FfmpegPath => locator.FfmpegPath;
    private string AacEncoder => locator.AacEncoder;
    private IRadioTuners Tuners => tuners;
    private TimeProvider Time => time;
    private IHttpClientFactory HttpFactory => http;
}
