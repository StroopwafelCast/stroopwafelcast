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
/// stations, through welle-cli and our rtl_tcp server) or an FM centre with the stations within ±0.8 MHz (each with its
/// own demodulator). Listeners join a window that holds their station; a free stick tunes; otherwise "busy". A stick
/// is opened only while used and closed <see cref="Linger"/> after its last listener (so other SDR tools can use it).
/// Each stick's clock error (ppm) is learned from welle-cli and set on the stick before every tune: welle-cli corrects
/// an offset beyond ±500 Hz only in guessed 1 kHz steps, and on a weak signal it guessed wrong and needed 5–25 s to sync
/// (this stick, 3 ppm off: 690 Hz at 11C); corrected, it syncs within a second.
/// </summary>
public sealed class RadioPool(IRadioBackend backend, IDabDecoders dab, TimeProvider time, ILoggerFactory loggers) : IRadioTuners, IDisposable
{
    public static TimeSpan Linger { get; set; } = TimeSpan.FromSeconds(45);
    public static TimeSpan DabAudioTimeout { get; set; } = TimeSpan.FromSeconds(25);
    public const int FmRate = 1_920_000;
    public const int DabRate = 2_048_000;
    public const int FmGain = 297; // tenths of a dB: the R820T's AGC overloads on strong local FM
    public const double FmReach = 800_000; // usable either side of the centre
    public const double FmDcGap = 150_000; // kept clear of the centre (the stick's DC spike)

    private readonly ILogger _logger = loggers.CreateLogger<RadioPool>();
    private readonly ConcurrentDictionary<string, Stick> _sticks = new();
    private readonly ConcurrentDictionary<string, int> _corrections = new();
    private readonly ConcurrentDictionary<string, bool> _unreachable = new(); // sticks on other devices that didn't answer last time
    private IReadOnlyList<RadioDevice> _devices = [];

