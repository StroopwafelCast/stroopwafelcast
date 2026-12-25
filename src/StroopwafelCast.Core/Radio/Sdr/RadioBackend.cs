using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace StroopwafelCast.Core.Radio.Sdr;

/// <summary>A radio tuner (an RTL-SDR stick) as discovery sees it. <c>Usb3</c>: it is in a USB 3 port, which can weaken the signal.</summary>
public sealed record RadioDevice(string Key, string Name, bool Usb3 = false);

/// <summary>A radio tuner that can't be used, with the reason to show.</summary>
public sealed class RadioTunerException(string message) : Exception(message);

/// <summary>The sticks: real (librtlsdr) or simulated.</summary>
public interface IRadioBackend
{
    bool Simulated { get; }

    /// <summary>Why no stick can be used at all (librtlsdr missing), or null.</summary>
    string? Problem { get; }

    IReadOnlyList<RadioDevice> Discover();

    /// <summary>Opens a stick: it streams I/Q from now on (tune it, subscribe). Throws <see cref="RadioTunerException"/>.</summary>
    IIqSource Open(RadioDevice device);
}

/// <summary>Radio tuners are off (tests: they must never touch a real stick), or not possible here (Windows).</summary>
public sealed class NoRadioBackend : IRadioBackend
{
    public bool Simulated => false;
    public string? Problem { get; } = OperatingSystem.IsLinux()
        ? "Radio tuners are turned off on this server."
        : "Radio sticks don't work with StroopwafelCast on Windows yet.";
    public IReadOnlyList<RadioDevice> Discover() => [];
    public IIqSource Open(RadioDevice device) => throw new RadioTunerException(Problem!);
}

/// <summary>
/// An open stick: one window (centre and sample rate) at a time, unsigned 8-bit I/Q to every subscriber, each on its
/// own thread (a slow one loses buffers, not the others).
/// </summary>
public interface IIqSource : IDisposable
{
    string Name { get; }
    long CenterHz { get; }
    int SampleRate { get; }

    /// <summary>rtl_tcp's header: the tuner type (R820T = 5) and how many gains it has.</summary>
    int TunerType { get; }

    IReadOnlyList<int> Gains { get; }

    void Tune(long centerHz, int sampleRate);

    /// <summary>A gain in tenths of a dB, or null for automatic.</summary>
    void SetGain(int? tenthsDb);

    void SetFrequencyCorrection(int ppm);

    IDisposable Subscribe(Action<byte[]> onSamples, string name);

    /// <summary>How far from the centre FM stations are usable.</summary>
    double FmReach => RadioPool.FmReach;

    /// <summary>Whether its band is wide enough for a DAB+ ensemble.</summary>
    bool CanDab => true;

    /// <summary>What the samples were made stronger by since the last <see cref="Tune"/> (dB), to compare windows.</summary>
    double LevelDb => 0;

    /// <summary>Cancelled when the stick stops delivering (unplugged).</summary>
    CancellationToken Lost { get; }
}

/// <summary>Delivers I/Q buffers to subscribers, each through its own bounded queue and thread.</summary>
public sealed class IqFanout(ILogger logger)
{
    private readonly Lock _gate = new();
    private Subscriber[] _subscribers = [];

    private sealed class Subscriber(Action<byte[]> handler, string name)
    {
        public readonly Channel<byte[]> Queue = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(64)
        {
            SingleReader = true, FullMode = BoundedChannelFullMode.DropWrite,
        });
        public long Dropped;
        public string Name => name;
        public Action<byte[]> Handler => handler;
    }

    public int Count => Volatile.Read(ref _subscribers).Length;

    public IDisposable Subscribe(Action<byte[]> handler, string name)
    {
        var subscriber = new Subscriber(handler, name);
        lock (_gate) _subscribers = [.. _subscribers, subscriber];
        var thread = new Thread(() =>
        {
            var reader = subscriber.Queue.Reader;
            while (reader.WaitToReadAsync().AsTask().GetAwaiter().GetResult())
                while (reader.TryRead(out var buffer))
                {
                    try
                    {
                        subscriber.Handler(buffer);
                    }
                    catch (Exception ex)
                    {
                        logger.LogWarning(ex, "Radio: {Subscriber} failed on a buffer", subscriber.Name);
                    }
                }
        }) { IsBackground = true, Name = "iq " + name };
        thread.Start();
        return new Unsubscribe(() =>
        {
            lock (_gate) _subscribers = [.. _subscribers.Where(s => s != subscriber)];
            subscriber.Queue.Writer.TryComplete();
        });
    }

    /// <summary>Hands a buffer (not reused afterwards) to every subscriber.</summary>
    public void Publish(byte[] buffer)
    {
        foreach (var s in Volatile.Read(ref _subscribers))
            if (!s.Queue.Writer.TryWrite(buffer) && Interlocked.Increment(ref s.Dropped) % 100 == 1)
                logger.LogWarning("Radio: {Subscriber} can't keep up; samples dropped", s.Name);
    }

    public void CompleteAll()
    {
        lock (_gate)
        {
            foreach (var s in _subscribers) s.Queue.Writer.TryComplete();
            _subscribers = [];
        }
    }

    private sealed class Unsubscribe(Action action) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0) action();
        }
    }
}
