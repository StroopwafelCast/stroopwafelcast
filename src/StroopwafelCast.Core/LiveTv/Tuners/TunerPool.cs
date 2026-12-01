using Microsoft.Extensions.Logging;

namespace StroopwafelCast.Core.LiveTv.Tuners;

/// <summary>Why a tuner was taken: someone watching (shares, lingers), or a guide grab (gives way to viewers).</summary>
public enum MuxUse
{
    Watch,
    Guide,
}

/// <summary>A tuner couldn't be had, with the message to show (503).</summary>
public sealed class TunerBusyException(string message) : Exception(message);

/// <summary>No lock on the frequency (502): the antenna or the multiplex.</summary>
public sealed class NoSignalException(string message) : Exception(message);

/// <summary>What one tuner is doing, for the admin.</summary>
public sealed record TunerSlotStatus(int Index, string State, string? Multiplex, SignalReading? Signal);

/// <summary>
/// The tuners of every device, kept open: the Si2168-D60 loads its firmware (~8 s over USB) every time its frontend is
/// opened, so a tuner is opened once (in the background, <see cref="WarmUp"/>) and stays open while StroopwafelCast runs.
/// A multiplex is tuned on one tuner and shared: every channel on it and every viewer use the same
/// <see cref="MuxSession"/>. A session nobody watches any more lingers <see cref="Linger"/> (zapping back is
/// instant), then frees the tuner. Guide grabs give their tuner up to a viewer; scans take every free tuner.
/// </summary>
public sealed class TunerPool(ITunerBackend backend, TimeProvider time, ILoggerFactory loggers) : IDisposable
{
    public static TimeSpan Linger { get; set; } = TimeSpan.FromSeconds(45);

    private readonly ILogger _logger = loggers.CreateLogger<TunerPool>();
    private readonly Lock _gate = new();
    private readonly Dictionary<string, DeviceState> _devices = new();

    private sealed class DeviceState(TunerDevice device)
    {
        public TunerDevice Device { get; set; } = device;
        public bool Present { get; set; } = true;
        public SlotState[] Slots { get; set; } = device.Tuners.Select(t => new SlotState(t.Index)).ToArray();
    }

    private enum SlotUse
    {
        Free,
        Scan,
        Mux,
    }

    private sealed class SlotState(int index)
    {
        public int Index { get; } = index;
        public Task<ITuner>? Handle { get; set; }
        public SlotUse Use { get; set; }
        public MuxSession? Session { get; set; }
    }

    public ITunerBackend Backend => backend;

    // ---- Devices ----------------------------------------------------------------------------------------------------

    /// <summary>Looks for devices again: new ones are added, gone ones end their sessions and close their tuners.</summary>
    public IReadOnlyList<TunerDevice> Discover()
    {
        IReadOnlyList<TunerDevice> found;
        try
        {
            found = backend.Discover();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TunerException)
        {
            _logger.LogWarning("Looking for TV tuners failed: {Message}", ex.Message);
            found = [];
        }
        List<DeviceState> gone = [];
        lock (_gate)
        {
            foreach (var device in found)
            {
                if (_devices.TryGetValue(device.Key, out var state) && state.Present)
                {
                    state.Device = device;
                    continue;
                }
                if (state is not null) _logger.LogInformation("TV tuner {Name} is back", device.Name);
                else _logger.LogInformation("Found TV tuner {Name} ({Count} tuners)", device.Name, device.Tuners.Count);
                _devices[device.Key] = new DeviceState(device);
            }
            foreach (var state in _devices.Values.Where(s => s.Present && found.All(f => f.Key != s.Device.Key)))
            {
                state.Present = false;
                gone.Add(state);
            }
        }
        foreach (var state in gone) Lost(state, "The TV stick was disconnected.");
        return found;
    }

    public IReadOnlyList<TunerDevice> Devices
    {
        get
        {
            lock (_gate) return _devices.Values.Where(d => d.Present).Select(d => d.Device).ToList();
        }
    }

    public TunerDevice? Device(string key)
    {
        lock (_gate) return _devices.TryGetValue(key, out var d) && d.Present ? d.Device : null;
    }

