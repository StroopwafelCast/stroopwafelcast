using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using StroopwafelCast.Core.LiveTv.Tuners.Native;
using static StroopwafelCast.Core.LiveTv.Tuners.Native.LinuxDvb;

namespace StroopwafelCast.Core.LiveTv.Tuners;

/// <summary>
/// Real tuners through the Linux DVB API: discovery from /sys/class/dvb (frontends grouped by their USB device, so a
/// dual stick is one device with two tuners; RTL-SDR sticks left out, see <see cref="RtlSdr"/>), tuning with DVBv5 properties, the transport stream from the demux
/// (<c>DMX_OUT_TSDEMUX_TAP</c>: every demux fd gets its own stream, unlike the single-open dvr device).
/// </summary>
public sealed class LinuxDvbBackend(string deviceRoot = "/dev/dvb", string sysClassRoot = "/sys/class/dvb") : ITunerBackend
{
    /// <summary>Known USB ids, so the admin sees the product name rather than "HCW dualHD".</summary>
    private static readonly Dictionary<(string Vendor, string Product), string> KnownDevices = new()
    {
        [("2040", "0265")] = "Hauppauge WinTV-dualHD",
        [("2040", "8265")] = "Hauppauge WinTV-dualHD",
        [("2040", "026d")] = "Hauppauge WinTV-dualHD",
        [("2040", "826d")] = "Hauppauge WinTV-dualHD",
        [("2040", "0264")] = "Hauppauge WinTV-soloHD",
        [("2040", "8264")] = "Hauppauge WinTV-soloHD",
        [("2040", "8268")] = "Hauppauge WinTV-soloHD",
    };

    public bool Simulated => false;

    public IReadOnlyList<TunerDevice> Discover()
    {
        if (!Directory.Exists(deviceRoot)) return [];
        var frontends = new List<(int Adapter, int Frontend, string Group, UsbInfo? Usb)>();
        foreach (var adapterDir in Directory.EnumerateDirectories(deviceRoot, "adapter*"))
        {
            if (!int.TryParse(Path.GetFileName(adapterDir)["adapter".Length..], out var adapter)) continue;
            foreach (var frontendPath in Directory.EnumerateFiles(adapterDir, "frontend*"))
            {
                if (!int.TryParse(Path.GetFileName(frontendPath)["frontend".Length..], out var frontend)) continue;
                var (group, usb) = DeviceOf(adapter, frontend);
                frontends.Add((adapter, frontend, group ?? adapterDir, usb));
            }
        }

        var devices = new List<TunerDevice>();
        foreach (var group in frontends.GroupBy(f => f.Group).OrderBy(g => g.Min(f => f.Adapter)))
        {
            // An RTL-SDR is a radio, not a TV tuner: never offered, never opened (not even to read its name), so a radio
            // program can take it from the DVB driver at any time.
            if (group.First().Usb is { } stick && RtlSdr.IsRtlSdr(stick.Vendor, stick.Product)) continue;
            var slots = new List<TunerSlotInfo>();
            var systems = new HashSet<DeliverySystem>();
            string? error = null;
            var index = 0;
            foreach (var f in group.OrderBy(f => f.Adapter).ThenBy(f => f.Frontend))
            {
                var adapterPath = Path.Combine(deviceRoot, $"adapter{f.Adapter}");
                var chip = "DVB frontend";
                try
                {
                    using var frontend = DvbFrontend.Open(Path.Combine(adapterPath, $"frontend{f.Frontend}"), readWrite: false);
                    chip = frontend.Name();
                    foreach (var system in frontend.DeliverySystems()) systems.Add(system);
                }
                catch (TunerException ex)
                {
                    error ??= ex.Errno is EACCES or EPERM
                        ? "StroopwafelCast can't open the tuner: add the user it runs as to the video group."
                        : ex.Message;
                }
                // demux/dvr are per adapter; a second frontend on one adapter can't stream at the same time.
                if (slots.All(s => s.Path != adapterPath)) slots.Add(new TunerSlotInfo(index++, adapterPath, chip));
            }
            var usb = group.First().Usb;
            var name = usb is not null && KnownDevices.TryGetValue((usb.Vendor, usb.Product), out var known) ? known
                : usb is not null && (usb.Manufacturer ?? usb.ProductName) is not null ? $"{usb.Manufacturer} {usb.ProductName}".Trim()
                : slots[0].Chip;
            var key = usb is not null
                ? $"usb:{usb.Vendor}:{usb.Product}:{usb.Serial ?? usb.Path}"
                : $"dvb:{group.Key}";
            devices.Add(new TunerDevice(key, name, slots, [.. systems.Order()], error));
        }
        return devices;
    }

