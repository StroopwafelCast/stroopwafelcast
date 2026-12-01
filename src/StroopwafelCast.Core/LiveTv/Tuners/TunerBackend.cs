using System.Globalization;
using System.Text.Json.Serialization;

namespace StroopwafelCast.Core.LiveTv.Tuners;

/// <summary>How a multiplex is broadcast. Antenna: DVB-T and DVB-T2; cable: DVB-C (not scanned yet).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DeliverySystem>))]
public enum DeliverySystem
{
    DvbT,
    DvbT2,
    DvbC,
}

/// <summary>One physical TV tuner device (a USB stick can hold several tuners).</summary>
/// <param name="Key">Stable across replugging: <c>usb:{vendor}:{product}:{serial}</c>, else the device path.</param>
/// <param name="Error">Why StroopwafelCast can't use it (no permission), or null.</param>
public sealed record TunerDevice(string Key, string Name, IReadOnlyList<TunerSlotInfo> Tuners, IReadOnlyList<DeliverySystem> Systems, string? Error);

/// <param name="Path">The adapter directory (/dev/dvb/adapter0) or, for the simulator, its name.</param>
public sealed record TunerSlotInfo(int Index, string Path, string Chip);

/// <summary>Where to tune: system, centre frequency, channel bandwidth and (DVB-T2) the PLP, null = automatic.</summary>
public sealed record TuneRequest(DeliverySystem System, long FrequencyHz, int BandwidthHz = 8_000_000, int? PlpId = null)
{
    public string Label => FrequencyMhz(FrequencyHz) + " MHz";

    public static string FrequencyMhz(long hz) => (hz / 1_000_000d).ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>Identifies a multiplex for sharing a tuner: two requests for the same one are equal.</summary>
    public string Key => $"{System}:{FrequencyHz}:{PlpId}";
}

[Flags]
public enum FrontendStatus
{
    None = 0,
    Signal = 0x01,
    Carrier = 0x02,
    Viterbi = 0x04,
    Sync = 0x08,
    Lock = 0x10,
}

/// <summary>Signal strength (dBm, or a 0–100 percentage when the driver only gives a relative value) and quality (C/N, dB).</summary>
public sealed record SignalReading(double? StrengthDbm, double? StrengthPercent, double? CnrDb, long? ErrorBlocks)
{
    public static readonly SignalReading None = new(null, null, null, null);
}

public sealed record TuneResult(bool Locked, FrontendStatus Status, TimeSpan Elapsed, SignalReading Signal);

/// <summary>How long a tune may take: give up early when there's not even a signal, else wait for lock until the end.</summary>
public sealed record TuneTimeouts(TimeSpan NoSignal, TimeSpan Lock)
{
    public static TuneTimeouts For(DeliverySystem system) => system == DeliverySystem.DvbT2
        ? new TuneTimeouts(TimeSpan.FromMilliseconds(1500), TimeSpan.FromMilliseconds(3000))
        : new TuneTimeouts(TimeSpan.FromMilliseconds(1000), TimeSpan.FromMilliseconds(2000));
}

/// <summary>Talks to tuners: the Linux DVB API on a real machine, a simulator in tests, e2e and dev.</summary>
public interface ITunerBackend
{
    bool Simulated { get; }

    IReadOnlyList<TunerDevice> Discover();

    /// <summary>Takes one tuner for this process (read-write). Throws <see cref="TunerException"/>.</summary>
    ITuner Open(TunerDevice device, int tunerIndex);
}

/// <summary>Tuners turned off (<c>Tuners:Enabled=false</c>, tests): there are none.</summary>
public sealed class NoTunerBackend : ITunerBackend
{
    public bool Simulated => false;

    public IReadOnlyList<TunerDevice> Discover() => [];

    public ITuner Open(TunerDevice device, int tunerIndex) => throw new TunerException("TV tuners are turned off.");
}

public interface ITuner : IDisposable
{
    Task<TuneResult> TuneAsync(TuneRequest request, TuneTimeouts timeouts, CancellationToken ct);

    FrontendStatus ReadStatus();

    SignalReading ReadSignal();

    /// <summary>Starts delivering the transport stream packets of these PIDs (more can be added while reading).</summary>
    ITsReader OpenReader(IReadOnlyCollection<int> pids);
}

/// <summary>Transport stream bytes from a tuned multiplex. Only one thread reads; PIDs can change from any thread.</summary>
public interface ITsReader : IDisposable
{
    void AddPid(int pid);

    void RemovePid(int pid);

    /// <summary>Reads what's there (whole 188-byte packets are not guaranteed), 0 after <paramref name="timeoutMs"/> without data.
    /// Throws <see cref="TunerGoneException"/> when the device was unplugged.</summary>
    int Read(Span<byte> buffer, int timeoutMs);

    /// <summary>How often the kernel buffer overflowed (the reader was too slow and data was lost).</summary>
    long Overflows { get; }
}

public class TunerException(string message, int errno = 0) : Exception(message)
{
    public int Errno { get; } = errno;
}

/// <summary>The device went away (unplugged).</summary>
public sealed class TunerGoneException(string message) : TunerException(message, Native.LinuxDvb.ENODEV);
