using System.Collections.Concurrent;
using StroopwafelCast.Core.LiveTv.Tuners.Si;
using Microsoft.Extensions.Logging;

namespace StroopwafelCast.Core.LiveTv.Tuners;

/// <summary>Where to look: UHF channels (Europe, 8 MHz) on one delivery system.</summary>
public static class FrequencyPlan
{
    public static long UhfHz(int channel) => (306 + 8L * channel) * 1_000_000;

    public static int? UhfChannel(long hz) => (hz / 1_000_000 - 306) is var mhz && mhz % 8 == 0 && mhz / 8 is >= 21 and <= 69 ? (int)(mhz / 8) : null;

    /// <summary>
    /// Pass 1 is what the Netherlands uses (DVB-T2 only since 2019, UHF 21–48 since 700 MHz was cleared); pass 2, only
    /// when pass 1 finds nothing: DVB-T there too, and both systems on 49–69 (other countries, older setups).
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<TuneRequest>> Passes(IReadOnlyCollection<DeliverySystem> supported)
    {
        var t2 = supported.Contains(DeliverySystem.DvbT2);
        var t = supported.Contains(DeliverySystem.DvbT);
        var first = new List<TuneRequest>();
        var second = new List<TuneRequest>();
        for (var ch = 21; ch <= 48; ch++)
        {
            if (t2) first.Add(new TuneRequest(DeliverySystem.DvbT2, UhfHz(ch)));
            if (t) (t2 ? second : first).Add(new TuneRequest(DeliverySystem.DvbT, UhfHz(ch)));
        }
        for (var ch = 49; ch <= 69; ch++)
        {
            if (t2) second.Add(new TuneRequest(DeliverySystem.DvbT2, UhfHz(ch)));
            if (t) second.Add(new TuneRequest(DeliverySystem.DvbT, UhfHz(ch)));
        }
        return second.Count == 0 ? [first] : [first, second];
    }
}

public sealed record ScannedService(int ServiceId, string Name, string? Provider, int ServiceType, int? Lcn, string? VideoCodec);

public sealed record ScannedMux(DeliverySystem System, long FrequencyHz, int BandwidthHz, int TransportStreamId, int OriginalNetworkId,
    string? NetworkName, SignalReading Signal, IReadOnlyList<ScannedService> Services, int Encrypted, int Radio, int Other);

public sealed record TunerScanResult(IReadOnlyList<ScannedMux> Muxes, int Tried, bool Cancelled)
{
    public int Encrypted => Muxes.Sum(m => m.Encrypted);
    public int Radio => Muxes.Sum(m => m.Radio);
}

/// <summary>How far a scan has got, for the dialog and the source row.</summary>
public sealed record ChannelScanProgress(int Done, int Total, string? Current, IReadOnlyList<ChannelScanFound> Found);

public sealed record ChannelScanFound(string Name, string Frequency, SignalReading Signal);

/// <summary>
/// Looks for channels: tunes each frequency of a pass on every tuner it was given (in parallel), and on lock reads the
/// PAT, the PMTs, the SDT and the NIT (for channel numbers). Keeps free-to-air TV services; counts encrypted, radio and
/// data ones. A service seen on two frequencies (overlapping masts) is kept on the stronger one.
/// </summary>
public sealed class TunerScanner(ILogger<TunerScanner> logger)
{
    public static readonly HashSet<int> TvTypes = [0x01, 0x11, 0x16, 0x19, 0x1F, 0x20];
    public static readonly HashSet<int> RadioTypes = [0x02, 0x07, 0x0A];

    public static TimeSpan PatTimeout { get; set; } = TimeSpan.FromSeconds(2);
    public static TimeSpan SdtTimeout { get; set; } = TimeSpan.FromSeconds(4);
    public static TimeSpan NitTimeout { get; set; } = TimeSpan.FromSeconds(10);
    public static TimeSpan PmtTimeout { get; set; } = TimeSpan.FromSeconds(2);

