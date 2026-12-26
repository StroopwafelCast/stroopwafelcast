using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Threading.Channels;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.LiveTv;
using StroopwafelCast.Core.Radio.Dab;
using StroopwafelCast.Core.Radio.Fm;
using StroopwafelCast.Core.Radio.Sdr;
using Microsoft.Extensions.Logging;

namespace StroopwafelCast.Core.Radio;

/// <summary>
/// The radio sticks and what each is tuned to. A stick sees ~2 MHz at once: one window, either a DAB+ ensemble (all its
/// stations, through <see cref="DabDecoder"/>) or an FM centre with the stations within ±0.8 MHz (each with its
/// own demodulator). Listeners join a window that holds their station; a free stick tunes; otherwise "busy". A stick
/// is opened only while used and closed <see cref="Linger"/> after its last listener (so other SDR tools can use it), unless its
/// tuner is always on (<see cref="RadioKeeper"/>).
/// Each stick's clock error (ppm) is learned from DAB+ and set on the stick before every tune.
/// </summary>
public sealed class RadioPool(IRadioBackend backend, TimeProvider time, ILoggerFactory loggers) : IRadioTuners, IDisposable
{
    public static TimeSpan Linger { get; set; } = TimeSpan.FromSeconds(45);
    public static TimeSpan DabAudioTimeout { get; set; } = TimeSpan.FromSeconds(10);
    public const int FmRate = 1_920_000;
    public const int DabRate = 2_048_000;
    public const int FmGain = 297; // tenths of a dB: the R820T's AGC overloads on strong local FM
    public const double FmReach = 800_000; // usable either side of the centre
    public const double FmDcGap = 150_000; // kept clear of the centre (the stick's DC spike)

    private readonly ILogger _logger = loggers.CreateLogger<RadioPool>();
    private readonly ConcurrentDictionary<string, Stick> _sticks = new();
    private readonly ConcurrentDictionary<string, int> _corrections = new();
    private readonly ConcurrentDictionary<string, long> _lastTuned = new();
    private readonly ConcurrentDictionary<string, bool> _unreachable = new(); // sticks on other devices that didn't answer last time
    private IReadOnlyList<RadioDevice> _devices = [];

    public IRadioBackend Backend => backend;
    public IReadOnlyList<RadioDevice> Devices => _devices;

    /// <summary>A stick on another device counts as connected until it doesn't answer: asking it would take it from other programs.</summary>
    public bool IsConnected(string key) => NetworkStick.IsKey(key) ? !_unreachable.ContainsKey(key) : _devices.Any(d => d.Key == key);

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    /// <summary>Looks for sticks (every few seconds while a radio tuner exists, and when the add dialog asks).</summary>
    public IReadOnlyList<RadioDevice> Discover()
    {
        // An open stick isn't listed by librtlsdr as free, but it's there: keep it.
        var found = backend.Discover().ToList();
        foreach (var stick in _sticks.Values)
            if (stick.Source is not null && !NetworkStick.IsKey(stick.Device.Key) && found.All(d => d.Key != stick.Device.Key))
                found.Add(stick.Device);
        _devices = found;
        return found;
    }

    // ---- Frequency correction ---------------------------------------------------------------------------------------

    /// <summary>A stick's frequency correction (ppm) as known now: learned from DAB+, or the stored one.</summary>
    public int? CorrectionOf(string key) => _corrections.TryGetValue(key, out var ppm) ? ppm : null;

    /// <summary>The stored correction (a radio tuner's), unless one was learned since startup.</summary>
    public void Known(string key, int? ppm)
    {
        if (ppm is { } p) _corrections.TryAdd(key, p);
    }

    /// <summary>
    /// The correction to use, from what the DAB+ decoder corrects (<paramref name="correctionHz"/>) with the stick at
    /// <paramref name="applied"/> ppm; null to keep it. Whole ppm (what librtlsdr takes), once it's 0.75 ppm or more off.
    /// </summary>
    public static int? Learn(int applied, long frequencyHz, double correctionHz)
    {
        if (frequencyHz <= 0 || Math.Abs(correctionHz) > 50_000) return null;
        var off = correctionHz / frequencyHz * 1e6;
        if (Math.Abs(off) < 0.75) return null;
        var ppm = applied - (int)Math.Round(off);
        return Math.Abs(ppm) <= 200 ? ppm : null;
    }