    /// <summary>Opens every tuner of the device in the background so the first tune doesn't wait for the firmware.</summary>
    public void WarmUp(string key)
    {
        DeviceState? state;
        lock (_gate)
        {
            if (!_devices.TryGetValue(key, out state) || !state.Present) return;
            foreach (var slot in state.Slots) slot.Handle ??= OpenAsync(state, slot);
        }
    }

    /// <summary>
    /// Closes the idle tuners of devices that aren't a tuner source (any more), so other programs can use the stick.
    /// </summary>
    public void Release(IReadOnlyCollection<string> keep)
    {
        List<Task<ITuner>> close = [];
        lock (_gate)
            foreach (var device in _devices.Values.Where(d => !keep.Contains(d.Device.Key)))
                foreach (var slot in device.Slots.Where(s => s.Use == SlotUse.Free && s.Handle is not null))
                {
                    close.Add(slot.Handle!);
                    slot.Handle = null;
                }
        foreach (var handle in close)
            _ = handle.ContinueWith(t =>
            {
                if (t.IsCompletedSuccessfully) t.Result.Dispose();
            }, TaskScheduler.Default);
    }

    /// <summary>Opens a tuner and makes the driver initialise it (the first tune blocks until its firmware is loaded).</summary>
    private Task<ITuner> OpenAsync(DeviceState state, SlotState slot) => Task.Run(async () =>
    {
        var started = time.GetTimestamp();
        var tuner = backend.Open(state.Device, slot.Index);
        try
        {
            // Any tune initialises the demodulator; the result doesn't matter.
            await tuner.TuneAsync(new TuneRequest(DeliverySystem.DvbT2, 474_000_000), new TuneTimeouts(TimeSpan.Zero, TimeSpan.Zero), CancellationToken.None);
        }
        catch (TunerException ex) when (ex is not TunerGoneException)
        {
            _logger.LogDebug("Warm-up tune of {Name} tuner {Index}: {Message}", state.Device.Name, slot.Index + 1, ex.Message);
        }
        _logger.LogInformation("{Name} tuner {Index} ready in {Seconds:0.0} s", state.Device.Name, slot.Index + 1, time.GetElapsedTime(started).TotalSeconds);
        return tuner;
    });

    private async Task<ITuner> HandleAsync(DeviceState state, SlotState slot)
    {
        Task<ITuner> handle;
        lock (_gate) handle = slot.Handle ??= OpenAsync(state, slot);
        try
        {
            return await handle;
        }
        catch (TunerException)
        {
            lock (_gate)
                if (slot.Handle == handle)
                    slot.Handle = null; // try opening again next time
            throw;
        }
    }

    // ---- Multiplexes -------------------------------------------------------------------------------------------------