    /// <param name="soFar">Gets every multiplex found so far, each time there is another one.</param>
    public async Task<TunerScanResult> ScanAsync(IReadOnlyList<ITuner> tuners, IReadOnlyCollection<DeliverySystem> systems, Action<ChannelScanProgress> progress, CancellationToken ct,
        Action<IReadOnlyList<ScannedMux>>? soFar = null)
    {
        var telling = new Lock();
        var passes = FrequencyPlan.Passes(systems);
        var found = new ConcurrentBag<ScannedMux>();
        var announced = new ConcurrentQueue<ChannelScanFound>();
        var tried = 0;
        var total = passes[0].Count;
        var cancelled = false;
        foreach (var pass in passes)
        {
            if (pass != passes[0])
            {
                if (!found.IsEmpty) break;
                total += pass.Count;
                logger.LogInformation("Nothing on DVB-T2 21–48; scanning DVB-T and 49–69 too");
            }
            var queue = new ConcurrentQueue<TuneRequest>(pass);
            try
            {
                await Task.WhenAll(tuners.Select(tuner => Task.Run(async () =>
                {
                    while (queue.TryDequeue(out var request))
                    {
                        ct.ThrowIfCancellationRequested();
                        progress(new ChannelScanProgress(Volatile.Read(ref tried), total, Label(request), [.. announced]));
                        var mux = await TryAsync(tuner, request, ct);
                        Interlocked.Increment(ref tried);
                        if (mux is not null)
                        {
                            found.Add(mux);
                            foreach (var s in mux.Services) announced.Enqueue(new ChannelScanFound(s.Name, Label(request), mux.Signal));
                            lock (telling) soFar?.Invoke(Deduplicate(found.OrderBy(m => m.FrequencyHz).ToList()));
                        }
                        progress(new ChannelScanProgress(Volatile.Read(ref tried), total, null, [.. announced]));
                    }
                }, ct)));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                cancelled = true;
                break;
            }
        }
        var muxes = Deduplicate(found.OrderBy(m => m.FrequencyHz).ToList());
        logger.LogInformation("Scan: {Channels} channels on {Muxes} frequencies ({Encrypted} encrypted, {Radio} radio skipped), {Tried} tried",
            muxes.Sum(m => m.Services.Count), muxes.Count, muxes.Sum(m => m.Encrypted), muxes.Sum(m => m.Radio), tried);
        return new TunerScanResult(muxes, tried, cancelled);
    }

    public static string Label(TuneRequest request) =>
        (FrequencyPlan.UhfChannel(request.FrequencyHz) is { } ch ? $"UHF {ch} · " : "") + request.Label;

    /// <summary>
    /// Overlapping masts: the same service (original network + service id, same name) on two multiplexes is kept on the
    /// stronger one. Different services (two regional broadcasters) stay.
    /// </summary>
    public static List<ScannedMux> Deduplicate(List<ScannedMux> muxes)
    {
        var best = new Dictionary<(int Onid, int Sid, string Name), ScannedMux>();
        foreach (var mux in muxes)
            foreach (var s in mux.Services)
            {
                var key = (mux.OriginalNetworkId, s.ServiceId, s.Name.ToLowerInvariant());
                if (!best.TryGetValue(key, out var current) || Strength(mux) > Strength(current)) best[key] = mux;
            }
        return muxes
            .Select(m => m with
            {
                Services = m.Services.Where(s => best[(m.OriginalNetworkId, s.ServiceId, s.Name.ToLowerInvariant())] == m).ToList(),
            })
            .Where(m => m.Services.Count > 0)
            .ToList();
    }

    private static double Strength(ScannedMux mux) => mux.Signal.CnrDb ?? mux.Signal.StrengthDbm ?? mux.Signal.StrengthPercent ?? double.MinValue;

