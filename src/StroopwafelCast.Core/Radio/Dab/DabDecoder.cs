using System.IO.Pipelines;
using StroopwafelCast.Core.Radio.Sdr;

namespace StroopwafelCast.Core.Radio.Dab;

/// <summary>A DAB+ service in an ensemble (a station). <paramref name="SlideChanged"/>: 0 without a picture, another number with each new one.</summary>
public sealed record DabService(int Sid, string Label, bool Audio, string? Dls, long SlideChanged, int Bitrate, string? Pty = null);

/// <summary>
/// An ensemble as the decoder sees it now. <paramref name="CorrectionHz"/>: how far off the stick's frequency is (what the
/// decoder corrects).
/// </summary>
public sealed record DabEnsemble(int Id, string Label, double Snr, IReadOnlyList<DabService> Services, double? CorrectionHz = null);

/// <summary>A station's sound, and how ffmpeg reads it from its standard input.</summary>
public sealed record DabAudio(Stream Stream, IReadOnlyList<string> InputArgs);

/// <summary>A DAB+ decoder on one ensemble: what's in it, a station's sound, its slideshow.</summary>
public interface IDabDecoder : IAsyncDisposable
{
    Task<DabEnsemble?> EnsembleAsync(CancellationToken ct);
    Task<DabAudio?> AudioAsync(int sid, CancellationToken ct);
    Task<(byte[] Bytes, string ContentType)?> SlideAsync(int sid, CancellationToken ct);

    /// <summary>Cancelled when the decoder stopped.</summary>
    CancellationToken Exited { get; }

    /// <summary>What it can say about how it goes, for the log.</summary>
    string Log { get; }
}

/// <summary>Starts DAB+ decoders: our own, or welle-cli.</summary>
public interface IDabDecoders
{
    /// <summary>Why DAB+ can't be decoded, or null.</summary>
    string? Problem { get; }

    /// <summary>
    /// A decoder on the ensemble the stick is tuned to. <paramref name="everyService"/>: read every station at once (the scan, for
    /// their slideshow logos), not only the ones asked for.
    /// </summary>
    Task<IDabDecoder> StartAsync(string channel, IIqSource source, bool everyService, CancellationToken ct);
}

/// <summary>Our own decoder (<see cref="DabReceiver"/>), on the stick's samples in this process.</summary>
public sealed class StickDabDecoders : IDabDecoders
{
    public string? Problem => DabSound.Problem;

    public Task<IDabDecoder> StartAsync(string channel, IIqSource source, bool everyService, CancellationToken ct) =>
        Problem is { } problem ? throw new StationUnavailableException(problem) : Task.FromResult<IDabDecoder>(new StickDabDecoder(source, channel, everyService));
}

/// <summary>
/// An ensemble decoded on the stick's own thread for it. DAB+ comes out as 48 kHz stereo samples, classic DAB as the MP2 it is.
/// </summary>
public sealed class StickDabDecoder : IDabDecoder
{
    private static readonly string[] Samples = ["-f", "s16le", "-ar", "48000", "-ac", "2", "-i", "pipe:0"];
    private static readonly string[] Mp2 = ["-f", "mp3", "-i", "pipe:0"]; // ffmpeg's reader for every layer

    private readonly Lock _gate = new();
    private readonly DabReceiver _receiver = new();
    private readonly Dictionary<int, Station> _stations = [];
    private readonly CancellationTokenSource _exited;
    private readonly IDisposable _subscription;
    private readonly bool _everyService;
    private bool _disposed;

    private sealed class Station : IDisposable
    {
        public readonly List<Pipe> Listeners = [];
        public readonly DabStation Decoder;
        public readonly bool HasSound;

        public Station(bool sound)
        {
            HasSound = sound;
            Decoder = new DabStation(sound ? Send : null);
        }

        private void Send(byte[] sound)
        {
            // Nothing waits here: the pipes have no limit, and what reads them never stops for long.
            for (var i = Listeners.Count - 1; i >= 0; i--)
                if (Listeners[i].Writer.WriteAsync(sound).AsTask().GetAwaiter().GetResult().IsCompleted)
                {
                    Listeners[i].Writer.Complete();
                    Listeners.RemoveAt(i);
                }
        }

        public void Dispose()
        {
            foreach (var pipe in Listeners) pipe.Writer.Complete();
            Listeners.Clear();
            Decoder.Dispose();
        }
    }