    public IRadioBackend Backend => backend;
    private ILoggerFactory Loggers => loggers;
    public IDabDecoders Dab => dab;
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
    /// The correction to use, from what welle-cli corrects (<paramref name="correctionHz"/>) with the stick at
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
        _logger.LogInformation("Radio: {Device} is {Ppm} ppm off (welle-cli corrected {Hz:0} Hz at {Mhz} MHz); corrected from its next tune",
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

    /// <summary>Connects to a stick on another device and leaves it again; throws <see cref="RadioTunerException"/> when that fails.</summary>
    public async Task CheckAsync(string key)
    {
        if (_sticks.TryGetValue(key, out var stick) && stick.Source is { Lost.IsCancellationRequested: false }) return;
        await Task.Run(() => backend.Open(NetworkStick.Device(key)).Dispose());
        _unreachable.TryRemove(key, out _);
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
                    return await DabInputAsync(stick, dabWindow, station, dabHere, now, ct);
                case FmWindow fmWindow when order.FirstOrDefault(r => r.Band == RadioBand.Fm && fmWindow.Fits(r.FrequencyHz)) is { } fmHere:
                    return FmInput(stick, fmWindow, station, fmHere, now);
            }
            if (stick.Window is not null && stick.Leases > 0)
                throw new RadioTunerBusyException($"The radio tuner is busy: {stick.Describe()}.", stick.Device.Key);

            // Tune: the best reception first; DAB+ that gives no sound falls back to FM.
            foreach (var reception in order)
            {
                await CloseWindowAsync(stick);
                try
                {
                    if (reception.Band == RadioBand.Dab)
                    {
                        var window = await OpenDabAsync(stick, reception.Label, reception.FrequencyHz, ct);
                        return await DabInputAsync(stick, window, station, reception, now, ct);
                    }
                    var fm = OpenFm(stick, Centre(reception.FrequencyHz, station.FmNeighbours ?? []));
                    return FmInput(stick, fm, station, reception, now);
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
    /// An FM window's centre for a station: it must be 0.15–0.8 MHz from the centre; among those, the centre that also
    /// covers the most other known FM stations of this tuner (so they can play at the same time).
    /// </summary>
    public static long Centre(long frequency, IReadOnlyList<long> neighbours)
    {
        var best = frequency + 300_000L;
        var bestScore = -1;
        for (var offset = -(long)FmReach; offset <= FmReach; offset += 25_000)
        {
            if (Math.Abs(offset) < FmDcGap) continue;
            var centre = frequency - offset;
            var score = neighbours.Count(n => Math.Abs(n - centre) is var d && d >= FmDcGap && d <= FmReach) * 4
                        - (int)(Math.Abs(Math.Abs(offset) - 400_000) / 100_000); // all else equal: away from both edges
            if (score <= bestScore) continue;
            bestScore = score;
            best = centre;
        }
        return best;
    }

    private FmWindow OpenFm(Stick stick, long centre)
    {
        var source = OpenSource(stick);
        source.SetGain(FmGain);
        Correct(stick, source);
        source.Tune(centre, FmRate);
        var window = new FmWindow(centre);
        stick.Window = window;
        _logger.LogInformation("Radio: {Device} on FM around {Centre} MHz", stick.Device.Name, (centre / 1e6).ToString("0.000", CultureInfo.InvariantCulture));
        return window;
    }

    private IRadioInput FmInput(Stick stick, FmWindow window, RadioStationInfo station, RadioReceptionInfo reception, NowPlaying now)
    {
        Interlocked.Increment(ref stick.Leases);
        return new FmInput(stick.Source!, window, reception, now, time, () => Release(stick));
    }

    private async Task<DabWindow> OpenDabAsync(Stick stick, string channel, long frequency, CancellationToken ct)
    {
        var source = OpenSource(stick);
        source.SetGain(null); // automatic: welle-cli syncs best with it
        Correct(stick, source);
        source.Tune(frequency, DabRate);
        var server = new RtlTcpServer(source, loggers.CreateLogger<RtlTcpServer>());
        IDabDecoder decoder;
        try
        {
            decoder = await dab.StartAsync(channel, server.Port, false, ct);
        }
        catch
        {
            await server.DisposeAsync();
            throw;
        }
        var window = new DabWindow(channel, frequency, server, decoder);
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

    private static async Task CloseWindowAsync(Stick stick)
    {
        if (stick.Window is DabWindow dab)
        {
            await dab.Decoder.DisposeAsync();
            await dab.Server.DisposeAsync();
        }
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
                await CloseWindowAsync(stick);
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
            await CloseWindowAsync(stick);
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

        /// <summary>A DAB+ decoder on an ensemble through this stick (the scan reads its service list).</summary>
        public async Task<(IDabDecoder Decoder, RtlTcpServer Server)> DecodeAsync(string channel, long frequency, CancellationToken ct,
            bool everyService = false)
        {
            source.SetGain(null);
            pool.Correct(stick, source);
            source.Tune(frequency, DabRate);
            var server = new RtlTcpServer(source, pool.Loggers.CreateLogger<RtlTcpServer>());
            try
            {
                return (await pool.Dab.StartAsync(channel, server.Port, everyService, ct), server);
            }
            catch
            {
                await server.DisposeAsync();
                throw;
            }
        }

        /// <summary>What welle-cli corrects on an ensemble at <paramref name="frequencyHz"/>: the stick's error, for the next tunes.</summary>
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
            if (stick.Window is DabWindow dab)
            {
                dab.Decoder.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(3));
                dab.Server.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(1));
            }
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

    public sealed class FmWindow(long centre)
    {
        public long Centre { get; } = centre;

        public bool Fits(long frequency) => Math.Abs(frequency - Centre) is var d && d >= FmDcGap && d <= FmReach;
    }

    public sealed record DabWindow(string Channel, long Frequency, RtlTcpServer Server, IDabDecoder Decoder);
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