    private async Task<ScannedMux?> TryAsync(ITuner tuner, TuneRequest request, CancellationToken ct)
    {
        var result = await tuner.TuneAsync(request, TuneTimeouts.For(request.System), ct);
        if (!result.Locked) return null;
        logger.LogInformation("Scan: lock on {Frequency} ({System}) in {Seconds:0.0} s, {Signal}", Label(request), request.System,
            result.Elapsed.TotalSeconds, MuxSession.Describe(result.Signal));
        try
        {
            return await ReadTablesAsync(tuner, request, result.Signal, ct);
        }
        catch (TimeoutException)
        {
            logger.LogInformation("Scan: {Frequency} locked but sent no programme table", Label(request));
            return null;
        }
    }

    private static async Task<ScannedMux?> ReadTablesAsync(ITuner tuner, TuneRequest request, SignalReading signal, CancellationToken ct)
    {
        using var reader = tuner.OpenReader([SiIds.PatPid, SiIds.NitPid, SiIds.SdtPid]);
        var tables = new TableCollector();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var readTask = Task.Run(() => tables.Read(reader, stop.Token), CancellationToken.None);
        try
        {
            var pat = await tables.PatSeen.Task.WaitAsync(PatTimeout, ct);
            var pmtPids = pat.Programs.Where(p => p.ProgramNumber != 0).Select(p => p.Pid).Distinct().ToList();
            foreach (var pid in pmtPids) reader.AddPid(pid);
            tables.ExpectPmts(pat.Programs.Where(p => p.ProgramNumber != 0).Select(p => p.ProgramNumber));

            Sdt[] sdt;
            try
            {
                sdt = await tables.SdtDone.Task.WaitAsync(SdtTimeout, ct);
            }
            catch (TimeoutException)
            {
                sdt = tables.PartialSdt();
            }
            try
            {
                await tables.PmtsDone.Task.WaitAsync(PmtTimeout, ct);
            }
            catch (TimeoutException)
            {
                // Services whose PMT didn't come are judged by the SDT alone.
            }
            Nit[] nit;
            try
            {
                nit = await tables.NitDone.Task.WaitAsync(NitTimeout, ct);
            }
            catch (TimeoutException)
            {
                nit = tables.PartialNit();
            }
            return Build(request, signal, pat, sdt, nit, tables.PmtsSoFar());
        }
        finally
        {
            await stop.CancelAsync();
            await readTask;
        }
    }

    public static ScannedMux Build(TuneRequest request, SignalReading signal, Pat pat, IReadOnlyList<Sdt> sdt, IReadOnlyList<Nit> nit, IReadOnlyDictionary<int, Pmt> pmts)
    {
        var tsid = pat.TransportStreamId;
        var onid = sdt.FirstOrDefault()?.OriginalNetworkId ?? 0;
        var described = sdt.SelectMany(s => s.Services).GroupBy(s => s.ServiceId).ToDictionary(g => g.Key, g => g.First());
        var lcns = nit.SelectMany(n => n.TransportStreams)
            .Where(t => t.TransportStreamId == tsid && (onid == 0 || t.OriginalNetworkId == onid))
            .SelectMany(t => t.Channels)
            .GroupBy(c => c.ServiceId)
            .ToDictionary(g => g.Key, g => g.First());
        var services = new List<ScannedService>();
        int encrypted = 0, radio = 0, other = 0;
        foreach (var program in pat.Programs.Where(p => p.ProgramNumber != 0))
        {
            var sid = program.ProgramNumber;
            described.TryGetValue(sid, out var info);
            pmts.TryGetValue(sid, out var pmt);
            var video = pmt?.Streams.FirstOrDefault(s => s.Kind == EsKind.Video);
            var hasAudio = pmt?.Streams.Any(s => s.Kind == EsKind.Audio) ?? false;
            var type = info?.ServiceType ?? (video is not null ? 0x01 : hasAudio ? 0x02 : 0);
            var isEncrypted = info?.FreeCaMode == true || pmt?.Encrypted == true || pmt?.Streams.Any(s => s.Kind is EsKind.Video or EsKind.Audio && s.Encrypted) == true;
            if (RadioTypes.Contains(type) || (pmt is not null && video is null && hasAudio))
            {
                radio++;
                continue;
            }
            if (!TvTypes.Contains(type) || (pmt is not null && video is null))
            {
                other++;
                continue;
            }
            if (isEncrypted)
            {
                encrypted++;
                continue;
            }
            var name = info?.Name ?? $"Service {sid}";
            int? lcn = lcns.TryGetValue(sid, out var l) && l.Number > 0 ? l.Number : null;
            services.Add(new ScannedService(sid, name, info?.Provider, type, lcn, video?.Codec));
        }
        var networkName = nit.FirstOrDefault(n => n.NetworkName is not null)?.NetworkName;
        return new ScannedMux(request.System, request.FrequencyHz, request.BandwidthHz, tsid, onid, networkName, signal, services, encrypted, radio, other);
    }

