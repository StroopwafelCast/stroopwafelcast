using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using StroopwafelCast.Core.LiveTv.Tuners.Si;

namespace StroopwafelCast.Core.LiveTv.Tuners;

/// <summary>The simulated tuner's setup: devices, their multiplexes (a TS file each) and a guide relative to now.</summary>
public sealed record SimulatedSetup(List<SimulatedDevice> Devices, List<SimulatedEvent>? Events = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public static SimulatedSetup Load(string path)
    {
        var setup = JsonSerializer.Deserialize<SimulatedSetup>(File.ReadAllText(path), Json) ?? throw new InvalidDataException("Empty tuner simulation file.");
        var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        foreach (var mux in setup.Devices.SelectMany(d => d.Muxes))
            mux.File = Path.IsPathRooted(mux.File) ? mux.File : Path.Combine(dir, mux.File);
        return setup;
    }
}

public sealed record SimulatedDevice(string Key, string Name, int Tuners, List<SimulatedMux> Muxes);

public sealed record SimulatedMux(double FrequencyMhz, DeliverySystem System, int TransportStreamId, int OriginalNetworkId, List<SimulatedService> Services,
    string? Network = null, double SignalDbm = -50, double CnrDb = 26)
{
    /// <summary>The TS file (PAT, PMTs, streams; its own SDT is replaced), relative to the setup file.</summary>
    public required string File { get; set; }

    public long FrequencyHz => (long)Math.Round(FrequencyMhz * 1_000_000);
}

/// <param name="Type">DVB service type: 0x01/0x16/0x19/0x1F TV, 0x02/0x0A radio.</param>
public sealed record SimulatedService(int Sid, string Name, string? Provider = null, int Type = 0x1F, int? Lcn = null, bool Encrypted = false);

/// <summary>A guide entry: starts <paramref name="OffsetMinutes"/> from now (rounded down to the minute).</summary>
public sealed record SimulatedEvent(int Sid, int OffsetMinutes, int Minutes, string Title, string? Text = null, int? Genre = null);

/// <summary>
/// Tuners that don't exist: for tests, e2e and trying the UI without an antenna. Tuning "locks" (after 300 ms) only on
/// the configured frequencies; a tuned multiplex plays its TS file in a loop, paced by its PCR, with continuity
/// counters kept running across the loop. The file's own SDT and NIT are dropped; the simulator broadcasts its own
/// SDT, NIT (with logical channel numbers), EIT (present/following and schedule, from the setup's events around now)
/// and TDT. Hooks unplug a device or cut a frequency's signal for a while.
/// </summary>
public sealed class SimulatedTunerBackend(SimulatedSetup setup, TimeProvider time) : ITunerBackend
{
    public static TimeSpan LockTime { get; set; } = TimeSpan.FromMilliseconds(300);
    public static TimeSpan NoLockTime { get; set; } = TimeSpan.FromMilliseconds(40);

    private readonly ConcurrentDictionary<string, bool> _unplugged = new();
    private readonly ConcurrentDictionary<long, DateTime> _signalCutUntil = new();
    private readonly ConcurrentDictionary<(string, int), bool> _open = new();

    public bool Simulated => true;

    public SimulatedSetup Setup => setup;

    private TimeProvider Time => time;

    public IReadOnlyList<TunerDevice> Discover() => setup.Devices
        .Where(d => !_unplugged.ContainsKey(d.Key))
        .Select(d => new TunerDevice(d.Key, d.Name,
            Enumerable.Range(0, d.Tuners).Select(i => new TunerSlotInfo(i, $"sim{i}", "Simulated demodulator")).ToList(),
            [DeliverySystem.DvbT, DeliverySystem.DvbT2], null))
        .ToList();

