using System.Diagnostics;
using System.Globalization;
using StroopwafelCast.Core.Radio.Dab;
using StroopwafelCast.Core.Radio.Dsp;
using StroopwafelCast.Core.Radio.Fm;
using Microsoft.Extensions.Logging;

namespace StroopwafelCast.Core.Radio;

public sealed record ScannedFmStation(long FrequencyHz, int? Pi, string? Name, bool DynamicName, int? Pty, double SignalDb, bool Stereo);

/// <summary>A DAB+ station the scan found, with the slideshow pictures it sent meanwhile (its logo, usually).</summary>
/// <param name="NoSound">Most of its sound came in damaged: the ensemble's list of stations survives a weaker signal than their sound.</param>
public sealed record ScannedDabService(int Sid, string Label, string? Pty, int Bitrate, IReadOnlyList<RadioSlide>? Slides = null, bool NoSound = false);

public sealed record ScannedEnsemble(string Channel, long FrequencyHz, int Id, string Label, double Snr, IReadOnlyList<ScannedDabService> Services);

/// <summary>What a scan found; <paramref name="CorrectionPpm"/>: the stick's frequency correction as known after it.</summary>
public sealed record RadioScanResult(IReadOnlyList<ScannedFmStation> Fm, IReadOnlyList<ScannedEnsemble> Dab, bool Cancelled, string? Problem,
    int? CorrectionPpm = null);

/// <summary>Where a scan is ("FM 100.7 MHz · Qmusic", "DAB+ 11C · 14 stations"), for the dialog.</summary>
public sealed record RadioScanProgress(int Done, int Total, string? Current, int Found);

/// <summary>
/// Finds the stations a stick receives. FM: the band in 1.6 MHz windows, measured (FFT power on the 100 kHz raster);
/// carriers 8 dB over the floor are then demodulated together per window until each has its RDS code and name, at most
/// 15 s (pilot, RDS PI/PS/PTY). DAB+:
/// each band III channel listened to for 0.3 s for the null symbol every 96 ms; those ensembles are decoded for up
/// to 8 s to read their name, services and SNR, and whether each station's sound comes through. Then the list of stations is
/// complete. Last, each ensemble again for up to a minute, until each station without a logo sent its slideshow picture (on 11C
/// 12 of 14 came within a minute; a weak ensemble sends none, so 25 s without a new picture ends it). A stopped scan returns
/// what it has, marked cancelled, unless only pictures were missing.
/// </summary>
public sealed class RadioScanner(ILogger<RadioScanner> logger)
{
    public static double FmListenSeconds { get; set; } = 15;
    public static TimeSpan DabListen { get; set; } = TimeSpan.FromSeconds(8);
    public static TimeSpan DabSlideListen { get; set; } = TimeSpan.FromSeconds(60);
    public static TimeSpan DabSlideQuiet { get; set; } = TimeSpan.FromSeconds(25);
    private const int FftSize = 2048;
    private const double MonoQualityDb = 18;
    private const double SoundRight = 0.5; // less than this of a station's sound: nothing to listen to

