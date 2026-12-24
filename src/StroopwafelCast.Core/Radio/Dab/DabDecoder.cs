using System.Threading.Channels;
using StroopwafelCast.Core.Radio.Sdr;

namespace StroopwafelCast.Core.Radio.Dab;

/// <summary>
/// A service in an ensemble (a station). <paramref name="Slides"/>: how many different pictures it sent.
/// <paramref name="SoundRight"/>: how much of its sound came in right (0 to 1), when the decoder reads it.
/// </summary>
public sealed record DabService(int Sid, string Label, bool Audio, string? Dls, int Slides, int Bitrate, string? Pty = null, double? SoundRight = null);

/// <summary>
/// An ensemble as the decoder sees it now. <paramref name="CorrectionHz"/>: how far off the stick's frequency is (what the
/// decoder corrects), once it's sure.
/// </summary>
public sealed record DabEnsemble(int Id, string Label, double Snr, IReadOnlyList<DabService> Services, double? CorrectionHz = null);

/// <summary>A station's sound, and how ffmpeg reads it from its standard input. Dispose it to stop listening.</summary>
public sealed class DabSoundStream : IDisposable
{
    private static readonly string[] Samples = ["-f", "s16le", "-ar", "48000", "-ac", "2", "-i", "pipe:0"];
    private static readonly string[] Mp2 = ["-f", "mp3", "-i", "pipe:0"]; // ffmpeg's reader for every layer

    // 24 ms or 120 ms each: at least ten seconds.
    private readonly Channel<byte[]> _sound = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(500) { SingleReader = true, FullMode = BoundedChannelFullMode.DropWrite });

    internal DabSoundStream(bool plus, TimeSpan behind)
    {
        InputArgs = plus ? Samples : Mp2;
        Behind = behind;
    }

    /// <summary>How long before it was asked for its sound starts.</summary>
    public TimeSpan Behind { get; }

    public IReadOnlyList<string> InputArgs { get; }
    public ChannelReader<byte[]> Data => _sound.Reader;
    internal bool Stopped { get; private set; }

    internal void Send(byte[] sound) => _sound.Writer.TryWrite(sound);

    public void Dispose()
    {
        Stopped = true;
        _sound.Writer.TryComplete();
    }
}

/// <summary>
/// One ensemble on a stick that is tuned to it: what's in it, and the sound, texts and pictures of its stations. The samples are
/// decoded on the stick's own thread for it (<see cref="DabReceiver"/>).
/// </summary>
public sealed class DabDecoder : IDisposable
{
    /// <summary>What <see cref="DabDemodulator.SnrDb"/> reads above <see cref="NullSymbols.SnrDb"/>, the scale of the antenna's meter and the bars.</summary>
    private const double AboveNullSymbols = 2.5;

    private readonly Lock _gate = new();
    private const int History = 200; // CIFs: 4.8 s, what a player needs before it starts

    private readonly DabReceiver _receiver;
    private readonly Dictionary<int, Station> _stations = [];
    private readonly CancellationTokenSource _exited;
    private readonly IDisposable _subscription;
    private readonly bool _everyService;
    private HashSet<int> _pictures = [];
    private bool _closed;

    private sealed class Station(bool plus, bool sound) : IDisposable
    {
        public bool Plus => plus;
        public bool HasSound => sound;
        public List<DabSoundStream> Listeners { get; } = [];
        public DabStation Decoder { get; private set; } = null!;

        public Station Start()
        {
            Decoder = new DabStation(sound ? pcm => Listeners.ForEach(l => l.Send(pcm)) : null);
            return this;
        }

        public void Dispose()
        {
            foreach (var listener in Listeners) listener.Dispose();
            Decoder.Dispose();
        }
    }

    /// <param name="everyService">Read every station (the scan, for how their sound comes in), not only the ones listened to.</param>
    public DabDecoder(IIqSource source, string channel, bool everyService = false)
    {
        _everyService = everyService;
        _receiver = new DabReceiver(everyService ? 0 : History);
        _exited = CancellationTokenSource.CreateLinkedTokenSource(source.Lost);
        _exited.Token.Register(Close);
        _subscription = source.Subscribe(Process, "DAB+ " + channel);
    }

    /// <summary>Cancelled when the stick is gone or the decoder stopped.</summary>
    public CancellationToken Exited => _exited.Token;

    /// <summary>How it goes with one station, for the log: the signal, and how much of its sound was right.</summary>
    public string Describe(int sid)
    {
        lock (_gate)
        {
            var known = _receiver.Multiplex.Services.ContainsKey((uint)sid);
            var (good, bad) = _stations.GetValueOrDefault(sid)?.Decoder.Units ?? default;
            var snr = _receiver.Demodulator.Locked ? _receiver.Demodulator.SnrDb - AboveNullSymbols : 0;
            return FormattableString.Invariant(
                $"{this}, SNR {snr:0.0} dB, {(known ? "station found" : "station not found")}, {good} pieces of sound right and {bad} damaged");
        }
    }