    private void LearnFrom(Stick stick, long frequencyHz, double correctionHz)
    {
        if (Learn(stick.AppliedPpm, frequencyHz, correctionHz) is not { } ppm || CorrectionOf(stick.Device.Key) == ppm) return;
        _corrections[stick.Device.Key] = ppm;
        _logger.LogInformation("Radio: {Device} is {Ppm} ppm off ({Hz:0} Hz at {Mhz} MHz); corrected from its next tune",
            stick.Device.Name, -ppm, correctionHz, (frequencyHz / 1e6).ToString("0.000", CultureInfo.InvariantCulture));
    }

    /// <summary>Sets the known correction on the stick (before tuning it).</summary>
    private void Correct(Stick stick, IIqSource source)
    {
        var ppm = CorrectionOf(stick.Device.Key) ?? 0;
        if (stick.AppliedPpm == ppm) return;
        source.SetFrequencyCorrection(ppm);
        stick.AppliedPpm = ppm;
    }

    private Stick StickFor(string key)
    {
        var device = NetworkStick.IsKey(key) ? NetworkStick.Device(key) : _devices.FirstOrDefault(d => d.Key == key) ?? Discover().FirstOrDefault(d => d.Key == key)
            ?? throw new StationUnavailableException("The radio tuner isn't connected.");
        return _sticks.GetOrAdd(key, _ => new Stick(device));
    }

    /// <summary>
    /// Connects to a stick on another device and leaves it again; throws <see cref="RadioTunerException"/> when that
    /// fails. Returns whether it can receive DAB+.
    /// </summary>
    public async Task<bool> CheckAsync(string key)
    {
        if (_sticks.TryGetValue(key, out var stick) && stick.Source is { Lost.IsCancellationRequested: false } open) return open.CanDab;
        var dab = await Task.Run(() =>
        {
            using var source = backend.Open(NetworkStick.Device(key));
            return source.CanDab;
        });
        _unreachable.TryRemove(key, out _);
        return dab;
    }

    /// <summary>What a stick is doing, for the admin.</summary>
    public string? Describe(string key) => _sticks.TryGetValue(key, out var stick) ? stick.Describe() : null;

    // ---- Listening ------------------------------------------------------------------------------------------------

    public async Task<IRadioInput> OpenAsync(RadioStationInfo station, NowPlaying now, CancellationToken ct)
    {
        var stick = StickFor(station.DeviceKey!);
        var order = Order(station);
        if (order.Count == 0) throw new StationUnavailableException("This station has no reception left: scan for stations again.");
        await stick.Gate.WaitAsync(ct);
        try
        {
            if (stick.Taken is { } taken) throw new RadioTunerBusyException($"The radio tuner is {taken}; try again in a minute.", stick.Device.Key);
            // Join what the stick is tuned to.
            switch (stick.Window)
            {
                case DabWindow dabWindow when order.FirstOrDefault(r => r.Band == RadioBand.Dab && r.Label == dabWindow.Channel) is { } dabHere
                                              && !dabWindow.Decoder.Exited.IsCancellationRequested:
                    return Remember(stick, await DabInputAsync(stick, dabWindow, station, dabHere, now, ct));
                case FmWindow fmWindow when order.FirstOrDefault(r => r.Band == RadioBand.Fm && fmWindow.Fits(r.FrequencyHz)) is { } fmHere:
                    return Remember(stick, FmInput(stick, fmWindow, station, fmHere, now));
            }
            if (stick.Window is not null && stick.Leases > 0)
                throw new RadioTunerBusyException($"The radio tuner is busy: {stick.Describe()}.", stick.Device.Key);

            // Tune: the best reception first; DAB+ that gives no sound falls back to FM.
            foreach (var reception in order)
            {
                CloseWindow(stick);
                try
                {
                    if (reception.Band == RadioBand.Dab)
                    {
                        var window = OpenDab(stick, reception.Label, reception.FrequencyHz);
                        return Remember(stick, await DabInputAsync(stick, window, station, reception, now, ct));
                    }
                    var fm = OpenFm(stick, reach => Centre(reception.FrequencyHz, station.FmNeighbours ?? [], reach));
                    return Remember(stick, FmInput(stick, fm, station, reception, now));
                }
                catch (StationUnavailableException ex) when (reception != order[^1])
                {
                    _logger.LogInformation("Radio: {Station} on {Reception}: {Message}; trying its next reception", station.Name, reception.Label, ex.Message);
                }
            }
            throw new StationUnavailableException("The station can't be received now.");
        }
        finally
        {
            stick.Gate.Release();
        }
    }