    public ITuner Open(TunerDevice device, int tunerIndex)
    {
        var config = setup.Devices.FirstOrDefault(d => d.Key == device.Key) ?? throw new TunerException("No such simulated device.");
        if (_unplugged.ContainsKey(device.Key)) throw new TunerGoneException("The TV stick was disconnected.");
        if (!_open.TryAdd((device.Key, tunerIndex), true)) throw new TunerException("The tuner is in use by another program.", Native.LinuxDvb.EBUSY);
        return new SimTuner(this, config, tunerIndex);
    }

    // ---- Test hooks ----------------------------------------------------------------------------------------------

    public void Unplug(string deviceKey) => _unplugged[deviceKey] = true;

    public void Replug(string deviceKey) => _unplugged.TryRemove(deviceKey, out _);

    /// <summary>No packets on this frequency for a while (a passing lorry, a storm).</summary>
    public void CutSignal(double frequencyMhz, TimeSpan duration) =>
        _signalCutUntil[(long)Math.Round(frequencyMhz * 1_000_000)] = time.GetUtcNow().UtcDateTime + duration;

    private bool IsGone(string key) => _unplugged.ContainsKey(key);

    private bool SignalCut(long frequencyHz) =>
        _signalCutUntil.TryGetValue(frequencyHz, out var until) && time.GetUtcNow().UtcDateTime < until;

    // ---- One tuner ------------------------------------------------------------------------------------------------

    private sealed class SimTuner(SimulatedTunerBackend owner, SimulatedDevice device, int index) : ITuner
    {
        private SimulatedMux? _tuned;

        public async Task<TuneResult> TuneAsync(TuneRequest request, TuneTimeouts timeouts, CancellationToken ct)
        {
            if (owner.IsGone(device.Key)) throw new TunerGoneException("The TV stick was disconnected.");
            var watch = Stopwatch.StartNew();
            var mux = device.Muxes.FirstOrDefault(m => m.FrequencyHz == request.FrequencyHz && m.System == request.System);
            _tuned = null;
            if (mux is null || owner.SignalCut(request.FrequencyHz))
            {
                await Task.Delay(NoLockTime, ct);
                return new TuneResult(false, FrontendStatus.None, watch.Elapsed, new SignalReading(-96, null, null, null));
            }
            await Task.Delay(LockTime, ct);
            _tuned = mux;
            return new TuneResult(true, FrontendStatus.Signal | FrontendStatus.Carrier | FrontendStatus.Viterbi | FrontendStatus.Sync | FrontendStatus.Lock,
                watch.Elapsed, Reading(mux));
        }

        public FrontendStatus ReadStatus()
        {
            if (owner.IsGone(device.Key)) throw new TunerGoneException("The TV stick was disconnected.");
            return _tuned is { } mux && !owner.SignalCut(mux.FrequencyHz) ? FrontendStatus.Lock | FrontendStatus.Signal | FrontendStatus.Carrier : FrontendStatus.None;
        }

        public SignalReading ReadSignal()
        {
            if (owner.IsGone(device.Key)) throw new TunerGoneException("The TV stick was disconnected.");
            return _tuned is { } mux ? Reading(mux) : new SignalReading(-96, null, null, null);
        }

        private SignalReading Reading(SimulatedMux mux) => owner.SignalCut(mux.FrequencyHz)
            ? new SignalReading(-96, null, null, null)
            : new SignalReading(mux.SignalDbm, null, mux.CnrDb, 0);

        public ITsReader OpenReader(IReadOnlyCollection<int> pids)
        {
            var mux = _tuned ?? throw new TunerException("The tuner isn't tuned.");
            return new SimReader(owner, device, mux, pids);
        }

        public void Dispose() => owner._open.TryRemove((device.Key, index), out _);
    }

    // ---- The broadcast --------------------------------------------------------------------------------------------

    private sealed class SimReader : ITsReader
    {
        private readonly SimulatedTunerBackend _owner;
        private readonly SimulatedDevice _device;
        private readonly SimulatedMux _mux;
        private readonly HashSet<int> _pids;
        private readonly Lock _gate = new();
        private readonly BlockingCollection<byte[]> _queue = new(boundedCapacity: 4096);
        private readonly CancellationTokenSource _stop = new();
        private readonly Thread _pump;
        private byte[]? _partial;
        private int _partialOffset;