    /// <summary>How it goes, for the log.</summary>
    public override string ToString()
    {
        lock (_gate)
        {
            var d = _receiver.Demodulator;
            return FormattableString.Invariant(
                $"{(d.Locked ? "in sync" : "no sync")} after {d.Searches} tries, {d.Frames} frames, {_receiver.Fibs.Right} of {_receiver.Fibs.Total} FIBs right, {d.OffsetHz:0} Hz off");
        }
    }

    private void Process(byte[] iq)
    {
        lock (_gate)
        {
            if (_closed) return;
            _receiver.Process(iq);
            foreach (var service in _receiver.Multiplex.Services.Values)
            {
                if (service.Audio is not { } audio) continue;
                var sid = (int)service.Id;
                // Another kind of sound: whoever listens has to start again.
                if (_stations.TryGetValue(sid, out var station) && station.Plus != audio.Plus)
                {
                    Remove(sid, station);
                    station = null;
                }
                if (station is null && (_everyService || _pictures.Contains(sid))) station = Add(sid, audio.Plus, sound: false);
                if (station is not null) station.Decoder.SlideshowType = service.SlideshowType;
            }
            foreach (var (sid, station) in _stations)
                if (station.HasSound && station.Listeners.RemoveAll(l => l.Stopped) > 0 && station.Listeners.Count == 0) Remove(sid, station);
        }
    }

    /// <summary>The stations to read the pictures of as well, next to the ones listened to.</summary>
    public void ReadPictures(HashSet<int> sids)
    {
        lock (_gate)
        {
            _pictures = sids;
            foreach (var (sid, station) in _stations)
                if (!station.HasSound && !_everyService && !sids.Contains(sid)) Remove(sid, station);
        }
    }

    private Station Add(int sid, bool plus, bool sound)
    {
        var station = _stations[sid] = new Station(plus, sound).Start();
        _receiver.Listen((uint)sid, (_, isPlus, data) => station.Decoder.Add(isPlus, data), fromHistory: sound);
        return station;
    }

    private void Remove(int sid, Station station)
    {
        _receiver.Leave((uint)sid);
        _stations.Remove(sid);
        station.Dispose();
    }

    /// <summary>What's in the ensemble as known now; null before anything is.</summary>
    public DabEnsemble? Ensemble
    {
        get
        {
            lock (_gate)
            {
                var (multiplex, demodulator) = (_receiver.Multiplex, _receiver.Demodulator);
                if (multiplex.Services.Count == 0) return null;
                var services = multiplex.Services.Values.Select(s =>
                {
                    var station = _stations.GetValueOrDefault((int)s.Id)?.Decoder;
                    var bitrate = s.Audio is { } audio ? multiplex.Subchannels.GetValueOrDefault(audio.Subchannel)?.Bitrate ?? 0 : 0;
                    return new DabService((int)s.Id, s.Label, s.Audio is not null, string.IsNullOrWhiteSpace(station?.Text) ? null : station.Text,
                        station?.Slides ?? 0, bitrate, s.ProgrammeType, station?.SoundRight);
                }).ToList();
                return new DabEnsemble(multiplex.Id, multiplex.Label, demodulator.Locked ? Math.Round(demodulator.SnrDb - AboveNullSymbols, 1) : 0, services,
                    demodulator is { Locked: true, Frames: >= 10 } ? demodulator.OffsetHz : null);
            }
        }
    }

    /// <summary>A station's sound, from as far back as is kept; null while the ensemble doesn't have it (yet).</summary>
    public DabSoundStream? Listen(int sid)
    {
        lock (_gate)
        {
            if (_closed || _receiver.Multiplex.Services.GetValueOrDefault((uint)sid)?.Audio is not { } audio) return null;
            if (_stations.TryGetValue(sid, out var station) && !station.HasSound)
            {
                Remove(sid, station);
                station = null;
            }
            var behind = station is null ? _receiver.History : TimeSpan.Zero;
            station ??= Add(sid, audio.Plus, sound: true);
            var stream = new DabSoundStream(audio.Plus, behind);
            station.Listeners.Add(stream);
            return stream;
        }
    }

    /// <summary>The last picture of a station's slideshow.</summary>
    public (byte[] Bytes, string ContentType)? Slide(int sid)
    {
        lock (_gate) return _stations.GetValueOrDefault(sid)?.Decoder.Slide;
    }

    private void Close()
    {
        lock (_gate)
        {
            if (_closed) return;
            _closed = true;
            foreach (var station in _stations.Values) station.Dispose();
            _stations.Clear();
        }
    }

    public void Dispose()
    {
        _subscription.Dispose();
        _exited.Cancel();
        Close();
    }
}
