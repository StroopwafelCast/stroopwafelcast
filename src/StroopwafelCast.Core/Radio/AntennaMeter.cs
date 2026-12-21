using System.Globalization;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.LiveTv;
using StroopwafelCast.Core.Radio.Dab;
using StroopwafelCast.Core.Radio.Fm;
using StroopwafelCast.Core.Radio.Sdr;
using Microsoft.Extensions.Logging;

namespace StroopwafelCast.Core.Radio;

/// <summary>How well a station or ensemble comes in now; <paramref name="Percent"/> moves with every dB, finer than the bars.</summary>
public sealed record AntennaSignal(string Label, SignalLevel Signal, int Percent, int BestPercent);

/// <summary>One band of the check. No signals yet: it is looking (<paramref name="Progress"/> in percent); <paramref name="Missed"/>: a whole pass found nothing.</summary>
public sealed record AntennaBand(RadioBand Band, int Progress, bool Missed, IReadOnlyList<AntennaSignal> Signals);

public sealed record AntennaReading(string? Problem, IReadOnlyList<AntennaBand> Bands);

/// <summary>
/// The signal while someone places the antenna (the radio tuner wizard). It looks for the strongest FM station and the
/// two best DAB+ ensembles, then measures those over and over. It holds the stick only while someone keeps asking
/// (<see cref="KeepAlive"/>), and gives it up at once to a scan (<see cref="HoldAsync"/>).
/// </summary>
public sealed class AntennaMeter(RadioPool pool, ILogger<AntennaMeter> logger) : IDisposable
{
    public static TimeSpan KeepAlive { get; set; } = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Retry = TimeSpan.FromSeconds(2);
    private const int DabEnsembles = 2;
    private const int DabStep = 6; // channels looked at between two measurements of what was found already
    private const int FmCandidates = 5;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, Session> _sessions = [];
    private readonly Dictionary<string, int> _held = [];

    private sealed class Session(string key, bool fm, bool dab)
    {
        public string Key => key;
        public bool Fm => fm;
        public bool Dab => dab;
        public CancellationTokenSource Stop { get; } = new();
        public Task Task { get; set; } = Task.CompletedTask;
        public volatile AntennaReading Reading = new(null, Empty(fm, dab));
    }

    private static List<AntennaBand> Empty(bool fm, bool dab)
    {
        var bands = new List<AntennaBand>();
        if (dab) bands.Add(new AntennaBand(RadioBand.Dab, 0, false, []));
        if (fm) bands.Add(new AntennaBand(RadioBand.Fm, 0, false, []));
        return bands;
    }

    /// <summary>The stick's reading now. The first call starts the measuring, each next one keeps it going.</summary>
    public AntennaReading Read(string key, bool fm, bool dab)
    {
        Session session;
        Session? previous;
        lock (_gate)
        {
            if (_held.ContainsKey(key)) return new AntennaReading("The radio tuner is scanning for stations.", Empty(fm, dab));
            if (_sessions.TryGetValue(key, out previous) && previous.Fm == fm && previous.Dab == dab && !previous.Stop.IsCancellationRequested)
            {
                previous.Stop.CancelAfter(KeepAlive);
                return previous.Reading;
            }
            session = _sessions[key] = new Session(key, fm, dab);
            session.Stop.CancelAfter(KeepAlive);
            var before = previous?.Task ?? Task.CompletedTask;
            session.Task = Task.Run(() => RunAsync(session, before));
        }
        previous?.Stop.Cancel();
        return session.Reading;
    }

    /// <summary>Stops measuring with a stick and keeps it from starting again until disposed (a scan needs the stick).</summary>
    public async Task<IDisposable> HoldAsync(string key)
    {
        Session? session;
        lock (_gate)
        {
            _held[key] = _held.GetValueOrDefault(key) + 1;
            _sessions.TryGetValue(key, out session);
        }
        if (session is not null)
        {
            session.Stop.Cancel();
            await session.Task;
        }
        return new Held(this, key);
    }