    /// <summary>DAB+ first when it came in well (unless the admin prefers FM), then FM, then weak DAB+.</summary>
    public static List<RadioReceptionInfo> Order(RadioStationInfo station) =>
    [
        .. station.Receptions.Where(r => r.Band == RadioBand.Dab && r.Quality == ReceptionQuality.Good && !station.PreferFm),
        .. station.Receptions.Where(r => r.Band == RadioBand.Fm).OrderByDescending(r => r.SignalDb ?? 0),
        .. station.Receptions.Where(r => r.Band == RadioBand.Dab && (r.Quality == ReceptionQuality.Weak || station.PreferFm)),
    ];

    /// <summary>
    /// An FM window's centre for a station: it must be 0.15 MHz to <paramref name="reach"/> from the centre; among those, the centre that also
    /// covers the most other known FM stations of this tuner (so they can play at the same time).
    /// </summary>
    public static long Centre(long frequency, IReadOnlyList<long> neighbours, double reach = FmReach)
    {
        var middle = Math.Min(400_000, (FmDcGap + reach) / 2);
        var best = frequency + 300_000L;
        var bestScore = -1;
        for (var offset = -(long)reach / 25_000 * 25_000; offset <= reach; offset += 25_000)
        {
            if (Math.Abs(offset) < FmDcGap) continue;
            var centre = frequency - offset;
            var score = neighbours.Count(n => Math.Abs(n - centre) is var d && d >= FmDcGap && d <= reach) * 4
                        - (int)(Math.Abs(Math.Abs(offset) - middle) / 100_000); // all else equal: away from both edges
            if (score <= bestScore) continue;
            bestScore = score;
            best = centre;
        }
        return best;
    }

    private FmWindow OpenFm(Stick stick, Func<double, long> centreFor)
    {
        var source = OpenSource(stick);
        var centre = centreFor(source.FmReach);
        source.SetGain(FmGain);
        Correct(stick, source);
        source.Tune(centre, FmRate);
        var window = new FmWindow(centre, source.FmReach);
        stick.Window = window;
        _logger.LogInformation("Radio: {Device} on FM around {Centre} MHz", stick.Device.Name, (centre / 1e6).ToString("0.000", CultureInfo.InvariantCulture));
        return window;
    }

    private IRadioInput FmInput(Stick stick, FmWindow window, RadioStationInfo station, RadioReceptionInfo reception, NowPlaying now)
    {
        Interlocked.Increment(ref stick.Leases);
        return new FmInput(stick.Source!, window, reception, now, time, () => Release(stick));
    }

    private DabWindow OpenDab(Stick stick, string channel, long frequency)
    {
        var source = OpenSource(stick);
        source.SetGain(null); // automatic: weak ensembles come in best with it
        Correct(stick, source);
        source.Tune(frequency, DabRate);
        if (DabSound.Problem is { } problem) throw new StationUnavailableException(problem);
        var window = new DabWindow(channel, frequency, new DabDecoder(source, channel));
        stick.Window = window;
        _logger.LogInformation("Radio: {Device} on DAB+ {Channel}", stick.Device.Name, channel);
        return window;
    }