    /// <param name="haveLogos">DAB+ stations (SId) that have a logo already: their pictures are taken if they come, not waited for.</param>
    /// <param name="soFar">Gets what it has each time it found something; true once every channel was looked at.</param>
    public async Task<RadioScanResult> ScanAsync(RadioPool.ScanTuner tuner, bool fm, bool dab, IReadOnlySet<int> haveLogos,
        Action<RadioScanProgress> progress, CancellationToken ct, Action<RadioScanResult, bool>? soFar = null)
    {
        var fmStations = new List<ScannedFmStation>();
        var ensembles = new List<ScannedEnsemble>();
        var found = 0;
        var codes = new HashSet<int>(); // a station on FM and DAB+ counts once
        // One count over both bands, so the progress never goes back. FM: half for measuring the band, half for listening
        // to its carriers (how many isn't known before).
        var fmWindows = fm ? FmWindows().Count : 0;
        var fmSteps = 2 * fmWindows;
        var steps = fmSteps + (dab ? DabChannels.All.Count : 0);
        var cancelled = false;
        var complete = false;
        string? problem = null;
        void Tell(ScannedEnsemble? reading = null) =>
            soFar?.Invoke(new RadioScanResult([.. fmStations], reading is null ? [.. ensembles] : [.. ensembles, reading], false, null), complete);
        try
        {
            if (fm)
            {
                // A fixed gain for FM (~30 dB, as rtl_power found every station with); the tuner's AGC overloads on
                // strong local transmitters and lifts the floor.
                tuner.Source.SetGain(RadioPool.FmGain);
                var windows = FmWindows();
                var spectrum = new Dictionary<long, double>();
                for (var w = 0; w < windows.Count; w++)
                {
                    ct.ThrowIfCancellationRequested();
                    var centre = windows[w];
                    progress(new RadioScanProgress(w, steps, $"FM {Mhz(centre)} MHz", found));
                    var iq = await tuner.CaptureAsync(centre, RadioPool.FmRate, 0.25, ct);
                    // Windows overlap: a channel keeps its strongest measurement.
                    foreach (var (f, db) in ChannelPowers(iq, centre, RadioPool.FmRate))
                        spectrum[f] = spectrum.TryGetValue(f, out var existing) ? Math.Max(existing, db) : db;
                }
                var candidates = Peaks(spectrum);
                var floor = spectrum.Count == 0 ? 0 : spectrum.Values.Order().ElementAt(spectrum.Count / 2);
                logger.LogDebug("Radio scan: FM floor {Floor:0.0} dB; strongest {Channels}", floor,
                    string.Join(", ", spectrum.OrderByDescending(kv => kv.Value).Take(25).Select(kv => $"{Mhz(kv.Key)} +{kv.Value - floor:0}")));
                logger.LogInformation("Radio scan: FM carriers at {Frequencies}", string.Join(", ", candidates.Select(c => Mhz(c.Frequency))));
                var groups = Groups(candidates);
                for (var g = 0; g < groups.Count; g++)
                {
                    ct.ThrowIfCancellationRequested();
                    var group = groups[g];
                    // Each station counts as soon as its code is in.
                    void Heard(double share, IEnumerable<int> pis) => progress(new RadioScanProgress(fmWindows + (int)(fmWindows * (g + share) / groups.Count), steps,
                        $"FM {string.Join(", ", group.Members.Select(m => Mhz(m.Frequency)))} MHz", found + pis.Distinct().Count(pi => !codes.Contains(pi))));
                    Heard(0, []);
                    var heard = await ListenFmAsync(tuner, group.Centre, group.Members, Heard, ct);
                    fmStations.AddRange(heard);
                    found += heard.Count(s => s.Pi is not { } pi || codes.Add(pi));
                    Tell();
                }
            }
            if (dab)
            {
                // DAB+: automatic gain (weak ensembles come in best with it).
                tuner.Source.SetGain(null);
                for (var i = 0; i < DabChannels.All.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var (channel, hz) = DabChannels.All[i];
                    progress(new RadioScanProgress(fmSteps + i, steps, $"DAB+ {channel}", found));
                    var iq = await tuner.CaptureAsync(hz, RadioPool.DabRate, 0.3, ct);
                    if (!NullSymbols.Detect(iq)) continue;
                    void Found(ScannedEnsemble reading)
                    {
                        progress(new RadioScanProgress(fmSteps + i, steps, $"DAB+ {channel} · {reading.Services.Count} stations",
                            found + reading.Services.Count(s => !codes.Contains(s.Sid & 0xFFFF))));
                        Tell(reading);
                    }
                    if (await ReadEnsembleAsync(tuner, channel, hz, Found, ct) is { } ensemble)
                    {
                        ensembles.Add(ensemble);
                        found += ensemble.Services.Count(s => codes.Add(s.Sid & 0xFFFF));
                        Tell();
                    }
                }
            }
            complete = true;
            Tell();
            for (var i = 0; i < ensembles.Count; i++)
            {
                var ensemble = ensembles[i];
                if (ensemble.Services.All(s => haveLogos.Contains(s.Sid & 0xFFFF))) continue;
                ct.ThrowIfCancellationRequested();
                var slides = await SlidesAsync(tuner, ensemble, haveLogos,
                    logos => progress(new RadioScanProgress(steps, steps, $"DAB+ {ensemble.Channel} · logos {logos}", found)), ct);
                ensembles[i] = ensemble with { Services = [.. ensemble.Services.Select(s => s with { Slides = slides.GetValueOrDefault(s.Sid) })] };
                logger.LogInformation("Radio scan: DAB+ {Channel} '{Label}' sent pictures of {Slides} of {Count} stations",
                    ensemble.Channel, ensemble.Label, slides.Count, ensemble.Services.Count);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            cancelled = !complete;
        }
        catch (Exception ex) when (ex is StationUnavailableException or Sdr.RadioTunerException)
        {
            // What was found so far is kept.
            problem = ex.Message;
        }
        return new RadioScanResult(fmStations, ensembles, cancelled, problem);
    }

    private static string Mhz(long hz) => (hz / 1e6).ToString("0.0#", CultureInfo.InvariantCulture);

    /// <summary>Window centres every 1.6 MHz over 87.5–108 MHz.</summary>
    public static List<long> FmWindows()
    {
        var list = new List<long>();
        for (var c = 88_300_000L; c - 800_000 < 108_000_000; c += 1_600_000) list.Add(c);
        return list;
    }

    /// <summary>The power (dB) of each 100 kHz raster channel within ±0.75 MHz of the centre.</summary>
    public static IEnumerable<(long Frequency, double Db)> ChannelPowers(byte[] iq, long centre, int rate)
    {
        var spectrum = Fft.PowerSpectrum(iq, FftSize);
        var binHz = (double)rate / FftSize;
        for (var f = (centre - 750_000) / 100_000 * 100_000; f <= centre + 750_000; f += 100_000)
        {
            if (f < 87_500_000 || f > 108_000_000) continue;
            var middle = FftSize / 2 + (int)Math.Round((f - centre) / binHz);
            var half = (int)(70_000 / binHz);
            double sum = 0;
            var n = 0;
            for (var b = middle - half; b <= middle + half; b++)
            {
                if (b < 0 || b >= FftSize || Math.Abs(b - FftSize / 2) < 10) continue; // the DC spike
                sum += Math.Pow(10, spectrum[b] / 10);
                n++;
            }
            if (n > 0) yield return (f, 10 * Math.Log10(sum / n));
        }
    }

    /// <summary>Carriers 8 dB over the floor (the median), strongest first, at least 200 kHz apart.</summary>
    public static List<(long Frequency, double Db)> Peaks(Dictionary<long, double> spectrum)
    {
        if (spectrum.Count == 0) return [];
        var floor = spectrum.Values.Order().ElementAt(spectrum.Count / 2);
        var peaks = new List<(long, double)>();
        foreach (var (f, db) in spectrum.OrderByDescending(kv => kv.Value).Select(kv => (kv.Key, kv.Value)))
        {
            if (db - floor < 8) break;
            if (peaks.Any(p => Math.Abs(p.Item1 - f) < 200_000)) continue;
            peaks.Add((f, db - floor));
        }
        return [.. peaks.OrderBy(p => p.Item1)];
    }

    /// <summary>Candidates grouped into windows that hold as many as possible (each 0.15–0.8 MHz from its centre).</summary>
    public static List<(long Centre, List<(long Frequency, double Db)> Members)> Groups(List<(long Frequency, double Db)> candidates)
    {
        var left = candidates.OrderBy(c => c.Frequency).ToList();
        var groups = new List<(long, List<(long, double)>)>();
        while (left.Count > 0)
        {
            var first = left[0];
            var centre = RadioPool.Centre(first.Frequency, [.. left.Select(c => c.Frequency)]);
            var window = new RadioPool.FmWindow(centre);
            var members = left.Where(c => window.Fits(c.Frequency)).ToList();
            if (!members.Contains(first)) members.Add(first);
            groups.Add((centre, members));
            left.RemoveAll(members.Contains);
        }
        return groups;
    }

    private async Task<List<ScannedFmStation>> ListenFmAsync(RadioPool.ScanTuner tuner, long centre, List<(long Frequency, double Db)> members,
        Action<double, IEnumerable<int>> heard, CancellationToken ct)
    {
        tuner.Source.SetGain(RadioPool.FmGain);
        tuner.Source.Tune(centre, RadioPool.FmRate);
        var receivers = members.Select(m => (m.Frequency, m.Db, Receiver: new FmReceiver(m.Frequency - centre, RadioPool.FmRate))).ToList();
        var subscriptions = receivers.Select(r =>
        {
            var pcm = new List<byte>();
            return tuner.Source.Subscribe(iq =>
            {
                pcm.Clear();
                r.Receiver.Process(iq, pcm);
            }, $"scan FM {Mhz(r.Frequency)}");
        }).ToList();
        try
        {
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed < TimeSpan.FromSeconds(FmListenSeconds))
            {
                await Task.Delay(250, ct);
                heard(Math.Min(1, clock.Elapsed.TotalSeconds / FmListenSeconds), receivers.Select(r => r.Receiver.Rds.Pi).OfType<int>());
                if (clock.Elapsed > TimeSpan.FromSeconds(3) && receivers.All(r => r.Receiver.Rds.Pi is not null && r.Receiver.Rds.Name is not null)) break;
            }
        }
        finally
        {
            foreach (var s in subscriptions) s.Dispose();
        }
        // A station: it has RDS or a stereo pilot, or it's a clean mono one (else noise or a neighbour's edge).
        return receivers.Where(r => r.Receiver.Rds.Pi is not null || r.Receiver.Stereo || r.Receiver.QualityDb >= MonoQualityDb)
            .Select(r => new ScannedFmStation(r.Frequency, r.Receiver.Rds.Pi, r.Receiver.Rds.Name, r.Receiver.Rds.DynamicName, r.Receiver.Rds.Pty,
                Math.Round(r.Receiver.QualityDb, 1), r.Receiver.Stereo))
            .ToList();
    }