        public SimReader(SimulatedTunerBackend owner, SimulatedDevice device, SimulatedMux mux, IReadOnlyCollection<int> pids)
        {
            _owner = owner;
            _device = device;
            _mux = mux;
            _pids = [.. pids];
            _pump = new Thread(Pump) { IsBackground = true, Name = "sim-tuner" };
            _pump.Start();
        }

        public long Overflows { get; private set; }

        public void AddPid(int pid)
        {
            lock (_gate) _pids.Add(pid);
        }

        public void RemovePid(int pid)
        {
            lock (_gate) _pids.Remove(pid);
        }

        private bool Wanted(int pid)
        {
            lock (_gate) return _pids.Contains(pid);
        }

        public int Read(Span<byte> buffer, int timeoutMs)
        {
            if (_owner.IsGone(_device.Key)) throw new TunerGoneException("The TV stick was disconnected.");
            var written = 0;
            if (_partial is null)
            {
                if (!_queue.TryTake(out _partial, timeoutMs)) return 0;
                _partialOffset = 0;
            }
            while (_partial is not null)
            {
                var take = Math.Min(buffer.Length - written, _partial.Length - _partialOffset);
                _partial.AsSpan(_partialOffset, take).CopyTo(buffer[written..]);
                written += take;
                _partialOffset += take;
                if (_partialOffset == _partial.Length)
                {
                    _partial = null;
                    if (written < buffer.Length && _queue.TryTake(out var next))
                    {
                        _partial = next;
                        _partialOffset = 0;
                    }
                }
                if (written == buffer.Length) break;
            }
            return written;
        }

        private void Pump()
        {
            var counters = new Dictionary<int, int>();
            var sdt = new TsSectionPacketizer(SiIds.SdtPid);
            var nit = new TsSectionPacketizer(SiIds.NitPid);
            var eit = new TsSectionPacketizer(SiIds.EitPid);
            var tdt = new TsSectionPacketizer(SiIds.TdtPid);
            var nextTables = DateTime.MinValue;
            var tableRound = 0;
            var ct = _stop.Token;
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    using var file = new FileStream(_mux.File, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
                    var packet = new byte[TsPacket.Size];
                    long? firstPcr = null;
                    var clock = Stopwatch.StartNew();
                    var batch = new List<byte[]>(64);
                    while (!ct.IsCancellationRequested && file.Read(packet, 0, TsPacket.Size) == TsPacket.Size)
                    {
                        if (packet[0] != TsPacket.Sync) continue;
                        var pid = TsPacket.Pid(packet);
                        if (pid is SiIds.SdtPid or SiIds.NitPid or SiIds.EitPid or SiIds.TdtPid or TsPacket.NullPid) continue;
                        if (TsPacket.TryPcr(packet, out var pcr))
                        {
                            Flush(batch);
                            firstPcr ??= pcr;
                            var due = TimeSpan.FromSeconds((pcr - firstPcr.Value) / 27_000_000d);
                            var wait = due - clock.Elapsed;
                            if (wait > TimeSpan.Zero) ct.WaitHandle.WaitOne(wait > TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : wait);
                            if (wait < -TimeSpan.FromSeconds(2) || wait > TimeSpan.FromSeconds(2)) // jumped: start the clock again here
                            {
                                firstPcr = pcr;
                                clock.Restart();
                            }
                        }
                        if (DateTime.UtcNow >= nextTables)
                        {
                            foreach (var p in Tables(sdt, nit, eit, tdt, tableRound++)) batch.Add(p);
                            nextTables = DateTime.UtcNow.AddMilliseconds(500);
                        }
                        if (!Wanted(pid)) continue;
                        var copy = (byte[])packet.Clone();
                        if (TsPacket.HasPayload(copy))
                        {
                            // Continuity counters keep counting across the loop, like one endless broadcast.
                            var cc = counters.GetValueOrDefault(pid);
                            copy[3] = (byte)((copy[3] & 0xF0) | cc);
                            counters[pid] = (cc + 1) & 0x0F;
                        }
                        batch.Add(copy);
                        if (batch.Count >= 64) Flush(batch);
                    }
                    Flush(batch);
                }
            }
            catch (ObjectDisposedException)
            {
            }
            catch (OperationCanceledException)
            {
            }
            catch (IOException)
            {
            }
        }