    private sealed class Held(AntennaMeter meter, string key) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 1) return;
            lock (meter._gate)
                if (--meter._held[key] == 0) meter._held.Remove(key);
        }
    }

    public void Dispose()
    {
        List<Session> sessions;
        lock (_gate) sessions = [.. _sessions.Values];
        foreach (var session in sessions) session.Stop.Cancel();
        Task.WaitAll([.. sessions.Select(s => s.Task)], TimeSpan.FromSeconds(3));
    }

    /// <summary>Never throws: a scan and the next session wait for it.</summary>
    private async Task RunAsync(Session session, Task before)
    {
        var ct = session.Stop.Token;
        await before;
        try
        {
            while (true)
            {
                try
                {
                    await using var tuner = await pool.TakeForScanAsync(session.Key, ct, "in use to place its antenna");
                    await MeasureAsync(session, tuner, ct);
                }
                catch (Exception ex) when (ex is StationUnavailableException or RadioTunerBusyException or RadioTunerException)
                {
                    // Unplugged, or someone listens: shown, and tried again while the page is open.
                    session.Reading = new AntennaReading(ex.Message, Empty(session.Fm, session.Dab));
                }
                await Task.Delay(Retry, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Measuring the radio tuner's signal failed");
        }
        finally
        {
            lock (_gate)
                if (_sessions.GetValueOrDefault(session.Key) == session) _sessions.Remove(session.Key);
        }
    }

    private static async Task MeasureAsync(Session session, RadioPool.ScanTuner tuner, CancellationToken ct)
    {
        // Every retune of a stick on another device costs a second: one ensemble there.
        var ensembleCount = tuner.Source is RtlTcpSource ? 1 : DabEnsembles;
        FmTarget? fm = null;
        List<DabTarget> dab = [];
        var ensembles = new List<(string Channel, long Hz, double Snr)>();
        var nextDab = 0;
        int fmProgress = 0, dabProgress = 0;
        bool fmMissed = false, dabMissed = false;

        void Publish()
        {
            var bands = new List<AntennaBand>();
            if (session.Dab) bands.Add(new AntennaBand(RadioBand.Dab, dabProgress, dabMissed, [.. dab.Select(d => d.Signal)]));
            if (session.Fm) bands.Add(new AntennaBand(RadioBand.Fm, fmProgress, fmMissed, fm is null ? [] : [fm.Signal]));
            session.Reading = new AntennaReading(null, bands);
        }

        Publish();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (fm is not null)
            {
                await fm.MeasureAsync(tuner, ct);
                Publish();
            }
            foreach (var target in dab)
            {
                await target.MeasureAsync(tuner, ct);
                Publish();
            }
            if (session.Fm && fm is null)
            {
                fm = await FindFmAsync(tuner, p =>
                {
                    fmProgress = p;
                    Publish();
                }, ct);
                fmMissed = fm is null;
                Publish();
            }
            if (session.Dab && dab.Count == 0)
            {
                // In steps, so an FM station found before stays current meanwhile.
                tuner.Source.SetGain(null);
                for (var i = 0; i < DabStep && nextDab < DabChannels.All.Count; i++, nextDab++)
                {
                    var (channel, hz) = DabChannels.All[nextDab];
                    if (await DabSnrAsync(tuner, hz, ct) is { } snr) ensembles.Add((channel, hz, snr));
                    dabProgress = (nextDab + 1) * 100 / DabChannels.All.Count;
                    Publish();
                }
                if (nextDab < DabChannels.All.Count) continue;
                dab = [.. ensembles.OrderByDescending(e => e.Snr).Take(ensembleCount).OrderBy(e => e.Hz).Select(e => new DabTarget(e.Channel, e.Hz, e.Snr))];
                dabMissed = dab.Count == 0;
                nextDab = 0;
                ensembles.Clear();
                Publish();
            }
        }
    }

    /// <summary>The strongest FM carrier with a stereo pilot (one without is noise, or not a broadcast).</summary>
    private static async Task<FmTarget?> FindFmAsync(RadioPool.ScanTuner tuner, Action<int> progress, CancellationToken ct)
    {
        tuner.Source.SetGain(RadioPool.FmGain);
        var windows = RadioScanner.FmWindows();
        var spectrum = new Dictionary<long, double>();
        for (var w = 0; w < windows.Count; w++)
        {
            var iq = await tuner.CaptureAsync(windows[w], RadioPool.FmRate, 0.25, ct);
            foreach (var (f, db) in RadioScanner.ChannelPowers(iq, windows[w], RadioPool.FmRate))
                spectrum[f] = Math.Max(spectrum.GetValueOrDefault(f, double.NegativeInfinity), db);
            progress((w + 1) * 100 / windows.Count);
        }
        foreach (var (frequency, _) in RadioScanner.Peaks(spectrum).OrderByDescending(p => p.Db).Take(FmCandidates))
        {
            var target = new FmTarget(frequency);
            await target.MeasureAsync(tuner, ct);
            if (target.Stereo) return target;
        }
        return null;
    }

    /// <summary>At FM's sample rate, which holds an ensemble too (1.54 MHz): changing the rate restarts the stick's stream.</summary>
    private static async Task<double?> DabSnrAsync(RadioPool.ScanTuner tuner, long hz, CancellationToken ct) =>
        NullSymbols.SnrDb(await tuner.CaptureAsync(hz, RadioPool.FmRate, 0.25, ct), RadioPool.FmRate);

    private static AntennaSignal Next(string label, SignalLevel level, double share, AntennaSignal? last)
    {
        var percent = (int)Math.Round(Math.Clamp(share, 0, 1) * 100);
        return new AntennaSignal(label, level, percent, Math.Max(percent, last?.BestPercent ?? 0));
    }

    private sealed class FmTarget(long frequency)
    {
        private readonly long _centre = RadioPool.Centre(frequency, []);
        private readonly FmReceiver _receiver = new(frequency - RadioPool.Centre(frequency, []), RadioPool.FmRate);
        private readonly List<byte> _pcm = [];

        public bool Stereo => _receiver.Stereo;
        public AntennaSignal Signal { get; private set; } = Next("", SignalBars.Fm(double.NegativeInfinity), 0, null);

        public async Task MeasureAsync(RadioPool.ScanTuner tuner, CancellationToken ct)
        {
            tuner.Source.SetGain(RadioPool.FmGain);
            var iq = await tuner.CaptureAsync(_centre, RadioPool.FmRate, 0.4, ct);
            _pcm.Clear();
            _receiver.Process(iq, _pcm);
            // From nothing (−8 dB) to well past clean stereo (24 dB).
            var quality = Math.Min(_receiver.QualityDb, 30);
            Signal = Next("FM " + (frequency / 1e6).ToString("0.0#", CultureInfo.InvariantCulture), SignalBars.Fm(quality), (quality + 8) / 32, Signal);
        }
    }

    private sealed class DabTarget(string channel, long hz, double snr)
    {
        private const double Full = 16;
        private double _snr = snr;
        private int _misses;

        public AntennaSignal Signal { get; private set; } = Next("DAB+ " + channel, SignalBars.Dab(snr), snr / Full, null);

        public async Task MeasureAsync(RadioPool.ScanTuner tuner, CancellationToken ct)
        {
            tuner.Source.SetGain(null);
            if (await DabSnrAsync(tuner, hz, ct) is { } now)
            {
                _snr = _misses > 1 ? now : (_snr + now) / 2;
                _misses = 0;
            }
            else _misses++;
            // One miss is chance on a weak signal; two in a row is no signal.
            Signal = _misses > 1
                ? Next(Signal.Label, new SignalLevel(0, "No signal"), 0, Signal)
                : Next(Signal.Label, SignalBars.Dab(_snr), _snr / Full, Signal);
        }
    }
}