    public ITuner Open(TunerDevice device, int tunerIndex)
    {
        var slot = device.Tuners.First(t => t.Index == tunerIndex);
        return new LinuxTuner(slot.Path);
    }

    private sealed record UsbInfo(string Path, string Vendor, string Product, string? Serial, string? Manufacturer, string? ProductName);

    /// <summary>The sysfs device a frontend belongs to (its USB device when it has one).</summary>
    private (string? Group, UsbInfo? Usb) DeviceOf(int adapter, int frontend)
    {
        try
        {
            var link = Path.Combine(sysClassRoot, $"dvb{adapter}.frontend{frontend}", "device");
            if (LinuxDvb.RealPath(link) is not { } device) return (null, null);
            for (var dir = new DirectoryInfo(device); dir is not null && dir.FullName.StartsWith("/sys/devices", StringComparison.Ordinal); dir = dir.Parent)
            {
                var vendor = ReadSys(dir.FullName, "idVendor");
                var product = ReadSys(dir.FullName, "idProduct");
                if (vendor is null || product is null) continue;
                return (dir.FullName, new UsbInfo(dir.FullName, vendor, product, ReadSys(dir.FullName, "serial"),
                    ReadSys(dir.FullName, "manufacturer"), ReadSys(dir.FullName, "product")));
            }
            return (device, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (null, null);
        }
    }

    private static string? ReadSys(string dir, string name)
    {
        try
        {
            var path = Path.Combine(dir, name);
            return File.Exists(path) ? File.ReadAllText(path).Trim() is { Length: > 0 } text ? text : null : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // ---- One tuner ------------------------------------------------------------------------------------------------

    private sealed class LinuxTuner : ITuner
    {
        private readonly string _adapter;
        private readonly DvbFrontend _frontend;

        public LinuxTuner(string adapter)
        {
            _adapter = adapter;
            _frontend = DvbFrontend.Open(Path.Combine(adapter, "frontend0"), readWrite: true);
        }

        public async Task<TuneResult> TuneAsync(TuneRequest request, TuneTimeouts timeouts, CancellationToken ct)
        {
            var watch = Stopwatch.StartNew();
            _frontend.Tune(request);
            var status = FrontendStatus.None;
            while (true)
            {
                status = _frontend.ReadStatus();
                if (status.HasFlag(FrontendStatus.Lock)) return new TuneResult(true, status, watch.Elapsed, _frontend.ReadSignal());
                var noSignal = (status & (FrontendStatus.Signal | FrontendStatus.Carrier)) == 0;
                if (watch.Elapsed >= timeouts.Lock || (noSignal && watch.Elapsed >= timeouts.NoSignal)) break;
                await Task.Delay(50, ct);
            }
            return new TuneResult(false, status, watch.Elapsed, _frontend.ReadSignal());
        }

        public FrontendStatus ReadStatus() => _frontend.ReadStatus();

        public SignalReading ReadSignal() => _frontend.ReadSignal();

        public ITsReader OpenReader(IReadOnlyCollection<int> pids) => new DvbDemux(Path.Combine(_adapter, "demux0"), pids);

        public void Dispose() => _frontend.Dispose();
    }
}

/// <summary>A frontend (tuner + demodulator) file descriptor.</summary>
public sealed unsafe class DvbFrontend : IDisposable
{
    private int _fd;

    private DvbFrontend(int fd) => _fd = fd;

    public static DvbFrontend Open(string path, bool readWrite)
    {
        var fd = LinuxDvb.Open(path, (readWrite ? ORdWr : ORdOnly) | ONonBlock | OCloExec);
        if (fd < 0)
        {
            var errno = LastError;
            throw errno == EBUSY
                ? new TunerException("The tuner is in use by another program.", errno)
                : new TunerException($"Can't open {path}: {Describe(errno)}", errno);
        }
        return new DvbFrontend(fd);
    }

    public string Name()
    {
        FrontendInfo info;
        Check(Ioctl(_fd, FeGetInfo, &info), "FE_GET_INFO");
        var span = new ReadOnlySpan<byte>(info.Name, 128);
        var end = span.IndexOf((byte)0);
        return Encoding.UTF8.GetString(end < 0 ? span : span[..end]).Trim();
    }

    public IReadOnlyList<DeliverySystem> DeliverySystems()
    {
        var property = new DtvProperty { Cmd = DtvEnumDelsys };
        var properties = new DtvProperties { Num = 1, Props = &property };
        Check(Ioctl(_fd, FeGetProperty, &properties), "DTV_ENUM_DELSYS");
        var length = Math.Min(32, (int)BinaryPrimitives.ReadUInt32LittleEndian(new ReadOnlySpan<byte>(property.Union + 32, 4)));
        var result = new List<DeliverySystem>();
        for (var i = 0; i < length; i++)
        {
            DeliverySystem? system = property.Union[i] switch
            {
                (byte)SysDvbt => DeliverySystem.DvbT,
                (byte)SysDvbt2 => DeliverySystem.DvbT2,
                (byte)SysDvbcAnnexA => DeliverySystem.DvbC,
                _ => null,
            };
            if (system is { } s && !result.Contains(s)) result.Add(s);
        }
        return result;
    }

    public void Tune(TuneRequest request)
    {
        var clear = new DtvProperty { Cmd = DtvClear };
        var clearAll = new DtvProperties { Num = 1, Props = &clear };
        Check(Ioctl(_fd, FeSetProperty, &clearAll), "DTV_CLEAR");

        var props = new DtvProperty[16];
        var n = 0;
        void Set(uint cmd, uint value) => props[n++] = new DtvProperty { Cmd = cmd, Data = value };
        switch (request.System)
        {
            case DeliverySystem.DvbT or DeliverySystem.DvbT2:
                Set(DtvDeliverySystem, request.System == DeliverySystem.DvbT2 ? SysDvbt2 : SysDvbt);
                Set(DtvFrequency, (uint)request.FrequencyHz);
                Set(DtvBandwidthHz, (uint)request.BandwidthHz); // required: 0 is EINVAL on the Si2168
                Set(DtvInversion, InversionAuto);
                Set(DtvCodeRateHp, FecAuto);
                Set(DtvCodeRateLp, FecAuto);
                Set(DtvModulation, QamAuto);
                Set(DtvTransmissionMode, TransmissionModeAuto);
                Set(DtvGuardInterval, GuardIntervalAuto);
                Set(DtvHierarchy, HierarchyAuto);
                if (request.System == DeliverySystem.DvbT2) Set(DtvStreamId, request.PlpId is { } plp ? (uint)plp : NoStreamIdFilter);
                break;
            case DeliverySystem.DvbC:
                Set(DtvDeliverySystem, SysDvbcAnnexA);
                Set(DtvFrequency, (uint)request.FrequencyHz);
                Set(DtvSymbolRate, 6_875_000);
                Set(DtvModulation, QamAuto);
                Set(DtvInnerFec, FecAuto);
                Set(DtvInversion, InversionAuto);
                break;
        }
        Set(DtvTune, 0);
        fixed (DtvProperty* p = props)
        {
            var all = new DtvProperties { Num = (uint)n, Props = p };
            Check(Ioctl(_fd, FeSetProperty, &all), "FE_SET_PROPERTY");
        }
    }

    /// <summary>The lock state; None while the frontend isn't active yet (the Si2168 answers EAGAIN then).</summary>
    public FrontendStatus ReadStatus()
    {
        uint status = 0;
        if (Ioctl(_fd, FeReadStatus, &status) < 0)
        {
            var errno = LastError;
            // EAGAIN: not active yet; EREMOTEIO: the demodulator is busy (loading its firmware takes ~8 s on the Si2168-D60).
            if (errno is EAGAIN or EINTR or EREMOTEIO) return FrontendStatus.None;
            throw Error(errno, "FE_READ_STATUS");
        }
        return (FrontendStatus)(status & 0x1F);
    }

    public SignalReading ReadSignal()
    {
        Span<DtvProperty> props = stackalloc DtvProperty[3];
        props[0].Cmd = DtvStatSignalStrength;
        props[1].Cmd = DtvStatCnr;
        props[2].Cmd = DtvStatErrorBlockCount;
        fixed (DtvProperty* p = props)
        {
            var all = new DtvProperties { Num = 3, Props = p };
            if (Ioctl(_fd, FeGetProperty, &all) < 0)
            {
                var errno = LastError;
                if (errno is ENODEV) throw Error(errno, "FE_GET_PROPERTY");
                return SignalReading.None;
            }
        }
        var (strengthScale, strength) = Stat(props[0]);
        var (cnrScale, cnr) = Stat(props[1]);
        var (blockScale, blocks) = Stat(props[2]);
        return new SignalReading(
            strengthScale == FeScaleDecibel ? strength / 1000d : null,
            strengthScale == FeScaleRelative ? Math.Round(strength * 100d / 65535, 1) : null,
            cnrScale == FeScaleDecibel ? cnr / 1000d : null,
            blockScale == FeScaleCounter ? blocks : null);
    }

    /// <summary>The first value of a statistic (len, then 9-byte {scale, value} entries).</summary>
    private static (byte Scale, long Value) Stat(DtvProperty property)
    {
        var union = new ReadOnlySpan<byte>(property.Union, 56);
        if (union[0] == 0) return (FeScaleNotAvailable, 0);
        return (union[1], BinaryPrimitives.ReadInt64LittleEndian(union.Slice(2, 8)));
    }

    private static void Check(int result, string what)
    {
        if (result < 0) throw Error(LastError, what);
    }

    private static TunerException Error(int errno, string what) => errno == ENODEV
        ? new TunerGoneException("The TV stick was disconnected.")
        : new TunerException($"{what} failed: {Describe(errno)}", errno);

    public void Dispose()
    {
        var fd = Interlocked.Exchange(ref _fd, -1);
        if (fd >= 0) LinuxDvb.Close(fd);
    }
}

/// <summary>A demux filter delivering the chosen PIDs as transport stream on its own fd.</summary>
public sealed unsafe class DvbDemux : ITsReader
{
    public const int BufferSize = 4 * 1024 * 1024;

    private int _fd;
    private long _overflows;

    public DvbDemux(string path, IReadOnlyCollection<int> pids)
    {
        if (pids.Count == 0) throw new ArgumentException("At least one PID is needed.", nameof(pids));
        _fd = LinuxDvb.Open(path, ORdWr | ONonBlock | OCloExec);
        if (_fd < 0) throw new TunerException($"Can't open {path}: {Describe(LastError)}", LastError);
        try
        {
            // The buffer size has to be set before the filter starts (EBUSY after).
            Check(Ioctl(_fd, DmxSetBufferSize, (nuint)BufferSize), "DMX_SET_BUFFER_SIZE");
            var first = pids.First();
            var filter = new DmxPesFilterParams
            {
                Pid = (ushort)first,
                Input = DmxInFrontend,
                Output = DmxOutTsDemuxTap,
                PesType = DmxPesOther,
                Flags = DmxImmediateStart,
            };
            Check(Ioctl(_fd, DmxSetPesFilter, &filter), "DMX_SET_PES_FILTER");
            foreach (var pid in pids.Skip(1)) AddPid(pid);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public long Overflows => Interlocked.Read(ref _overflows);

    public void AddPid(int pid)
    {
        var value = (ushort)pid;
        Check(Ioctl(_fd, DmxAddPid, &value), "DMX_ADD_PID");
    }

    public void RemovePid(int pid)
    {
        var value = (ushort)pid;
        if (Ioctl(_fd, DmxRemovePid, &value) < 0 && LastError == ENODEV) throw new TunerGoneException("The TV stick was disconnected.");
    }

    public int Read(Span<byte> buffer, int timeoutMs)
    {
        var poll = new PollFd { Fd = _fd, Events = PollIn };
        var ready = Poll(&poll, 1, timeoutMs);
        if (ready < 0)
        {
            var errno = LastError;
            if (errno == EINTR) return 0;
            throw new TunerException($"poll failed: {Describe(errno)}", errno);
        }
        if (ready == 0) return 0;
        if ((poll.Revents & (PollErr | PollHup | PollNval)) != 0 && (poll.Revents & PollIn) == 0)
        {
            // POLLERR alone is how the demux reports a buffer overflow; the read below says which it is.
        }
        fixed (byte* p = buffer)
        {
            var n = LinuxDvb.Read(_fd, p, (nuint)buffer.Length);
            if (n >= 0) return (int)n;
            var errno = LastError;
            switch (errno)
            {
                case EAGAIN or EINTR:
                    return 0;
                case EOVERFLOW:
                    Interlocked.Increment(ref _overflows);
                    return 0;
                case ENODEV:
                    throw new TunerGoneException("The TV stick was disconnected.");
                default:
                    throw new TunerException($"Reading the stream failed: {Describe(errno)}", errno);
            }
        }
    }

    private static void Check(int result, string what)
    {
        if (result >= 0) return;
        var errno = LastError;
        throw errno == ENODEV ? new TunerGoneException("The TV stick was disconnected.") : new TunerException($"{what} failed: {Describe(errno)}", errno);
    }

    public void Dispose()
    {
        var fd = Interlocked.Exchange(ref _fd, -1);
        if (fd >= 0) LinuxDvb.Close(fd);
    }
}