    public StickDabDecoder(IIqSource source, string channel, bool everyService)
    {
        _everyService = everyService;
        _exited = CancellationTokenSource.CreateLinkedTokenSource(source.Lost);
        _exited.Token.Register(Close);
        _subscription = source.Subscribe(Process, "DAB+ " + channel);
    }

    public CancellationToken Exited => _exited.Token;

    public string Log
    {
        get
        {
            lock (_gate)
            {
                var d = _receiver.Demodulator;
                return FormattableString.Invariant(
                    $"{(d.Locked ? "in sync" : "no sync")} after {d.Searches} tries, {d.Frames} frames, {_receiver.Fibs.Right} of {_receiver.Fibs.Total} FIBs right, {d.OffsetHz:0} Hz off");
            }
        }
    }

    private void Process(byte[] iq)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _receiver.Process(iq);
            foreach (var service in _receiver.Multiplex.Services.Values)
            {
                if (service.Audio is null) continue;
                var sid = (int)service.Id;
                if (_stations.TryGetValue(sid, out var station)) station.Decoder.SlideshowType = service.SlideshowType;
                else if (_everyService) Add(sid, sound: false);
            }
            foreach (var (sid, station) in _stations)
                if (station.HasSound && station.Listeners.Count == 0) Remove(sid, station);
        }
    }

    private Station Add(int sid, bool sound)
    {
        var station = _stations[sid] = new Station(sound);
        _receiver.Listen((uint)sid, (_, plus, data) => station.Decoder.Add(plus, data));
        return station;
    }

    private void Remove(int sid, Station station)
    {
        _receiver.Leave((uint)sid);
        _stations.Remove(sid);
        station.Dispose();
    }

    public Task<DabEnsemble?> EnsembleAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            var (multiplex, demodulator) = (_receiver.Multiplex, _receiver.Demodulator);
            if (multiplex.Services.Count == 0) return Task.FromResult<DabEnsemble?>(null);
            var services = multiplex.Services.Values.Select(s =>
            {
                var station = _stations.GetValueOrDefault((int)s.Id)?.Decoder;
                var bitrate = s.Audio is { } audio ? multiplex.Subchannels.GetValueOrDefault(audio.Subchannel)?.Bitrate ?? 0 : 0;
                return new DabService((int)s.Id, s.Label, s.Audio is not null, string.IsNullOrWhiteSpace(station?.Text) ? null : station.Text, station?.Slides ?? 0,
                    bitrate, s.ProgrammeType);
            }).ToList();
            return Task.FromResult<DabEnsemble?>(new DabEnsemble(multiplex.Id, multiplex.Label, demodulator.Locked ? Math.Round(demodulator.SnrDb, 1) : 0, services,
                demodulator.Locked ? demodulator.OffsetHz : null));
        }
    }

    public Task<DabAudio?> AudioAsync(int sid, CancellationToken ct)
    {
        lock (_gate)
        {
            if (_disposed || _receiver.Multiplex.Services.GetValueOrDefault((uint)sid)?.Audio is not { } audio) return Task.FromResult<DabAudio?>(null);
            if (_stations.TryGetValue(sid, out var station) && !station.HasSound) Remove(sid, station);
            if (station is not { HasSound: true }) station = Add(sid, sound: true);
            var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 0, resumeWriterThreshold: 0, useSynchronizationContext: false));
            station.Listeners.Add(pipe);
            return Task.FromResult<DabAudio?>(new DabAudio(pipe.Reader.AsStream(), audio.Plus ? Samples : Mp2));
        }
    }

    public Task<(byte[] Bytes, string ContentType)?> SlideAsync(int sid, CancellationToken ct)
    {
        lock (_gate) return Task.FromResult(_stations.GetValueOrDefault(sid)?.Decoder.Slide);
    }

    private void Close()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var station in _stations.Values) station.Dispose();
            _stations.Clear();
        }
    }

    public async ValueTask DisposeAsync()
    {
        _subscription.Dispose();
        await _exited.CancelAsync();
        Close();
    }
}

/// <summary>
/// The decoder's frequency correction once it has settled. While welle-cli syncs it jumps around (−21 kHz, 10 kHz, then
/// 690 Hz), so a reading counts once the stations are known and it's within 30 Hz of the one before.
/// </summary>
public sealed class SettledCorrection
{
    private double? _last;

    public double? Next(DabEnsemble? ensemble)
    {
        var previous = _last;
        _last = ensemble?.CorrectionHz;
        if (ensemble is not { CorrectionHz: { } now } || previous is not { } before || ensemble.Services.Count == 0 || ensemble.Snr < 5) return null;
        return Math.Abs(now - before) <= 30 ? now : null;
    }
}