    private async Task<ScannedEnsemble?> ReadEnsembleAsync(RadioPool.ScanTuner tuner, string channel, long hz, Action<ScannedEnsemble> found,
        CancellationToken ct)
    {
        using var decoder = tuner.Decode(channel, hz);
        var stations = new List<DabService>();
        var snr = 0.0;
        DabEnsemble? ensemble = null;
        ScannedEnsemble Now() => new(channel, hz, ensemble!.Id, ensemble.Label, snr,
            [.. stations.Select(s => new ScannedDabService(s.Sid, s.Label, s.Pty, s.Bitrate, NoSound: s.SoundRight < SoundRight))]);
        var stable = Stopwatch.StartNew();
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < DabListen)
        {
            await Task.Delay(250, ct);
            if (Read(tuner, decoder, hz) is not { } now) continue;
            ensemble = now;
            snr = Math.Max(snr, now.Snr);
            var named = now.Services.Where(s => s.Audio && s.Label.Length > 0).ToList();
            var more = named.Count > stations.Count;
            if (named.Count >= stations.Count) stations = named;
            if (more)
            {
                stable.Restart();
                found(Now());
            }
            // Complete once every station has its name, or the list hasn't grown for 4 s.
            if (stations.Count > 0 && stable.Elapsed > TimeSpan.FromSeconds(now.Label.Length > 0 && now.Services.All(s => !s.Audio || s.Label.Length > 0) ? 1.5 : 4)) break;
        }
        if (ensemble is null || stations.Count == 0)
        {
            logger.LogInformation("Radio scan: DAB+ {Channel} gave no stations (SNR {Snr}); decoder: {State}", channel, snr, decoder);
            return null;
        }
        var result = Now();
        logger.LogInformation("Radio scan: DAB+ {Channel} '{Label}' SNR {Snr} dB, {Count} stations, {Silent} without sound",
            channel, ensemble.Label, snr, stations.Count, result.Services.Count(s => s.NoSound));
        return result;
    }

    /// <summary>The stick's clock error, from what the decoder corrects, is set on the stick for the next ensembles (and kept).</summary>
    private static DabEnsemble? Read(RadioPool.ScanTuner tuner, DabDecoder decoder, long hz)
    {
        var ensemble = decoder.Ensemble;
        if (ensemble?.CorrectionHz is { } c) tuner.Learn(hz, c);
        return ensemble;
    }

    /// <summary>
    /// The slideshow pictures the stations send (their logos, mostly), until each station without a logo sent one, at
    /// most <see cref="DabSlideListen"/>, or <see cref="DabSlideQuiet"/> without a new one. A stopped scan keeps what came.
    /// </summary>
    private static async Task<Dictionary<int, List<RadioSlide>>> SlidesAsync(RadioPool.ScanTuner tuner, ScannedEnsemble scanned,
        IReadOnlySet<int> haveLogos, Action<string> progress, CancellationToken ct)
    {
        using var decoder = tuner.Decode(scanned.Channel, scanned.FrequencyHz);
        var slides = new Dictionary<int, List<RadioSlide>>();
        var changed = new Dictionary<int, int>();
        var wanted = scanned.Services.Select(s => s.Sid).Where(sid => !haveLogos.Contains(sid & 0xFFFF)).ToHashSet();
        var clock = Stopwatch.StartNew();
        var quiet = Stopwatch.StartNew();
        try
        {
            while (clock.Elapsed < DabSlideListen && quiet.Elapsed < DabSlideQuiet)
            {
                progress($"{wanted.Count(slides.ContainsKey)} of {wanted.Count}");
                if (wanted.All(slides.ContainsKey)) break;
                await Task.Delay(1000, ct);
                if (Read(tuner, decoder, scanned.FrequencyHz) is not { } ensemble) continue;
                foreach (var service in ensemble.Services)
                {
                    if (changed.GetValueOrDefault(service.Sid) == service.Slides || scanned.Services.All(s => s.Sid != service.Sid)) continue;
                    if (decoder.Slide(service.Sid) is not { } picture) continue;
                    changed[service.Sid] = service.Slides;
                    var slide = RadioSlide.Of(picture.Bytes, picture.ContentType, DateTime.UtcNow);
                    if (!slides.TryGetValue(service.Sid, out var list)) slides[service.Sid] = list = [];
                    if (list.All(s => s.Hash != slide.Hash)) list.Add(slide);
                    quiet.Restart();
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Stopped: the pictures so far still count.
        }
        return slides;
    }
}

/// <summary>
/// A DAB transmission's null symbol: every 96 ms (mode I) the signal stops for 1.3 ms. Found in the power of 128-sample
/// blocks (62.5 µs at 2.048 Msps): runs of at least 12 quiet blocks, at least two of them 96 ms apart.
/// </summary>
public static class NullSymbols
{
    public static bool Detect(ReadOnlySpan<byte> iq, int rate = RadioPool.DabRate) => SnrDb(iq, rate) is not null;

    /// <summary>
    /// The signal over the noise (dB), or null without a transmission: the null symbols hold only noise, the rest of the
    /// frame signal and noise. Under about 3 dB no null symbol is found.
    /// </summary>
    public static double? SnrDb(ReadOnlySpan<byte> iq, int rate)
    {
        const int block = 128;
        var blocks = iq.Length / 2 / block;
        if (blocks < 100) return null;
        var power = new double[blocks];
        for (var b = 0; b < blocks; b++)
        {
            double sum = 0;
            for (var k = 0; k < block; k++)
            {
                var i = iq[2 * (b * block + k)] - 127.5;
                var q = iq[2 * (b * block + k) + 1] - 127.5;
                sum += i * i + q * q;
            }
            power[b] = sum / block;
        }
        var median = power.Order().ElementAt(blocks / 2);
        var runs = new List<(int Start, int End)>();
        var start = -1;
        for (var b = 0; b < blocks; b++)
        {
            var quiet = power[b] < median * 0.35;
            if (quiet && start < 0) start = b;
            if (!quiet && start >= 0)
            {
                if (b - start is >= 12 and <= 40) runs.Add((start, b));
                start = -1;
            }
        }
        var frame = 0.096 * rate / block;
        for (var i = 0; i < runs.Count; i++)
            for (var j = i + 1; j < runs.Count; j++)
            {
                var gap = (runs[j].Start - runs[i].Start) / frame;
                if (Math.Abs(gap - Math.Round(gap)) < 0.05 && Math.Round(gap) >= 1)
                {
                    // Without the edge blocks, which hold some signal.
                    var noise = (Mean(runs[i]) + Mean(runs[j])) / 2;
                    return 10 * Math.Log10(median / Math.Max(noise, 1e-3) - 1);
                }
            }
        return null;

        double Mean((int Start, int End) run) => power[(run.Start + 2)..(run.End - 2)].Average();
    }
}
