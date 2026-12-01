using StroopwafelCast.Core.LiveTv.Tuners.Si;

namespace StroopwafelCast.Core.LiveTv.Tuners;

/// <summary>
/// A tuner channel's service as broadcast, for a recording made as broadcast: every stream its PMT lists (every audio
/// track, subtitles, teletext) with the PMT and PCR, behind a PAT that lists only it, read on a lease of its own on
/// the multiplex (shared with whoever watches that frequency, <see cref="TunerPool"/>). No ffmpeg, no GPU. Packets go to
/// the sink on the session's read thread, so it must not block. It ends with the multiplex session (unplugged, shut
/// down), or when the service changes its streams (open a new one).
/// </summary>
public sealed class ServiceTap : IDisposable
{
    private readonly MuxLease _lease;
    private readonly Action<byte[]> _sink;
    private readonly int _pmtPid;
    private readonly int _pmtVersion;
    private readonly HashSet<int> _streamPids;
    private readonly byte[] _pat;
    private readonly TsSectionPacketizer _patPackets = new(SiIds.PatPid);
    private readonly SectionAssembler _pmtAssembler = new();
    private readonly Action<ServiceTap>? _onDispose;
    private IDisposable? _subscription;
    private volatile string? _changed;
    private long _bytesIn;
    private int _disposed;

    private ServiceTap(MuxLease lease, TunerChannel channel, int transportStreamId, int pmtPid, Pmt pmt, Action<byte[]> sink, DateTime now,
        Action<ServiceTap>? onDispose)
    {
        _lease = lease;
        Channel = channel;
        _sink = sink;
        _pmtPid = pmtPid;
        _pmtVersion = pmt.Version;
        _streamPids = Recorded(pmt).Select(s => s.Pid).ToHashSet();
        Streams = Recorded(pmt).ToList();
        _pat = SectionWriter.Pat(transportStreamId, 0, [new PatProgram(channel.ServiceId, pmtPid)]);
        _onDispose = onDispose;
        StartedAt = now;
    }

    public TunerChannel Channel { get; }

    /// <summary>The streams recorded (the PMT's video, audio, subtitles and teletext).</summary>
    public IReadOnlyList<PmtStream> Streams { get; }

    public DateTime StartedAt { get; }
    public long BytesIn => Interlocked.Read(ref _bytesIn);
    public bool SignalLost => _lease.Session.SignalLost;

    public bool IsEnded => _changed is not null || _lease.Session.IsEnded || Volatile.Read(ref _disposed) == 1;

    /// <summary>Why it ended, for the recording's notes.</summary>
    public string? EndReason => _changed ?? (_lease.Session.IsEnded ? _lease.Session.EndReason ?? "the tuner was released" : null);

    /// <summary>
    /// Takes a lease on the channel's multiplex and starts handing its service's packets to <paramref name="sink"/>.
    /// Throws <see cref="TunerBusyException"/> (no tuner free), <see cref="NoSignalException"/>,
    /// <see cref="ChannelUnavailableException"/> (moved, no picture).
    /// </summary>
    public static async Task<ServiceTap> OpenAsync(TunerPool pool, TunerChannel channel, Action<byte[]> sink, TimeProvider time,
        Action<ServiceTap>? onDispose, CancellationToken ct)
    {
        var lease = await pool.AcquireAsync(channel.DeviceKey, channel.Tuning, MuxUse.Watch, ct);
        try
        {
            var session = lease.Session;
            var pat = await session.PatAsync(TimeSpan.FromSeconds(3), ct);
            var program = pat.Programs.FirstOrDefault(p => p.ProgramNumber == channel.ServiceId)
                          ?? throw new ChannelUnavailableException("This channel moved: scan for channels again.");
            var pmt = await ReadPmtAsync(session, program.Pid, channel.ServiceId, ct);
            if (pmt.Streams.All(s => s.Kind != EsKind.Video)) throw new ChannelUnavailableException("This channel has no picture.");
            var tap = new ServiceTap(lease, channel, pat.TransportStreamId, program.Pid, pmt, sink, time.GetUtcNow().UtcDateTime, onDispose);
            tap._subscription = session.Subscribe([SiIds.PatPid, program.Pid, pmt.PcrPid, .. tap._streamPids], tap.OnPacket);
            return tap;
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    /// <summary>What's recorded of a service: its pictures, sound, subtitles and teletext (not data, apps or ad markers).</summary>
    public static IEnumerable<PmtStream> Recorded(Pmt pmt) => pmt.Streams.Where(s => s.Kind != EsKind.Other);

    /// <summary>The service's PMT, waiting up to 3 s.</summary>
    public static async Task<Pmt> ReadPmtAsync(MuxSession session, int pmtPid, int serviceId, CancellationToken ct)
    {
        var found = new TaskCompletionSource<Pmt>(TaskCreationOptions.RunContinuationsAsynchronously);
        var assembler = new SectionAssembler();
        using var subscription = session.Subscribe([pmtPid], packet => assembler.Push(packet, section =>
        {
            if (section.Span[0] != SiIds.PmtTable) return;
            var pmt = Pmt.Parse(section.Span);
            if (pmt.ProgramNumber == serviceId) found.TrySetResult(pmt);
        }));
        try
        {
            return await found.Task.WaitAsync(TimeSpan.FromSeconds(3), ct);
        }
        catch (TimeoutException)
        {
            throw new ChannelUnavailableException("The channel's programme table didn't arrive (weak signal?).");
        }
    }

    private void OnPacket(ReadOnlySpan<byte> packet)
    {
        if (IsEnded) return;
        var pid = TsPacket.Pid(packet);
        byte[] bytes;
        if (pid == SiIds.PatPid)
        {
            // Only this service in the PAT.
            if (!TsPacket.PayloadUnitStart(packet)) return;
            bytes = _patPackets.Packets(_pat)[0];
        }
        else
        {
            bytes = packet.ToArray();
            if (pid == _pmtPid) WatchPmt(bytes);
        }
        Interlocked.Add(ref _bytesIn, bytes.Length);
        _sink(bytes);
    }

    /// <summary>A new PMT version with other streams: this tap ends (the recording opens a new one with them).</summary>
    private void WatchPmt(byte[] packet)
    {
        _pmtAssembler.Push(packet, section =>
        {
            if (section.Span[0] != SiIds.PmtTable) return;
            var pmt = Pmt.Parse(section.Span);
            if (pmt.ProgramNumber != Channel.ServiceId || pmt.Version == _pmtVersion) return;
            if (!Recorded(pmt).Select(s => s.Pid).ToHashSet().SetEquals(_streamPids)) _changed = "the channel changed its streams";
        });
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        _subscription?.Dispose();
        _lease.Dispose();
        _onDispose?.Invoke(this);
    }
}