        private void Flush(List<byte[]> batch)
        {
            if (batch.Count == 0) return;
            if (_owner.SignalCut(_mux.FrequencyHz) || _owner.IsGone(_device.Key))
            {
                batch.Clear();
                return;
            }
            var chunk = new byte[batch.Count * TsPacket.Size];
            for (var i = 0; i < batch.Count; i++) batch[i].CopyTo(chunk, i * TsPacket.Size);
            batch.Clear();
            if (!_queue.TryAdd(chunk)) Overflows++;
        }

        /// <summary>The simulator's own SI: SDT and EIT p/f every round (500 ms), NIT, EIT schedule and TDT every 4th.</summary>
        private IEnumerable<byte[]> Tables(TsSectionPacketizer sdt, TsSectionPacketizer nit, TsSectionPacketizer eit, TsSectionPacketizer tdt, int round)
        {
            var packets = new List<byte[]>();
            void Add(TsSectionPacketizer packetizer, byte[] section)
            {
                if (Wanted(packetizer.Pid)) packets.AddRange(packetizer.Packets(section));
            }
            var now = _owner.Time.GetUtcNow().UtcDateTime;
            var services = _mux.Services;
            Add(sdt, SectionWriter.Sdt(true, _mux.TransportStreamId, _mux.OriginalNetworkId, 1,
                services.Select(s => new SdtService(s.Sid, s.Type, s.Provider, s.Name, s.Encrypted, 4, true, true))));
            var events = Events(now);
            foreach (var service in services)
            {
                var mine = events.Where(e => e.Sid == service.Sid).Select(e => e.Event).OrderBy(e => e.StartUtc).ToList();
                var current = mine.Where(e => e.EndUtc > now).Take(2).ToList();
                var version = (int)((current.FirstOrDefault()?.EventId ?? 0) & 0x1F); // a new event on air bumps the version
                foreach (var section in SectionWriter.Eit(SiIds.EitPfActual, service.Sid, _mux.TransportStreamId, _mux.OriginalNetworkId, version, current))
                    Add(eit, section);
                if (round % 4 == 0)
                    foreach (var section in SectionWriter.Eit(0x50, service.Sid, _mux.TransportStreamId, _mux.OriginalNetworkId, version, mine))
                        Add(eit, section);
            }
            if (round % 4 == 0)
            {
                Add(nit, SectionWriter.Nit(true, _mux.OriginalNetworkId, 1, _mux.Network,
                    [new NitTransportStream(_mux.TransportStreamId, _mux.OriginalNetworkId,
                        services.Where(s => s.Lcn is not null).Select(s => new LogicalChannel(s.Sid, s.Lcn!.Value, true)).ToList(), _mux.FrequencyHz)]));
                Add(tdt, SectionWriter.Tdt(now));
            }
            return packets;
        }

        private List<(int Sid, EitEvent Event)> Events(DateTime now)
        {
            var minute = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0, DateTimeKind.Utc);
            var id = 1;
            return (_owner.Setup.Events ?? [])
                .Select(e => (e.Sid, new EitEvent(id++, minute.AddMinutes(e.OffsetMinutes), TimeSpan.FromMinutes(e.Minutes), 4, false,
                    e.Title, e.Text, null, e.Genre is { } g ? [g] : [], null)))
                .ToList();
        }

        public void Dispose()
        {
            _stop.Cancel();
            _pump.Join(TimeSpan.FromSeconds(2));
            _queue.Dispose();
            _stop.Dispose();
        }
    }
}
