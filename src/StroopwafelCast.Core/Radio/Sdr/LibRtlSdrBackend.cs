using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using StroopwafelCast.Core.LiveTv.Tuners;
using Microsoft.Extensions.Logging;

namespace StroopwafelCast.Core.Radio.Sdr;

/// <summary>
/// RTL-SDR sticks through librtlsdr. librtlsdr unbinds the kernel's DVB driver from the stick while it's open and
/// binds it back on close, so nothing needs blacklisting. Keys are <c>rtlsdr:{vendor}:{product}:{serial}</c> (most
/// generic sticks share serial 00000001; then the USB port is added). A stick we may not open has the same key: its serial is
/// also in sysfs, which everyone can read.
/// </summary>
public sealed class LibRtlSdrBackend(ILoggerFactory loggers, string sysUsbRoot = "/sys/bus/usb/devices") : IRadioBackend
{
    public bool Simulated => false;
    public string? Problem { get; private set; }

    public sealed record UsbStick(string Path, string Vendor, string Product, string Serial, string Name, int Bus, int Address, bool Usb3);

    public IReadOnlyList<RadioDevice> Discover() => Enumerate().Select(e => e.Device).ToList();

    private unsafe List<(RadioDevice Device, uint Index)> Enumerate()
    {
        uint count;
        try
        {
            count = LibRtlSdr.GetDeviceCount();
            Problem = null;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            Problem = "Install librtlsdr on the server (apt install rtl-sdr) to use an RTL-SDR stick.";
            return [];
        }
        var sticks = UsbSticks();
        var result = new List<(RadioDevice, uint)>();
        var manufacturer = stackalloc byte[256];
        var product = stackalloc byte[256];
        var serial = stackalloc byte[256];
        for (uint i = 0; i < count; i++)
        {
            string m = "", p = "", s = "";
            if (LibRtlSdr.GetDeviceUsbStrings(i, manufacturer, product, serial) == 0)
            {
                m = LibRtlSdr.Text(manufacturer);
                p = LibRtlSdr.Text(product);
                s = LibRtlSdr.Text(serial);
            }
            result.Add((Describe(sticks, (int)i, s, $"{m} {p}".Trim()), i));
        }
        return result;
    }

    /// <summary>The key and name of librtlsdr's stick <paramref name="index"/>; it gives no serial and name for one we may not open.</summary>
    public static RadioDevice Describe(IReadOnlyList<UsbStick> sticks, int index, string serial, string name)
    {
        // The sysfs stick for this index: by serial when that's unique, else in bus order.
        var bySerial = sticks.Where(s => s.Serial == serial).ToList();
        var stick = bySerial.Count == 1 ? bySerial[0] : sticks.ElementAtOrDefault(index);
        if (serial.Length == 0) serial = stick?.Serial ?? "";
        if (name.Length == 0) name = stick?.Name ?? "";
        var duplicate = sticks.Count(s => s.Serial == serial) > 1;
        return new RadioDevice(stick is null ? $"rtlsdr:index:{index}"
            : $"rtlsdr:{stick.Vendor}:{stick.Product}:{serial}{(duplicate ? ":" + Path.GetFileName(stick.Path) : "")}",
            name.Length == 0 ? "RTL-SDR" : $"RTL-SDR ({name})", stick?.Usb3 ?? false);
    }

    public IReadOnlyList<UsbStick> UsbSticks()
    {
        var sticks = new List<UsbStick>();
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(sysUsbRoot))
            {
                var vendor = Read(dir, "idVendor");
                var product = Read(dir, "idProduct");
                if (vendor is null || product is null || !RtlSdr.IsRtlSdr(vendor, product)) continue;
                sticks.Add(new UsbStick(dir, vendor, product, Read(dir, "serial") ?? "", $"{Read(dir, "manufacturer")} {Read(dir, "product")}".Trim(),
                    int.TryParse(Read(dir, "busnum"), out var bus) ? bus : 0, int.TryParse(Read(dir, "devnum"), out var dev) ? dev : 0, InUsb3Port(dir)));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return [.. sticks.OrderBy(s => s.Bus).ThenBy(s => s.Address)];
    }