    private async Task<IRadioInput> DabInputAsync(Stick stick, DabWindow window, RadioStationInfo station, RadioReceptionInfo reception, NowPlaying now,
        CancellationToken ct)
    {
        var sid = station.ServiceId ?? throw new StationUnavailableException("This station has no service id; scan for stations again.");
        // Counted before it opens: a failed open releases it again.
        Interlocked.Increment(ref stick.Leases);
        return await DabInput.OpenAsync(window, sid, now, time, DabAudioTimeout, () => Release(stick),
            correctionHz => LearnFrom(stick, window.Frequency, correctionHz), ct);
    }

    private IIqSource OpenSource(Stick stick)
    {
        if (stick.Source is { Lost.IsCancellationRequested: false } open) return open;
        stick.Source?.Dispose();
        try
        {
            stick.Source = backend.Open(stick.Device);
            stick.AppliedPpm = 0; // a stick opens uncorrected
            _unreachable.TryRemove(stick.Device.Key, out _);
        }
        catch (RadioTunerException ex)
        {
            stick.Source = null;
            _unreachable[stick.Device.Key] = true;
            throw new StationUnavailableException(ex.Message);
        }
        return stick.Source;
    }

    private void Release(Stick stick)
    {
        if (Interlocked.Decrement(ref stick.Leases) <= 0)
        {
            Interlocked.Exchange(ref stick.Leases, 0);
            stick.IdleSince = Now;
        }
    }

    private static void CloseWindow(Stick stick)
    {
        if (stick.Window is DabWindow dab) dab.Decoder.Dispose();
        stick.Window = null;
    }

    /// <summary>Closes sticks nobody listens to any more (called every second).</summary>
    public async Task SweepAsync()
    {
        var now = Now;
        foreach (var stick in _sticks.Values)
        {
            if (stick.Leases > 0 || stick.Taken is not null || stick.Source is null || now - stick.IdleSince < Linger) continue;
            if (!await stick.Gate.WaitAsync(0)) continue;
            try
            {
                if (stick.Leases > 0 || stick.Taken is not null) continue;
                CloseWindow(stick);
                stick.Source?.Dispose();
                stick.Source = null;
                _logger.LogInformation("Radio: {Device} closed (nobody listens)", stick.Device.Name);
            }
            finally
            {
                stick.Gate.Release();
            }
        }
    }

    /// <summary>
    /// An ensemble's decoder, to read pictures from next to whoever listens; with <paramref name="tune"/>, a stick nobody uses is tuned
    /// to it. Null while the stick does something else. Ask again every second: it holds nothing, so whoever wants the stick takes it.
    /// </summary>
    public async Task<DabDecoder?> BorrowAsync(string key, string channel, long frequency, bool tune, CancellationToken ct)
    {
        var stick = StickFor(key);
        await stick.Gate.WaitAsync(ct);
        try
        {
            if (stick.Taken is not null) return null;
            if (stick.Window is DabWindow window && window.Channel == channel && !window.Decoder.Exited.IsCancellationRequested)
            {
                stick.IdleSince = Now;
                return window.Decoder;
            }
            if (!tune || stick.Leases > 0) return null;
            CloseWindow(stick);
            stick.IdleSince = Now;
            return OpenDab(stick, channel, frequency).Decoder;
        }
        finally
        {
            stick.Gate.Release();
        }
    }

    // ---- Always on --------------------------------------------------------------------------------------------------

    /// <summary>What someone listened to last since the start: a DAB+ ensemble's frequency, or an FM window's centre.</summary>
    public long? LastTuned(string key) => _lastTuned.TryGetValue(key, out var hz) ? hz : null;

    private IRadioInput Remember(Stick stick, IRadioInput input)
    {
        if (stick.Window switch { DabWindow d => d.Frequency, FmWindow f => f.Centre, _ => (long?)null } is { } hz) _lastTuned[stick.Device.Key] = hz;
        return input;
    }