    /// <summary>
    /// A lease on the multiplex: shares a session already on it, else tunes a free tuner, else (for a viewer) takes one
    /// from a guide grab or a session nobody watches. Throws <see cref="TunerBusyException"/> or <see cref="NoSignalException"/>.
    /// </summary>
    public async Task<MuxLease> AcquireAsync(string deviceKey, TuneRequest tuning, MuxUse use, CancellationToken ct)
    {
        MuxSession session;
        MuxSession? displaced = null;
        bool created;
        lock (_gate)
        {
            if (!_devices.TryGetValue(deviceKey, out var state) || !state.Present) throw new TunerBusyException("The TV stick isn't connected.");
            var existing = state.Slots.Select(s => s.Session).FirstOrDefault(s => s is { IsEnded: false } && s.Tuning.Key == tuning.Key);
            if (existing is not null)
            {
                session = existing;
                created = false;
            }
            else
            {
                var slot = state.Slots.FirstOrDefault(s => s.Use == SlotUse.Free)
                           ?? (use == MuxUse.Watch ? state.Slots.FirstOrDefault(s => s.Use == SlotUse.Mux && s.Session is { WatchLeases: 0 }) : null);
                if (slot is null)
                    throw new TunerBusyException(state.Slots.Any(s => s.Use == SlotUse.Scan)
                        ? "The TV stick is scanning for channels; try again in a minute."
                        : "All tuners are in use.");
                displaced = slot.Session;
                session = new MuxSession(this, state.Device, slot.Index, tuning, time, loggers.CreateLogger<MuxSession>());
                slot.Use = SlotUse.Mux;
                slot.Session = session;
                created = true;
            }
            session.AddLease(use);
        }

        var lease = new MuxLease(session, use);
        try
        {
            if (displaced is not null) await displaced.EndAsync(displaced.WatchLeases == 0 && displaced.GuideLeases > 0 ? "A viewer needed the tuner." : null);
            if (created)
            {
                var state = State(deviceKey) ?? throw new TunerBusyException("The TV stick isn't connected.");
                var slot = state.Slots[session.TunerIndex];
                try
                {
                    var tuner = await HandleAsync(state, slot);
                    await session.StartAsync(tuner, ct);
                }
                catch (TunerGoneException)
                {
                    Lost(state, "The TV stick was disconnected.");
                    throw new TunerBusyException("The TV stick isn't connected.");
                }
                catch (Exception ex)
                {
                    session.Fail(ex);
                    throw;
                }
            }
            else
            {
                await session.Ready.WaitAsync(ct);
            }
            return lease;
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    private DeviceState? State(string key)
    {
        lock (_gate) return _devices.TryGetValue(key, out var d) && d.Present ? d : null;
    }

    /// <summary>A session's last lease went away: it lingers (watched) or ends at once (guide only).</summary>
    internal void Released(MuxSession session, bool watched)
    {
        if (!watched) _ = session.EndAsync(null);
    }

    /// <summary>A session ended: its tuner is free again (it stays open).</summary>
    internal void SessionEnded(MuxSession session, bool deviceGone)
    {
        DeviceState? lost = null;
        lock (_gate)
        {
            if (_devices.TryGetValue(session.Device.Key, out var state))
            {
                var slot = state.Slots[session.TunerIndex];
                if (slot.Session == session)
                {
                    slot.Session = null;
                    slot.Use = SlotUse.Free;
                }
                if (deviceGone && state.Present)
                {
                    state.Present = false;
                    lost = state;
                }
            }
        }
        if (lost is not null) Lost(lost, "The TV stick was disconnected.");
    }

    /// <summary>The device went away: every session ends and its tuners are closed (they're dead).</summary>
    private void Lost(DeviceState state, string reason)
    {
        List<MuxSession> sessions;
        List<Task<ITuner>> handles;
        lock (_gate)
        {
            state.Present = false;
            sessions = state.Slots.Select(s => s.Session).OfType<MuxSession>().ToList();
            handles = state.Slots.Select(s => s.Handle).OfType<Task<ITuner>>().ToList();
            foreach (var slot in state.Slots)
            {
                slot.Handle = null;
                slot.Session = null;
                slot.Use = SlotUse.Free;
            }
        }
        _logger.LogWarning("TV tuner {Name}: {Reason}", state.Device.Name, reason);
        foreach (var session in sessions) _ = session.EndAsync(reason);
        foreach (var handle in handles)
            _ = handle.ContinueWith(t =>
            {
                if (t.IsCompletedSuccessfully) t.Result.Dispose();
            }, TaskScheduler.Default);
    }

    /// <summary>Ends sessions that lingered long enough since their last viewer (called every second).</summary>
    public void Sweep()
    {
        List<MuxSession> due;
        var now = time.GetUtcNow().UtcDateTime;
        lock (_gate)
            due = _devices.Values.SelectMany(d => d.Slots).Select(s => s.Session)
                .OfType<MuxSession>()
                .Where(s => s is { IsEnded: false, WatchLeases: 0, GuideLeases: 0, IdleSince: { } idle } && now - idle >= Linger)
                .ToList();
        foreach (var session in due) _ = session.EndAsync(null);
    }

    // ---- Scans ----------------------------------------------------------------------------------------------------

    /// <summary>Takes every tuner nobody watches (ending idle sessions and guide grabs) for a scan.</summary>
    public async Task<ScanTuners> TakeForScanAsync(string deviceKey, CancellationToken ct)
    {
        DeviceState state;
        List<SlotState> slots;
        List<MuxSession> displaced;
        lock (_gate)
        {
            if (!_devices.TryGetValue(deviceKey, out var found) || !found.Present) throw new TunerBusyException("The TV stick isn't connected.");
            state = found;
            slots = state.Slots.Where(s => s.Use == SlotUse.Free || (s.Use == SlotUse.Mux && s.Session is { WatchLeases: 0 })).ToList();
            if (slots.Count == 0) throw new TunerBusyException("All tuners are in use; scan when nobody is watching.");
            displaced = slots.Select(s => s.Session).OfType<MuxSession>().ToList();
            foreach (var slot in slots)
            {
                slot.Use = SlotUse.Scan;
                slot.Session = null;
            }
        }
        foreach (var session in displaced) await session.EndAsync("A channel scan needed the tuner.");
        var tuners = new List<ITuner>();
        try
        {
            foreach (var slot in slots) tuners.Add(await HandleAsync(state, slot).WaitAsync(ct));
        }
        catch
        {
            ReleaseScan(state, slots);
            throw;
        }
        return new ScanTuners(tuners, () => ReleaseScan(state, slots));
    }

    private void ReleaseScan(DeviceState state, List<SlotState> slots)
    {
        lock (_gate)
            foreach (var slot in slots.Where(s => s.Use == SlotUse.Scan))
                slot.Use = SlotUse.Free;
    }

    public bool IsScanning(string deviceKey)
    {
        lock (_gate) return _devices.TryGetValue(deviceKey, out var d) && d.Slots.Any(s => s.Use == SlotUse.Scan);
    }

    /// <summary>Sessions tuned on a device now (for passive guide collection and the admin).</summary>
    public IReadOnlyList<MuxSession> Sessions(string deviceKey)
    {
        lock (_gate)
            return _devices.TryGetValue(deviceKey, out var d)
                ? d.Slots.Select(s => s.Session).OfType<MuxSession>().Where(s => !s.IsEnded).ToList()
                : [];
    }

    public IReadOnlyList<TunerSlotStatus> Status(string deviceKey)
    {
        lock (_gate)
        {
            if (!_devices.TryGetValue(deviceKey, out var d) || !d.Present) return [];
            return d.Slots.Select(s => s.Use switch
            {
                SlotUse.Scan => new TunerSlotStatus(s.Index, "Scanning", null, null),
                SlotUse.Mux when s.Session is { } m => new TunerSlotStatus(s.Index,
                    m.WatchLeases > 0 ? "Watching" : m.GuideLeases > 0 ? "Guide" : "Idle", m.Tuning.Label, m.Signal),
                _ => new TunerSlotStatus(s.Index, "Free", null, null),
            }).ToList();
        }
    }

    public void Dispose()
    {
        List<MuxSession> sessions;
        List<Task<ITuner>> handles;
        lock (_gate)
        {
            sessions = _devices.Values.SelectMany(d => d.Slots).Select(s => s.Session).OfType<MuxSession>().ToList();
            handles = _devices.Values.SelectMany(d => d.Slots).Select(s => s.Handle).OfType<Task<ITuner>>().ToList();
            _devices.Clear();
        }
        foreach (var session in sessions) session.EndAsync("Shutting down.").Wait(TimeSpan.FromSeconds(3));
        foreach (var handle in handles)
            if (handle.IsCompletedSuccessfully)
                handle.Result.Dispose();
    }
}

/// <summary>Tuners taken for a scan; disposing gives them back.</summary>
public sealed class ScanTuners(IReadOnlyList<ITuner> tuners, Action release) : IDisposable
{
    private int _released;

    public IReadOnlyList<ITuner> Tuners => tuners;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _released, 1) == 0) release();
    }
}

/// <summary>One use of a tuned multiplex; disposing gives it back (the session lingers or ends).</summary>
public sealed class MuxLease(MuxSession session, MuxUse use) : IDisposable
{
    private int _released;

    public MuxSession Session => session;

    /// <summary>Cancelled when the session ends (unplugged, a viewer took a guide grab's tuner, shutdown).</summary>
    public CancellationToken Ended => session.Ended;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _released, 1) == 0) session.RemoveLease(use);
    }
}
