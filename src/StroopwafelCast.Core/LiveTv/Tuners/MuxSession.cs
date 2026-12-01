using StroopwafelCast.Core.LiveTv.Tuners.Si;
using Microsoft.Extensions.Logging;

namespace StroopwafelCast.Core.LiveTv.Tuners;

/// <summary>
/// One tuned multiplex: a demux reader on its own thread hands every packet to whoever subscribed to its PID (channel
/// streams, the guide collector). It always reads the PAT (to find a service's PMT) and the EIT (guide). It notices a
/// lost signal (no packets for <see cref="SignalLostAfter"/>) and an unplugged stick (the session ends).
/// </summary>
public sealed class MuxSession
{
    public static TimeSpan SignalLostAfter { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>PIDs every session reads: PAT, EIT.</summary>
    public static readonly int[] BasePids = [SiIds.PatPid, SiIds.EitPid];

    private readonly TunerPool _pool;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _ended = new();
    private readonly Dictionary<int, int> _pidCounts = new();
    private Subscription[] _subscriptions = [];
    private readonly SectionAssembler _pat = new();
    private TaskCompletionSource<Pat> _patSeen = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private ITuner? _tuner;
    private ITsReader? _reader;
    private Thread? _thread;
    private Task? _ending;
    private long _bytesIn;
    private long _lastPacketTicks;
    private int _watch, _guide;
    private DateTime? _idleSince;
    private bool _everWatched;

    internal MuxSession(TunerPool pool, TunerDevice device, int tunerIndex, TuneRequest tuning, TimeProvider time, ILogger<MuxSession> logger)
    {
        _pool = pool;
        Device = device;
        TunerIndex = tunerIndex;
        Tuning = tuning;
        _time = time;
        _logger = logger;
    }

    public TunerDevice Device { get; }
    public int TunerIndex { get; }
    public TuneRequest Tuning { get; }
    public SignalReading? Signal { get; private set; }
    public TimeSpan? LockTime { get; private set; }
    public bool SignalLost { get; private set; }
    public long BytesIn => Interlocked.Read(ref _bytesIn);
    public Pat? Pat { get; private set; }
    public string? EndReason { get; private set; }
    public bool IsEnded => _ended.IsCancellationRequested;
    public CancellationToken Ended => _ended.Token;
    public Task Ready => _ready.Task;

    public int WatchLeases
    {
        get
        {
            lock (_gate) return _watch;
        }
    }

    public int GuideLeases
    {
        get
        {
            lock (_gate) return _guide;
        }
    }

    /// <summary>When the last lease went away, while nobody uses the session.</summary>
    public DateTime? IdleSince
    {
        get
        {
            lock (_gate) return _idleSince;
        }
    }

    /// <summary>Raised on the read thread when the signal goes (true) or comes back (false).</summary>
    public event Action<bool>? SignalChanged;

    /// <summary>Raised when a new PAT version arrives (services moved, PMT PIDs changed).</summary>
    public event Action<Pat>? PatChanged;

    internal void AddLease(MuxUse use)
    {
        lock (_gate)
        {
            if (use == MuxUse.Watch)
            {
                _watch++;
                _everWatched = true;
            }
            else _guide++;
            _idleSince = null;
        }
    }

    internal void RemoveLease(MuxUse use)
    {
        bool idle;
        bool watched;
        lock (_gate)
        {
            if (use == MuxUse.Watch) _watch = Math.Max(0, _watch - 1);
            else _guide = Math.Max(0, _guide - 1);
            idle = _watch == 0 && _guide == 0;
            watched = _everWatched;
            if (idle) _idleSince = _time.GetUtcNow().UtcDateTime;
        }
        if (idle) _pool.Released(this, watched);
    }

    /// <summary>Tunes and starts reading; throws <see cref="NoSignalException"/> without lock.</summary>
    internal async Task StartAsync(ITuner tuner, CancellationToken ct)
    {
        _tuner = tuner;
        var result = await tuner.TuneAsync(Tuning, TuneTimeouts.For(Tuning.System), ct);
        Signal = result.Signal;
        if (!result.Locked)
        {
            _logger.LogInformation("{Device} tuner {Index}: no signal on {Frequency} ({System})", Device.Name, TunerIndex + 1, Tuning.Label, Tuning.System);
            throw new NoSignalException($"No signal on {Tuning.Label}: check the antenna.");
        }
        LockTime = result.Elapsed;
        _logger.LogInformation("Tuned {Device} tuner {Index} to {Frequency} ({System}): lock in {Seconds:0.0} s, {Strength}, {Cnr}",
            Device.Name, TunerIndex + 1, Tuning.Label, Tuning.System, result.Elapsed.TotalSeconds, Describe(result.Signal), result.Signal.CnrDb is { } c ? $"{c:0.0} dB" : "C/N unknown");
        int[] pids;
        lock (_gate)
        {
            foreach (var pid in BasePids) _pidCounts[pid] = 1;
            pids = [.. _pidCounts.Keys];
        }
        _reader = tuner.OpenReader(pids);
        Interlocked.Exchange(ref _lastPacketTicks, _time.GetUtcNow().UtcTicks);
        _thread = new Thread(Loop) { IsBackground = true, Name = $"tuner-{TunerIndex + 1}" };
        _thread.Start();
        _ready.TrySetResult();
    }

    public static string Describe(SignalReading signal) => signal.StrengthDbm is { } dbm ? $"{dbm:0} dBm"
        : signal.StrengthPercent is { } percent ? $"{percent:0} %" : "strength unknown";

    internal void Fail(Exception ex)
    {
        _ready.TrySetException(ex);
        _ = EndAsync(null);
    }

    /// <summary>The PAT, waiting up to <paramref name="timeout"/> for the first one.</summary>
    public async Task<Pat> PatAsync(TimeSpan timeout, CancellationToken ct)
    {
        if (Pat is { } pat) return pat;
        try
        {
            return await _patSeen.Task.WaitAsync(timeout, ct);
        }
        catch (TimeoutException)
        {
            throw new NoSignalException($"No programme table on {Tuning.Label} (weak signal?).");
        }
    }

    /// <summary>Hands every packet of these PIDs to <paramref name="handler"/>, on the read thread, until disposed.</summary>
    public IDisposable Subscribe(IReadOnlyCollection<int> pids, TsPacketizer.PacketHandler handler)
    {
        var subscription = new Subscription(this, [.. pids.Distinct()], handler);
        List<int> added = [];
        lock (_gate)
        {
            _subscriptions = [.. _subscriptions, subscription];
            foreach (var pid in subscription.Pids)
            {
                var count = _pidCounts.GetValueOrDefault(pid);
                _pidCounts[pid] = count + 1;
                if (count == 0) added.Add(pid);
            }
        }
        foreach (var pid in added) Try(() => _reader?.AddPid(pid));
        return subscription;
    }

    private void Unsubscribe(Subscription subscription)
    {
        List<int> removed = [];
        lock (_gate)
        {
            if (!_subscriptions.Contains(subscription)) return;
            _subscriptions = _subscriptions.Where(s => s != subscription).ToArray();
            foreach (var pid in subscription.Pids)
            {
                var count = _pidCounts.GetValueOrDefault(pid) - 1;
                if (count <= 0 && !BasePids.Contains(pid))
                {
                    _pidCounts.Remove(pid);
                    removed.Add(pid);
                }
                else _pidCounts[pid] = Math.Max(1, count);
            }
        }
        foreach (var pid in removed) Try(() => _reader?.RemovePid(pid));
    }

    private void Try(Action action)
    {
        try
        {
            action();
        }
        catch (TunerGoneException)
        {
            _ = EndAsync("The TV stick was disconnected.", deviceGone: true);
        }
        catch (Exception ex) when (ex is TunerException or ObjectDisposedException)
        {
            _logger.LogDebug("Changing the PIDs on {Frequency}: {Message}", Tuning.Label, ex.Message);
        }
    }

    private sealed class Subscription(MuxSession owner, int[] pids, TsPacketizer.PacketHandler handler) : IDisposable
    {
        public int[] Pids { get; } = pids;
        public TsPacketizer.PacketHandler Handler { get; } = handler;

        public void Dispose() => owner.Unsubscribe(this);
    }

    private void Loop()
    {
        var buffer = new byte[TsPacket.Size * 512];
        var packetizer = new TsPacketizer();
        var nextSignal = DateTime.MinValue;
        var ct = _ended.Token;
        var reported = 0L;
        while (!ct.IsCancellationRequested)
        {
            int n;
            try
            {
                n = _reader!.Read(buffer, 200);
            }
            catch (TunerGoneException)
            {
                _ = EndAsync("The TV stick was disconnected.", deviceGone: true);
                return;
            }
            catch (Exception ex) when (ex is TunerException or ObjectDisposedException)
            {
                if (ct.IsCancellationRequested) return;
                _logger.LogWarning("Reading {Frequency} failed: {Message}", Tuning.Label, ex.Message);
                _ = EndAsync(ex.Message);
                return;
            }
            var now = _time.GetUtcNow().UtcDateTime;
            if (n > 0)
            {
                Interlocked.Add(ref _bytesIn, n);
                Interlocked.Exchange(ref _lastPacketTicks, now.Ticks);
                if (SignalLost)
                {
                    SignalLost = false;
                    _logger.LogInformation("Signal back on {Frequency}", Tuning.Label);
                    Raise(false);
                }
                packetizer.Push(buffer.AsSpan(0, n), Dispatch);
            }
            else if (!SignalLost && now.Ticks - Interlocked.Read(ref _lastPacketTicks) > SignalLostAfter.Ticks)
            {
                SignalLost = true;
                _logger.LogWarning("Signal lost on {Frequency}", Tuning.Label);
                Raise(true);
            }
            if (now >= nextSignal)
            {
                nextSignal = now.AddSeconds(2);
                try
                {
                    Signal = _tuner!.ReadSignal();
                }
                catch (TunerGoneException)
                {
                    _ = EndAsync("The TV stick was disconnected.", deviceGone: true);
                    return;
                }
                catch (TunerException)
                {
                    // keep the last reading
                }
                if (_reader!.Overflows is var overflows && overflows > reported)
                {
                    _logger.LogWarning("{Frequency}: the tuner's buffer overflowed {Count} times (packets lost)", Tuning.Label, overflows - reported);
                    reported = overflows;
                }
            }
        }
    }

    private void Raise(bool lost)
    {
        try
        {
            SignalChanged?.Invoke(lost);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Signal handler failed");
        }
    }

    private void Dispatch(ReadOnlySpan<byte> packet)
    {
        var pid = TsPacket.Pid(packet);
        if (pid == SiIds.PatPid)
        {
            var bytes = packet.ToArray();
            _pat.Push(bytes, section =>
            {
                if (section.Span[0] != SiIds.PatTable) return;
                var pat = Si.Pat.Parse(section.Span);
                if (Pat is { } old && old.Version == pat.Version && old.TransportStreamId == pat.TransportStreamId) return;
                var first = Pat is null;
                Pat = pat;
                _patSeen.TrySetResult(pat);
                if (!first)
                {
                    _logger.LogInformation("New programme table on {Frequency} (version {Version})", Tuning.Label, pat.Version);
                    try
                    {
                        PatChanged?.Invoke(pat);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "PAT handler failed");
                    }
                }
            });
        }
        foreach (var subscription in _subscriptions)
        {
            if (Array.IndexOf(subscription.Pids, pid) < 0) continue;
            try
            {
                subscription.Handler(packet);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "A packet handler failed on {Frequency}", Tuning.Label);
            }
        }
    }

    /// <summary>Stops reading and frees the tuner (it stays open). Idempotent; awaits the read thread.</summary>
    public Task EndAsync(string? reason, bool deviceGone = false)
    {
        lock (_gate)
        {
            if (_ending is not null) return _ending;
            EndReason = reason;
            _ending = Task.Run(() =>
            {
                _ended.Cancel();
                _ready.TrySetException(new TunerBusyException(reason ?? "The tuner was released."));
                if (_thread is not null && _thread != Thread.CurrentThread) _thread.Join(TimeSpan.FromSeconds(3));
                try
                {
                    _reader?.Dispose();
                }
                catch (Exception ex) when (ex is TunerException or ObjectDisposedException)
                {
                }
                _logger.LogInformation("{Device} tuner {Index} released {Frequency}{Reason}", Device.Name, TunerIndex + 1, Tuning.Label,
                    reason is null ? "" : $": {reason}");
                _pool.SessionEnded(this, deviceGone);
            });
            // Observe the exception set on _ready so a failed start isn't reported as unobserved.
            _ = _ready.Task.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            return _ending;
        }
    }
}