    /// <summary>
    /// Keeps a stick that nobody uses open and tuned to <paramref name="frequency"/> (a DAB+ ensemble's, or an FM window's centre). Ask
    /// again every second: it holds nothing, so whoever wants the stick takes it.
    /// </summary>
    public async Task StandByAsync(string key, long frequency, CancellationToken ct)
    {
        var stick = StickFor(key);
        if (!await stick.Gate.WaitAsync(0, ct)) return; // someone is taking it
        try
        {
            if (stick.Taken is not null || stick.Leases > 0) return;
            stick.IdleSince = Now;
            var there = stick.Source is { Lost.IsCancellationRequested: false } && stick.Window switch
            {
                DabWindow d => d.Frequency == frequency && !d.Decoder.Exited.IsCancellationRequested,
                FmWindow f => f.Centre == frequency,
                _ => false,
            };
            if (there) return;
            CloseWindow(stick);
            if (DabChannels.At(frequency) is { } channel) OpenDab(stick, channel, frequency);
            else OpenFm(stick, _ => frequency);
        }
        finally
        {
            stick.Gate.Release();
        }
    }

    // ---- Scanning ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// The stick for a scan (or for placing its antenna: <paramref name="use"/> says it, "The radio tuner is …"), only
    /// while nobody listens: tune it yourself; dispose to give it back.
    /// </summary>
    public async Task<ScanTuner> TakeForScanAsync(string key, CancellationToken ct, string use = "scanning for stations")
    {
        var stick = StickFor(key);
        await stick.Gate.WaitAsync(ct);
        try
        {
            if (stick.Leases > 0) throw new RadioTunerBusyException($"The radio tuner is busy: {stick.Describe()}. Try again when nobody listens.", key);
            if (stick.Taken is { } taken) throw new RadioTunerBusyException($"The radio tuner is {taken}.", key);
            CloseWindow(stick);
            var source = OpenSource(stick);
            stick.Taken = use;
            return new ScanTuner(this, stick, source);
        }
        finally
        {
            stick.Gate.Release();
        }
    }

    public sealed class ScanTuner(RadioPool pool, Stick stick, IIqSource source) : IAsyncDisposable
    {
        public IIqSource Source => source;

        /// <summary>Samples of a window: tuned, settled, then <paramref name="seconds"/> of I/Q.</summary>
        public async Task<byte[]> CaptureAsync(long centre, int rate, double seconds, CancellationToken ct)
        {
            pool.Correct(stick, source);
            source.Tune(centre, rate);
            var wanted = (int)(seconds * rate) * 2;
            var settle = rate / 20 * 2; // 50 ms after the stick's own retune (it drops what was in flight)
            var buffer = new byte[wanted];
            var got = 0;
            var skipped = 0;
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var subscription = source.Subscribe(samples =>
            {
                var span = samples.AsSpan();
                if (skipped < settle)
                {
                    var skip = Math.Min(settle - skipped, span.Length);
                    skipped += skip;
                    span = span[skip..];
                }
                if (span.Length == 0 || got >= wanted) return;
                var n = Math.Min(span.Length, wanted - got);
                span[..n].CopyTo(buffer.AsSpan(got));
                got += n;
                if (got >= wanted) done.TrySetResult();
            }, "scan");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(seconds + 5));
            try
            {
                await done.Task.WaitAsync(timeout.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new StationUnavailableException("The radio tuner stopped delivering samples.");
            }
            return buffer;
        }

        /// <summary>A decoder on an ensemble through this stick, reading every station's pictures.</summary>
        public DabDecoder Decode(string channel, long frequency)
        {
            source.SetGain(null);
            pool.Correct(stick, source);
            source.Tune(frequency, DabRate);
            return new DabDecoder(source, channel, everyService: true);
        }

        /// <summary>What the decoder corrects on an ensemble at <paramref name="frequencyHz"/>: the stick's error, for the next tunes.</summary>
        public void Learn(long frequencyHz, double correctionHz) => pool.LearnFrom(stick, frequencyHz, correctionHz);

        public ValueTask DisposeAsync()
        {
            stick.Taken = null;
            stick.IdleSince = pool.Now;
            return ValueTask.CompletedTask;
        }
    }