    /// <summary>Collects PAT, SDT (all sections), NIT (all sections) and the PMTs it's told to expect from a reader.</summary>
    private sealed class TableCollector
    {
        private readonly Dictionary<int, SectionAssembler> _assemblers = new();
        private readonly Dictionary<int, Sdt> _sdt = new();
        private readonly Dictionary<int, Nit> _nit = new();
        private readonly ConcurrentDictionary<int, Pmt> _pmts = new();
        private readonly Lock _gate = new();
        private HashSet<int>? _expected;

        public TaskCompletionSource<Pat> PatSeen { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<Sdt[]> SdtDone { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<Nit[]> NitDone { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource PmtsDone { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void ExpectPmts(IEnumerable<int> programs)
        {
            lock (_gate)
            {
                _expected = [.. programs];
                if (_expected.All(_pmts.ContainsKey)) PmtsDone.TrySetResult();
            }
        }

        public Sdt[] PartialSdt()
        {
            lock (_gate) return [.. _sdt.Values];
        }

        public Nit[] PartialNit()
        {
            lock (_gate) return [.. _nit.Values];
        }

        public IReadOnlyDictionary<int, Pmt> PmtsSoFar() => new Dictionary<int, Pmt>(_pmts);

        public void Read(ITsReader reader, CancellationToken ct)
        {
            var buffer = new byte[TsPacket.Size * 256];
            var packetizer = new TsPacketizer();
            while (!ct.IsCancellationRequested)
            {
                int n;
                try
                {
                    n = reader.Read(buffer, 100);
                }
                catch (TunerException)
                {
                    return;
                }
                if (n > 0) packetizer.Push(buffer.AsSpan(0, n), Packet);
            }
        }

        private void Packet(ReadOnlySpan<byte> packet)
        {
            var pid = TsPacket.Pid(packet);
            if (!_assemblers.TryGetValue(pid, out var assembler)) _assemblers[pid] = assembler = new SectionAssembler();
            assembler.Push(packet, Section);
        }

        private void Section(ReadOnlyMemory<byte> memory)
        {
            var s = memory.Span;
            switch (s[0])
            {
                case SiIds.PatTable:
                    PatSeen.TrySetResult(Pat.Parse(s));
                    break;
                case SiIds.PmtTable:
                    var pmt = Pmt.Parse(s);
                    _pmts[pmt.ProgramNumber] = pmt;
                    lock (_gate)
                        if (_expected is not null && _expected.All(_pmts.ContainsKey))
                            PmtsDone.TrySetResult();
                    break;
                case SiIds.SdtActual:
                    var sdt = Sdt.Parse(s);
                    lock (_gate)
                    {
                        _sdt[sdt.SectionNumber] = sdt;
                        if (_sdt.Count >= sdt.LastSectionNumber + 1) SdtDone.TrySetResult([.. _sdt.Values]);
                    }
                    break;
                case SiIds.NitActual:
                    var nit = Nit.Parse(s);
                    lock (_gate)
                    {
                        _nit[nit.SectionNumber] = nit;
                        if (_nit.Count >= nit.LastSectionNumber + 1) NitDone.TrySetResult([.. _nit.Values]);
                    }
                    break;
            }
        }
    }
}