    /// <summary>
    /// Whether the stick's port also has a USB 3 side. Linux links the two sides of such a port (<c>port/peer</c>). It does not
    /// do that on a Raspberry Pi 4, whose ports are on a USB 2 hub on the board: there, ports 1 and 2 are the USB 3 ones. We know
    /// that board by its PCIe address, because Docker hides its model.
    /// </summary>
    private static bool InUsb3Port(string dir)
    {
        if (Directory.Exists(Path.Combine(dir, "port", "peer"))) return true;
        var real = Directory.ResolveLinkTarget(dir, returnFinalTarget: true)?.FullName;
        return real is not null && Path.GetFileName(real) is "1-1.1" or "1-1.2"
            && real.Split(Path.DirectorySeparatorChar).Contains("fd500000.pcie")
            && Path.GetDirectoryName(real) is { } hub && Read(hub, "idVendor") == "2109" && Read(hub, "idProduct") == "3431";
    }

    private static string? Read(string dir, string name)
    {
        try
        {
            var path = Path.Combine(dir, name);
            return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public IIqSource Open(RadioDevice device)
    {
        var found = Enumerate().FirstOrDefault(e => e.Device.Key == device.Key);
        if (found.Device is null) throw new RadioTunerException("The radio tuner isn't connected.");
        return new RtlSdrDevice(found.Index, device.Name, loggers.CreateLogger<RtlSdrDevice>());
    }
}

/// <summary>One open stick: <c>rtlsdr_read_async</c> on its own thread, buffers handed to subscribers.</summary>
public sealed unsafe class RtlSdrDevice : IIqSource
{
    private readonly nint _device;
    private readonly ILogger _logger;
    private readonly IqFanout _fanout;
    private readonly CancellationTokenSource _lost = new();
    private readonly Lock _gate = new();
    private GCHandle _self;
    private Thread? _reader;
    private bool _disposed;
    private int _discard;
    private int _ppm;
    private readonly StallWatch _stall = new(TimeProvider.System);
    private readonly Timer _watch;
    private const uint Buffers = 16;
    private const uint BufferLength = 32 * 1024;

    public RtlSdrDevice(uint index, string name, ILogger logger)
    {
        _logger = logger;
        _fanout = new IqFanout(logger);
        Name = name;
        var result = LibRtlSdr.Open(out _device, index);
        if (result < 0 || _device == 0)
            throw new RadioTunerException(result == -6 /* LIBUSB_ERROR_BUSY */ || result == -3 /* LIBUSB_ERROR_ACCESS */
                ? "The radio tuner is in use by another program, or StroopwafelCast may not open it (the plugdev group)."
                : $"The radio tuner couldn't be opened ({result}).");
        TunerType = LibRtlSdr.GetTunerType(_device);
        var count = LibRtlSdr.GetTunerGains(_device, null);
        var gains = new int[Math.Max(0, count)];
        if (count > 0)
            fixed (int* g = gains)
                LibRtlSdr.GetTunerGains(_device, g);
        Gains = gains;
        _self = GCHandle.Alloc(this);
        SetGain(null);
        _watch = new Timer(_ => Watch(), null, 500, 500);
    }

    public string Name { get; }
    public long CenterHz { get; private set; }
    public int SampleRate { get; private set; }
    public int TunerType { get; }
    public IReadOnlyList<int> Gains { get; }
    public CancellationToken Lost => _lost.Token;

    public void Tune(long centerHz, int sampleRate)
    {
        lock (_gate)
        {
            if (_disposed) return;
            if (sampleRate != SampleRate)
            {
                Stop();
                Retry(() => LibRtlSdr.SetSampleRate(_device, (uint)sampleRate), "set the sample rate");
                SampleRate = sampleRate;
            }
            if (centerHz != CenterHz)
            {
                Retry(() => LibRtlSdr.SetCenterFreq(_device, (uint)centerHz), "tune");
                CenterHz = centerHz;
                // The buffers already on their way still hold the old frequency: drop them.
                Interlocked.Exchange(ref _discard, (int)(Buffers * BufferLength));
            }
            if (_reader is null) Start();
        }
    }

    public void SetGain(int? tenthsDb)
    {
        // The first control transfer after a pause can stall (−9); the next one works.
        var manual = tenthsDb is null ? 0 : 1;
        if (LibRtlSdr.SetTunerGainMode(_device, manual) < 0) LibRtlSdr.SetTunerGainMode(_device, manual);
        if (tenthsDb is { } gain)
            LibRtlSdr.SetTunerGain(_device, Gains.Count == 0 ? gain : Gains.MinBy(g => Math.Abs(g - gain)));
    }

    /// <summary>
    /// Corrects the tuner and the sample rate for the crystal's error. librtlsdr retunes itself, but a stalled transfer
    /// (−9) can leave that half done, so the rate and frequency are set again here (−2: it had this correction already).
    /// </summary>
    public void SetFrequencyCorrection(int ppm)
    {
        lock (_gate)
        {
            if (_disposed || ppm == _ppm) return;
            var running = _reader is not null;
            Stop();
            Retry(() => LibRtlSdr.SetFreqCorrection(_device, ppm) is var r && r == -2 ? 0 : r, "correct its frequency");
            _ppm = ppm;
            if (SampleRate != 0) Retry(() => LibRtlSdr.SetSampleRate(_device, (uint)SampleRate), "set the sample rate");
            if (CenterHz != 0)
            {
                Retry(() => LibRtlSdr.SetCenterFreq(_device, (uint)CenterHz), "tune");
                Interlocked.Exchange(ref _discard, (int)(Buffers * BufferLength));
            }
            if (running) Start();
        }
    }

    public IDisposable Subscribe(Action<byte[]> onSamples, string name) => _fanout.Subscribe(onSamples, name);

    /// <summary>Sets and starts the stick again when it reads but sends nothing.</summary>
    private void Watch()
    {
        if (!_gate.TryEnter()) return; // it's being set or closed
        try
        {
            if (_disposed || _reader is null || _lost.IsCancellationRequested) return;
            switch (_stall.Check())
            {
                case StallWatch.Step.Restart:
                    _logger.LogWarning("Radio: {Device} sends nothing; starting it again", Name);
                    Stop();
                    LibRtlSdr.SetSampleRate(_device, (uint)SampleRate); // also resets the part that sends the samples
                    LibRtlSdr.SetCenterFreq(_device, (uint)CenterHz);
                    Interlocked.Exchange(ref _discard, 0); // nothing was in flight
                    Start();
                    break;
                case StallWatch.Step.GiveUp:
                    _logger.LogWarning("Radio: {Device} still sends nothing; giving up on it", Name);
                    _lost.Cancel();
                    break;
            }
        }
        finally
        {
            _gate.Exit();
        }
    }

    private void Start()
    {
        _stall.Started();
        LibRtlSdr.ResetBuffer(_device);
        var reader = new Thread(() =>
        {
            // 16 buffers of 32 KB in flight (~0.13 s at 2 Msps): enough slack, and little to drop after a retune.
            var result = LibRtlSdr.ReadAsync(_device, &OnSamples, GCHandle.ToIntPtr(_self), Buffers, BufferLength);
            if (result < 0 && !_disposed)
            {
                _logger.LogWarning("Radio: {Device} stopped delivering ({Result}); unplugged?", Name, result);
                _lost.Cancel();
            }
        }) { IsBackground = true, Name = "rtlsdr read" };
        _reader = reader;
        reader.Start();
    }

    private void Stop()
    {
        if (_reader is not { } reader) return;
        LibRtlSdr.CancelAsync(_device);
        reader.Join(TimeSpan.FromSeconds(3));
        _reader = null;
    }

    [UnmanagedCallersOnly]
    private static void OnSamples(byte* buffer, uint length, nint context)
    {
        if (GCHandle.FromIntPtr(context).Target is not RtlSdrDevice device) return;
        device._stall.Heard();
        if (Volatile.Read(ref device._discard) > 0 && Interlocked.Add(ref device._discard, -(int)length) + (int)length > 0) return;
        var copy = new byte[length];
        new ReadOnlySpan<byte>(buffer, (int)length).CopyTo(copy);
        device._fanout.Publish(copy);
    }

    /// <summary>
    /// Right after librtlsdr takes the stick from the kernel's DVB driver, a USB control transfer can stall (−9, the
    /// driver's last requests being cancelled): try again a few times before giving up.
    /// </summary>
    private void Retry(Func<int> call, string what)
    {
        var result = 0;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            result = call();
            if (result >= 0) return;
            Thread.Sleep(100 * (attempt + 1));
        }
        throw new RadioTunerException($"The radio tuner couldn't {what} ({result}).");
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _watch.Dispose();
            Stop();
            _fanout.CompleteAll();
            LibRtlSdr.Close(_device);
            if (_self.IsAllocated) _self.Free();
        }
    }
}