    public void Dispose()
    {
        foreach (var stick in _sticks.Values)
        {
            CloseWindow(stick);
            stick.Source?.Dispose();
        }
    }

    // ---- State ------------------------------------------------------------------------------------------------------

    public sealed class Stick(RadioDevice device)
    {
        public RadioDevice Device { get; } = device;
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public IIqSource? Source { get; set; }
        public object? Window { get; set; }
        public int Leases;

        /// <summary>What the stick is taken for ("scanning for stations"); nobody can listen then.</summary>
        public string? Taken { get; set; }

        public DateTime IdleSince { get; set; }

        /// <summary>The frequency correction (ppm) set on the open stick.</summary>
        public int AppliedPpm { get; set; }

        public string Describe() => Window switch
        {
            _ when Taken is not null => Taken,
            DabWindow d => $"DAB+ {d.Channel}",
            FmWindow f => $"FM around {(f.Centre / 1e6).ToString("0.0", CultureInfo.InvariantCulture)} MHz",
            _ => "free",
        };
    }

    public sealed class FmWindow(long centre, double reach = FmReach)
    {
        public long Centre { get; } = centre;

        public bool Fits(long frequency) => Math.Abs(frequency - Centre) is var d && d >= FmDcGap && d <= reach;
    }

    public sealed record DabWindow(string Channel, long Frequency, DabDecoder Decoder);
}

/// <summary>An FM station from a stick's window: our demodulator → 48 kHz stereo PCM; RDS text into now playing.</summary>
public sealed class FmInput : IRadioInput
{
    private readonly Channel<byte[]> _pcm = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(500) { SingleReader = true, FullMode = BoundedChannelFullMode.DropWrite });
    private readonly CancellationTokenSource _ended;
    private readonly IDisposable _subscription;
    private readonly Action _release;
    private readonly FmReceiver _receiver;
    private int _disposed;

    public FmInput(IIqSource source, RadioPool.FmWindow window, RadioReceptionInfo reception, NowPlaying now, TimeProvider time, Action release)
    {
        _release = release;
        _ended = CancellationTokenSource.CreateLinkedTokenSource(source.Lost);
        _ended.Token.Register(() => _pcm.Writer.TryComplete());
        _receiver = new FmReceiver(reception.FrequencyHz - window.Centre, RadioPool.FmRate);
        _receiver.Rds.NowPlaying += text => now.Add(text, time.GetUtcNow().UtcDateTime);
        var pcm = new List<byte>(32 * 1024);
        var lastSignal = DateTime.MinValue;
        _subscription = source.Subscribe(iq =>
        {
            pcm.Clear();
            _receiver.Process(iq, pcm);
            if (pcm.Count > 0) _pcm.Writer.TryWrite([.. pcm]);
            var at = time.GetUtcNow().UtcDateTime;
            if (at - lastSignal >= TimeSpan.FromSeconds(1))
            {
                lastSignal = at;
                now.SetSignal(SignalBars.Fm(_receiver.QualityDb), at);
            }
        }, $"FM {reception.Label}");
        Summary = $"FM {(reception.FrequencyHz / 1e6).ToString("0.0#", CultureInfo.InvariantCulture)} MHz";
        if (source.Lost.IsCancellationRequested) EndReason = "the radio tuner was unplugged";
        source.Lost.Register(() => EndReason ??= "the radio tuner was unplugged");
    }

    public IReadOnlyList<string> InputArgs { get; } = ["-f", "s16le", "-ar", "48000", "-ac", "2", "-i", "pipe:0"];
    public ChannelReader<byte[]> Data => _pcm.Reader;
    public string Summary { get; }
    public CancellationToken Ended => _ended.Token;
    public string? EndReason { get; private set; }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return ValueTask.CompletedTask;
        EndReason ??= "stopped";
        _subscription.Dispose();
        _pcm.Writer.TryComplete();
        _ended.Cancel();
        _release();
        return ValueTask.CompletedTask;
    }
}
