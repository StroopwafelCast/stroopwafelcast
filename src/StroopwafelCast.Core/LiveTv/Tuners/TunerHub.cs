using System.Collections.Concurrent;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.LiveTv.Hls;
using StroopwafelCast.Core.LiveTv.Tuners.Si;
using StroopwafelCast.Core.Playback;
using StroopwafelCast.Core.Probing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace StroopwafelCast.Core.LiveTv.Tuners;

/// <summary>A channel from a tuner, as the hub needs it.</summary>
public sealed record TunerChannel(Guid Id, string Name, string DeviceKey, TuneRequest Tuning, int ServiceId);

/// <summary>A channel stream now, for the admin.</summary>
public sealed record TunerStreamStatus(Guid ChannelId, string ChannelName, DateTime StartedAt, int Viewers, long BytesIn, long BytesOut,
    string? Summary, bool SignalLost, long DiskBytes, bool Recording);

/// <summary>
/// Channels from tuners as HLS: one conversion per channel (ffmpeg, the service's packets on stdin, a 30-minute
/// sliding window of segments in data/cache/tuner/{channel}, <see cref="LiveConversion"/>) that every viewer of the
/// channel shares; channels on one multiplex share one tuner (<see cref="TunerPool"/>). A stream that has served a
/// segment lingers <see cref="LiveConversion.Linger"/> after its last request (paused players keep reloading the
/// playlist, but Chrome's throttled background tabs only once a minute); one nobody fetched stops after
/// <see cref="LiveConversion.UnusedLinger"/>, and so does one whose last viewer said it left.
/// </summary>
public sealed class TunerHub(
    TunerPool pool,
    FfmpegLocator locator,
    TranscodeHardware hardware,
    TranscodeSlots slots,
    StroopwafelCastPaths paths,
    IOptions<StroopwafelCastOptions> options,
    TimeProvider time,
    ILoggerFactory loggers) : IAsyncDisposable
{
    public static TimeSpan FirstSegmentTimeout { get; set; } = TimeSpan.FromSeconds(15);

    private readonly HlsStreams<ChannelStream> _streams = new(Path.Combine(paths.CacheDir, "tuner"), time, loggers.CreateLogger<TunerHub>());
    private readonly ConcurrentDictionary<Guid, bool> _subtitled = new();
    private readonly Lock _tapsGate = new();
    private ServiceTap[] _taps = [];

    public string Root => _streams.Root;

    private TunerPool Pool => pool;
    private ConversionHost Host { get; } = new(locator, hardware, slots, time, loggers.CreateLogger<TunerHub>());
    private ConversionSettings Settings => new(options.Value.LiveTv.Tuners.PauseMinutes, options.Value.LiveTv.Tuners.MaxrateKbps, FirstSegmentTimeout);

    /// <summary>Removes what an earlier run left (nothing streams at startup).</summary>
    public void ClearCache() => _streams.ClearCache();

    /// <summary>
    /// Starts the channel's stream or joins it, once its first segment is there. Throws <see cref="TunerBusyException"/>
    /// and friends. When every tuner is taken, streams nobody watches any more give theirs up first: everyone left, or
    /// only this device watched and stopped fetching (it zapped here; its leave may not have arrived).
    /// </summary>
    public async Task StartOrJoinAsync(TunerChannel channel, string viewer, CancellationToken ct)
    {
        try
        {
            await _streams.StartOrJoinAsync(channel.Id, () => new ChannelStream(this, channel), viewer, ct);
        }
        catch (TunerBusyException) when (Abandoned(channel, viewer) is { Count: > 0 } abandoned)
        {
            foreach (var stream in abandoned) await stream.StopAsync("a viewer needed its tuner");
            await _streams.StartOrJoinAsync(channel.Id, () => new ChannelStream(this, channel), viewer, ct);
        }
        catch (TunerBusyException) when (AllRecording(channel))
        {
            throw new TunerBusyException("All tuners are recording.");
        }
    }

    /// <summary>Every multiplex in use on the wanted channel's device is held by a recording (a held stream or a tap).</summary>
    private bool AllRecording(TunerChannel wanted)
    {
        var streams = _streams.All.Where(s => !s.IsEnded && s.Info.DeviceKey == wanted.DeviceKey && s.Info.Tuning.Key != wanted.Tuning.Key)
            .Select(s => (Mux: s.Info.Tuning.Key, Held: s.Viewers.IsHeld));
        var taps = Taps.Where(t => t.Channel.DeviceKey == wanted.DeviceKey && t.Channel.Tuning.Key != wanted.Tuning.Key)
            .Select(t => (Mux: t.Channel.Tuning.Key, Held: true));
        var muxes = streams.Concat(taps).GroupBy(m => m.Mux).ToList();
        return muxes.Count > 0 && muxes.All(g => g.Any(m => m.Held));
    }

    /// <summary>The recordings' taps running now.</summary>
    private IEnumerable<ServiceTap> Taps
    {
        get
        {
            lock (_tapsGate) return _taps.Where(t => !t.IsEnded).ToList();
        }
    }

    /// <summary>A recording taps this multiplex: stopping its streams wouldn't free the tuner.</summary>
    private bool Tapped(string deviceKey, string muxKey) => Taps.Any(t => t.Channel.DeviceKey == deviceKey && t.Channel.Tuning.Key == muxKey);

    /// <summary>
    /// The channel's service as broadcast for a recording (<see cref="ServiceTap"/>: a lease of its own on the
    /// multiplex, every stream, no conversion), its packets handed to <paramref name="sink"/>. When every tuner is taken,
    /// the same streams give theirs up as for <see cref="RecordAsync"/>.
    /// </summary>
    public async Task<ServiceTap> TapAsync(TunerChannel channel, string holder, bool evict, Action<byte[]> sink, CancellationToken ct)
    {
        try
        {
            return await OpenTapAsync(channel, sink, ct);
        }
        catch (TunerBusyException)
        {
            var victims = Abandoned(channel, holder);
            if (victims.Count == 0 && evict) victims = Watched(channel);
            if (victims.Count == 0)
            {
                if (AllRecording(channel)) throw new TunerBusyException("All tuners are recording.");
                throw;
            }
            foreach (var stream in victims) await stream.StopAsync(evict ? "a recording needed the tuner" : "a recording needed its tuner");
            return await OpenTapAsync(channel, sink, ct);
        }
    }

    private async Task<ServiceTap> OpenTapAsync(TunerChannel channel, Action<byte[]> sink, CancellationToken ct)
    {
        var tap = await ServiceTap.OpenAsync(pool, channel, sink, time, t =>
        {
            lock (_tapsGate) _taps = _taps.Where(x => x != t).ToArray();
        }, ct);
        lock (_tapsGate) _taps = [.. _taps, tap];
        return tap;
    }

    /// <summary>
    /// Holds the channel's stream for a recording (<paramref name="holder"/>) and waits for its first segment: started,
    /// or joined (viewers and the recording share one tuner and one conversion). When every tuner is taken, streams
    /// nobody watches give theirs up; with <paramref name="evict"/> (the recording wins), so do the streams of a
    /// multiplex people watch that no recording holds (the one with the fewest viewers). Throws like
    /// <see cref="StartOrJoinAsync"/>; "All tuners are recording." when only recordings hold them.
    /// </summary>
    public async Task<LiveConversion> RecordAsync(TunerChannel channel, string holder, bool evict, CancellationToken ct)
    {
        try
        {
            return await HoldAsync(channel, holder, ct);
        }
        catch (TunerBusyException)
        {
            var victims = Abandoned(channel, holder);
            if (victims.Count == 0 && evict) victims = Watched(channel);
            if (victims.Count == 0)
            {
                if (AllRecording(channel)) throw new TunerBusyException("All tuners are recording.");
                throw;
            }
            foreach (var stream in victims) await stream.StopAsync(evict ? "a recording needed the tuner" : "a recording needed its tuner");
            return await HoldAsync(channel, holder, ct);
        }
    }

    private async Task<LiveConversion> HoldAsync(TunerChannel channel, string holder, CancellationToken ct)
    {
        var stream = _streams.Hold(channel.Id, () => new ChannelStream(this, channel), holder);
        await stream.FirstSegment.WaitAsync(ct);
        return stream;
    }

    /// <summary>The streams of the watched multiplex with the fewest viewers that no recording holds, on the wanted channel's device.</summary>
    private List<ChannelStream> Watched(TunerChannel wanted)
    {
        var now = Now;
        var muxes = _streams.All
            .Where(s => !s.IsEnded && s.Info.DeviceKey == wanted.DeviceKey && s.Info.Tuning.Key != wanted.Tuning.Key)
            .GroupBy(s => s.Info.Tuning.Key)
            .Where(g => g.All(s => !s.Viewers.IsHeld) && !Tapped(wanted.DeviceKey, g.Key))
            .OrderBy(g => g.Sum(s => s.Viewers.Count(now, TimeSpan.FromSeconds(30))))
            .FirstOrDefault();
        return muxes?.ToList() ?? [];
    }

    /// <summary>The recording is done with the channel: its stream lingers like one whose viewers left (unless people watch).</summary>
    public void Release(Guid channelId, string holder) => _streams.Release(channelId, holder);

    /// <summary>The channel's running stream (to follow its playlist), or null.</summary>
    public LiveConversion? Get(Guid channelId) => _streams.Get(channelId);

    public bool IsHeld(Guid channelId) => _streams.IsHeld(channelId);

    /// <summary>
    /// Stops the transcoding stream with the fewest viewers that no recording holds, so a recording gets its
    /// transcode slot (films are never stopped for one). False when there's none.
    /// </summary>
    public async Task<bool> GiveUpTranscodeAsync(string reason)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var victim = _streams.All.Where(s => !s.IsEnded && s.Transcodes && !s.Viewers.IsHeld)
            .OrderBy(s => s.Viewers.Count(now, TimeSpan.FromSeconds(30))).FirstOrDefault();
        if (victim is null) return false;
        await victim.StopAsync(reason);
        return true;
    }

    private List<ChannelStream> Abandoned(TunerChannel wanted, string viewer)
    {
        var now = Now;
        return _streams.All
            .Where(s => !s.IsEnded && s.Info.Id != wanted.Id && s.Info.DeviceKey == wanted.DeviceKey && s.Info.Tuning.Key != wanted.Tuning.Key
                        && s.Viewers.IsAbandoned(viewer, now) && !Tapped(s.Info.DeviceKey, s.Info.Tuning.Key))
            .ToList();
    }

    public bool IsStreaming(Guid channelId) => _streams.IsStreaming(channelId);

    /// <summary>The signal of the multiplex a playing channel comes from (the players' bars), or null when it isn't playing.</summary>
    public SignalLevel? SignalOf(Guid channelId) =>
        _streams.Get(channelId)?.Session is { } session ? SignalBars.Tuner(session.Signal, session.SignalLost) : null;

    /// <summary>A file of the channel's stream (only the playlist and its segments), counting the viewer.</summary>
    public string? FileFor(Guid channelId, string name, string viewer) => _streams.FileFor(channelId, name, viewer);

    /// <summary>Subtitles came by on this channel, now or earlier since the server started (so the player offers them at once).</summary>
    public bool HasSubtitles(Guid channelId)
    {
        if (_streams.Get(channelId) is { HasSubtitles: true }) _subtitled[channelId] = true;
        return _subtitled.ContainsKey(channelId);
    }

    /// <summary>A playlist or WebVTT file of the channel's subtitle track, counting the viewer.</summary>
    public Task<string?> TextFor(Guid channelId, string name, string viewer, CancellationToken ct) => _streams.TextFor(channelId, name, viewer, ct);

    /// <summary>The viewer left (changed channel, closed the player).</summary>
    public void Leave(Guid channelId, string viewer) => _streams.Leave(channelId, viewer);

    public IReadOnlyList<TunerStreamStatus> Streams() =>
        _streams.All.Where(s => !s.IsEnded).Select(s => s.TunerStatus())
            .Concat(Taps.Select(t => new TunerStreamStatus(t.Channel.Id, t.Channel.Name, t.StartedAt, 0, t.BytesIn, 0, "As broadcast", t.SignalLost, 0, true)))
            .OrderBy(s => s.ChannelName, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Ends streams nobody watches any more (called every few seconds).</summary>
    public void Sweep() => _streams.Sweep();

    /// <summary>Stops the streams of these channels (their tuner was removed or rescanned).</summary>
    public Task StopAsync(IEnumerable<Guid> channelIds, string reason) => _streams.StopAsync(channelIds, reason);

    public ValueTask DisposeAsync() => _streams.DisposeAsync();

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    // ---- One channel --------------------------------------------------------------------------------------------

    /// <summary>A tuner channel: the service's packets (with a PAT listing only it) from the multiplex session, converted.</summary>
    private sealed class ChannelStream(TunerHub hub, TunerChannel channel)
        : LiveConversion(Path.Combine(hub.Root, channel.Id.ToString("N")), channel.Name, hub.Host, hub.Settings, queueItems: 64 * 1024)
    {
        private MuxLease? _lease;
        private IDisposable? _subscription;
        private readonly TsSectionPacketizer _patPackets = new(SiIds.PatPid);
        private int _videoPid, _audioPid, _pmtPid, _pmtVersion = -1;
        private PmtStream? _teletext;
        private byte[]? _pat;
        private readonly SectionAssembler _pmtAssembler = new();
        private long _scrambled, _clear;

        public TunerChannel Info => channel;

        /// <summary>The multiplex session once the stream has its tuner.</summary>
        public MuxSession? Session => _lease?.Session;

        protected override string Origin => "from " + (_lease?.Session.Device.Name ?? "a tuner");

        protected override bool IsExpected(Exception ex) =>
            base.IsExpected(ex) || ex is TunerBusyException or NoSignalException;

        protected override string? EndedReason =>
            _lease is { Ended.IsCancellationRequested: true } lease ? lease.Session.EndReason ?? "the tuner was released" : null;

        protected override async Task<ConversionInput> OpenAsync(CancellationToken ct)
        {
            _lease = await hub.Pool.AcquireAsync(channel.DeviceKey, channel.Tuning, MuxUse.Watch, ct);
            var session = _lease.Session;
            var pat = await session.PatAsync(TimeSpan.FromSeconds(3), ct);
            var program = pat.Programs.FirstOrDefault(p => p.ProgramNumber == channel.ServiceId)
                          ?? throw new ChannelUnavailableException("This channel moved: scan for channels again.");
            _pmtPid = program.Pid;
            var pmt = await ServiceTap.ReadPmtAsync(session, _pmtPid, channel.ServiceId, ct);
            var video = pmt.Streams.FirstOrDefault(s => s.Kind == EsKind.Video) ?? throw new ChannelUnavailableException("This channel has no picture.");
            var audio = ChooseAudio(pmt.Streams) ?? throw new ChannelUnavailableException("This channel has no sound.");
            _videoPid = video.Pid;
            _audioPid = audio.Pid;
            _teletext = pmt.Streams.FirstOrDefault(s => s.Kind == EsKind.Teletext);
            _pmtVersion = pmt.Version;
            _pat = SectionWriter.Pat(pat.TransportStreamId, 0, [new PatProgram(channel.ServiceId, _pmtPid)]);

            session.SignalChanged += OnSignalChanged;
            List<int> pids = [SiIds.PatPid, _pmtPid, pmt.PcrPid, _videoPid, _audioPid];
            if (_teletext is not null) pids.Add(_teletext.Pid);
            _subscription = session.Subscribe(pids, OnPacket);
            return new ConversionInput.Piped(() => new NoSignalException($"Nothing arrives on {channel.Tuning.Label}: check the antenna."));
        }

        protected override void CheckSample()
        {
            if (Interlocked.Read(ref _scrambled) > Interlocked.Read(ref _clear)) throw new ChannelUnavailableException("This channel is encrypted.");
        }

        /// <summary>The probe's picture and sound, mapped by the PIDs the PMT named.</summary>
        protected override ConversionChoice Choose(ProbeResult probe)
        {
            var video = probe.Video ?? throw new ChannelUnavailableException("The channel's picture couldn't be read (weak signal?).");
            var audio = probe.Streams.FirstOrDefault(s => s.Type == "audio" && s.Channels > 0) ?? probe.Streams.FirstOrDefault(s => s.Type == "audio")
                        ?? throw new ChannelUnavailableException("The channel's sound couldn't be read (weak signal?).");
            return new ConversionChoice(video, audio, LiveTranscode.Pid(_videoPid), LiveTranscode.Pid(_audioPid),
                _teletext is null ? null : new TeletextChoice(LiveTranscode.Pid(_teletext.Pid), _teletext.Language));
        }

        protected override ValueTask CloseAsync()
        {
            _subscription?.Dispose();
            if (_lease is not null)
            {
                _lease.Session.SignalChanged -= OnSignalChanged;
                _lease.Dispose();
            }
            return ValueTask.CompletedTask;
        }

        /// <summary>The main audio: Dutch (or English) first, never audio description, else the first track.</summary>
        public static PmtStream? ChooseAudio(IReadOnlyList<PmtStream> streams)
        {
            var audio = streams.Where(s => s.Kind == EsKind.Audio && s.Codec is not null).ToList();
            var normal = audio.Where(s => !s.AudioDescription).ToList();
            var pool = normal.Count > 0 ? normal : audio;
            return pool.FirstOrDefault(s => s.Language is "dut" or "nld" or "nl")
                   ?? pool.FirstOrDefault(s => s.Language is null or "und" or "qaa")
                   ?? pool.FirstOrDefault();
        }

        private void OnSignalChanged(bool lost)
        {
            if (lost) InputLost();
            else InputBack();
        }

        private void OnPacket(ReadOnlySpan<byte> packet)
        {
            if (IsEnded) return;
            var pid = TsPacket.Pid(packet);
            byte[] bytes;
            if (pid == SiIds.PatPid)
            {
                // Only our service in the PAT, so ffmpeg sees one programme.
                if (!TsPacket.PayloadUnitStart(packet) || _pat is null) return;
                bytes = _patPackets.Packets(_pat)[0];
            }
            else
            {
                bytes = packet.ToArray();
                if (pid == _pmtPid) WatchPmt(bytes);
                if (pid == _videoPid && TsPacket.HasPayload(bytes))
                {
                    if (TsPacket.Scrambling(bytes) != 0) Interlocked.Increment(ref _scrambled);
                    else Interlocked.Increment(ref _clear);
                }
            }
            Write(bytes);
        }

        private void WatchPmt(byte[] packet)
        {
            _pmtAssembler.Push(packet, section =>
            {
                if (section.Span[0] != SiIds.PmtTable) return;
                var pmt = Pmt.Parse(section.Span);
                if (pmt.ProgramNumber != channel.ServiceId || _pmtVersion < 0 || pmt.Version == _pmtVersion) return;
                _pmtVersion = pmt.Version;
                var video = pmt.Streams.FirstOrDefault(s => s.Kind == EsKind.Video);
                var audio = ChooseAudio(pmt.Streams);
                if (video?.Pid == _videoPid && audio?.Pid == _audioPid) return;
                Logger.LogInformation("Live TV: {Channel} changed its streams; restarting", channel.Name);
                _ = StopAsync("the channel changed its streams; start it again");
            });
        }

        public TunerStreamStatus TunerStatus()
        {
            var s = Status();
            return new TunerStreamStatus(channel.Id, channel.Name, s.StartedAt, s.Viewers, s.BytesIn, s.BytesOut, s.Summary, s.InputLost, s.DiskBytes,
                Viewers.IsHeld);
        }
    }
}

/// <summary>A channel that can't play now, with the message to show (encrypted, moved, no ffmpeg).</summary>
public sealed class ChannelUnavailableException(string message) : Exception(message);
