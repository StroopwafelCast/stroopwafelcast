using System.Buffers.Binary;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;

namespace StroopwafelCast.Core.Radio.Sdr;

/// <summary>The programs on other devices that share a radio.</summary>
public enum NetworkStickKind { RtlTcp, SpyServer, SoapySdr }

/// <summary>A radio on another device, reached through a program there. Its key is the program's prefix, <c>host:port</c> (<c>rtltcp:pi.local:1234</c>).</summary>
public static class NetworkStick
{
    private sealed record Program(string Prefix, int Port, string Name);

    private static readonly Dictionary<NetworkStickKind, Program> Programs = new()
    {
        [NetworkStickKind.RtlTcp] = new("rtltcp:", 1234, "RTL-SDR"),
        [NetworkStickKind.SpyServer] = new("spyserver:", 5555, "SpyServer"),
        [NetworkStickKind.SoapySdr] = new("soapysdr:", 55132, "SoapySDR"),
    };

    public static int DefaultPort(NetworkStickKind kind) => Programs[kind].Port;

    /// <summary>The key of an address someone typed ("192.168.1.20", "pi.local:1234", "rtl_tcp://…"), or null when it isn't one.</summary>
    public static string? KeyOf(string? address, NetworkStickKind kind = NetworkStickKind.RtlTcp)
    {
        var text = (address ?? "").Trim();
        if (text.IndexOf("://", StringComparison.Ordinal) is >= 0 and var scheme) text = text[(scheme + 3)..];
        if (text.Length is 0 or > 255 || !Uri.TryCreate("tcp://" + text, UriKind.Absolute, out var uri)) return null;
        if (uri.Host.Length == 0 || uri.UserInfo.Length > 0 || uri.PathAndQuery.Trim('/').Length > 0 || uri.Fragment.Length > 0) return null;
        return $"{Programs[kind].Prefix}{uri.Host}:{(uri.Port > 0 ? uri.Port : Programs[kind].Port)}";
    }

    /// <summary>Which program a key is of; null for a stick in this server.</summary>
    public static NetworkStickKind? KindOf(string? key)
    {
        foreach (var (kind, program) in Programs)
            if (key is not null && key.StartsWith(program.Prefix, StringComparison.Ordinal) && KeyOf(key[program.Prefix.Length..], kind) == key) return kind;
        return null;
    }

    public static bool IsKey(string? key) => KindOf(key) is not null;

    /// <summary>"192.168.1.20:1234"; null for a stick in this server.</summary>
    public static string? Address(string key) => KindOf(key) is { } kind ? key[Programs[kind].Prefix.Length..] : null;

    public static RadioDevice Device(string key) => new(key, $"{Programs[KindOf(key)!.Value].Name} at {Address(key)}");

    /// <summary>Connects to a program there; <paramref name="program"/> is what the message calls it when nothing answers.</summary>
    internal static async Task<TcpClient> ConnectAsync(string address, string program, TimeSpan timeout)
    {
        var uri = new Uri("tcp://" + address);
        var client = new TcpClient { NoDelay = true };
        using var connecting = new CancellationTokenSource(timeout);
        try
        {
            await client.ConnectAsync(uri.IdnHost.Trim('[', ']'), uri.Port, connecting.Token);
            return client;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            client.Dispose();
            throw new RadioTunerException($"Nothing answers at {address}. Check that {program} runs there.");
        }
    }
}

/// <summary>The sticks of this server, and those on other devices.</summary>
public sealed class NetworkRadioBackend(IRadioBackend sticks, ILoggerFactory loggers) : IRadioBackend
{
    public IRadioBackend Sticks => sticks;
    public bool Simulated => sticks.Simulated;
    public string? Problem => sticks.Problem;
    public IReadOnlyList<RadioDevice> Discover() => sticks.Discover();

    public IIqSource Open(RadioDevice device) => NetworkStick.KindOf(device.Key) switch
    {
        NetworkStickKind.RtlTcp => RtlTcpSource.Open(device, loggers.CreateLogger<RtlTcpSource>()),
        NetworkStickKind.SpyServer => SpyServerSource.Open(device, loggers.CreateLogger<SpyServerSource>()),
        NetworkStickKind.SoapySdr => SoapySdrSource.Open(device, loggers.CreateLogger<SoapySdrSource>()),
        _ => sticks.Open(device),
    };
}

/// <summary>
/// A stick through rtl_tcp: a 12-byte header (<c>RTL0</c>, tuner type, gain count), then I/Q as it comes, and 5-byte
/// commands back. The stream doesn't say where a retune took effect, so what can still be on its way at the old
/// frequency is dropped by its size: rtl_tcp's USB buffers (<see cref="InFlight"/>, about a second).
/// </summary>
public sealed class RtlTcpSource : IIqSource
{
    /// <summary>librtlsdr's 15 buffers of 256 KB, which rtl_tcp uses unless told otherwise.</summary>
    public const int InFlight = 15 * 256 * 1024;

    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan HeaderTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Silence = TimeSpan.FromSeconds(5);
    private const int BufferLength = 32 * 1024;

    // What the tuner chips take (tenths of a dB, from librtlsdr); rtl_tcp only sends how many there are.
    private static readonly int[] E4000 = [-10, 15, 40, 65, 90, 115, 140, 165, 190, 215, 240, 290, 340, 420];
    private static readonly int[] R82xx =
        [0, 9, 14, 27, 37, 77, 87, 125, 144, 157, 166, 197, 207, 229, 254, 280, 297, 328, 338, 364, 372, 386, 402, 421, 434, 439, 445, 480, 496];

    private readonly TcpClient _client;
    private readonly NetworkStream _stream;
    private readonly ILogger _logger;
    private readonly IqFanout _fanout;
    private readonly CancellationTokenSource _lost = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _gate = new();
    private int _discard;
    private int _ppm;
    private int? _gain = int.MinValue; // not set yet
    private bool _disposed;

    private RtlTcpSource(TcpClient client, string name, int tunerType, int gains, ILogger logger)
    {
        _client = client;
        _stream = client.GetStream();
        _logger = logger;
        _fanout = new IqFanout(logger);
        Name = name;
        TunerType = tunerType;
        Gains = tunerType switch
        {
            1 => E4000,
            5 or 6 => R82xx,
            _ => [.. Enumerable.Range(0, Math.Clamp(gains, 0, 64)).Select(i => i * 500 / Math.Max(1, gains))], // evenly over 50 dB: only the index is sent
        };
        _ = Task.Run(ReadAsync);
    }

    /// <summary>Connects; throws <see cref="RadioTunerException"/> with what to look at.</summary>
    public static IIqSource Open(RadioDevice device, ILogger logger) => Task.Run(() => ConnectAsync(device, logger)).GetAwaiter().GetResult();

    private static async Task<IIqSource> ConnectAsync(RadioDevice device, ILogger logger)
    {
        var address = NetworkStick.Address(device.Key)!;
        var client = await NetworkStick.ConnectAsync(address, "rtl_tcp", ConnectTimeout);
        try
        {
            var header = new byte[12];
            using (var greeting = new CancellationTokenSource(HeaderTimeout))
            {
                try
                {
                    await client.GetStream().ReadExactlyAsync(header, greeting.Token);
                }
                catch (OperationCanceledException)
                {
                    // rtl_tcp serves one program at a time; the next one waits without an answer.
                    throw new RadioTunerException($"The stick at {address} is in use by another program.");
                }
                catch (IOException)
                {
                    throw new RadioTunerException($"rtl_tcp at {address} closed the connection.");
                }
            }
            if (!header.AsSpan(0, 4).SequenceEqual("RTL0"u8)) throw new RadioTunerException($"What answers at {address} isn't rtl_tcp.");
            return new RtlTcpSource(client, device.Name, (int)BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4)),
                (int)Math.Min(64, BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(8))), logger);
        }
        catch
        {
            client.Dispose();
            throw;
        }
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
            if (centerHz == CenterHz && sampleRate == SampleRate) return;
            // Before the commands: samples can come back before Send returns.
            Interlocked.Exchange(ref _discard, InFlight);
            if (sampleRate != SampleRate) Send(0x02, sampleRate);
            Send(0x01, (int)centerHz);
            (CenterHz, SampleRate) = (centerHz, sampleRate);
        }
    }

    public void SetGain(int? tenthsDb)
    {
        lock (_gate)
        {
            if (_gain == tenthsDb) return;
            _gain = tenthsDb;
            Send(0x03, tenthsDb is null ? 0 : 1);
            if (tenthsDb is not { } gain || Gains.Count == 0) return;
            var nearest = Enumerable.Range(0, Gains.Count).MinBy(i => Math.Abs(Gains[i] - gain));
            Send(0x0D, nearest);
        }
    }

    public void SetFrequencyCorrection(int ppm)
    {
        lock (_gate)
        {
            if (ppm == _ppm) return;
            _ppm = ppm;
            Interlocked.Exchange(ref _discard, InFlight);
            Send(0x05, ppm);
            // The second one does nothing when librtlsdr has the correction already, and a stall leaves it half done.
            if (SampleRate != 0) Send(0x02, SampleRate);
            if (CenterHz != 0) Send(0x01, (int)CenterHz);
        }
    }

    public IDisposable Subscribe(Action<byte[]> onSamples, string name) => _fanout.Subscribe(onSamples, name);

    /// <summary>
    /// Every command goes twice. While a stick streams, its first USB control transfer after a pause (from 0.3 s) can
    /// stall (−9). rtl_tcp neither tries again nor says so, and the stick would stay at the old frequency; the same
    /// command right after it works.
    /// </summary>
    private void Send(byte command, int value)
    {
        Span<byte> message = stackalloc byte[10];
        message[0] = command;
        BinaryPrimitives.WriteInt32BigEndian(message[1..], value);
        message[..5].CopyTo(message[5..]);
        try
        {
            _stream.Write(message);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // The reader notices the same and ends the source.
        }
    }

    private async Task ReadAsync()
    {
        try
        {
            using var silence = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            while (true)
            {
                silence.CancelAfter(Silence);
                var buffer = new byte[BufferLength];
                await _stream.ReadExactlyAsync(buffer, silence.Token);
                if (Volatile.Read(ref _discard) > 0)
                {
                    Interlocked.Add(ref _discard, -buffer.Length);
                    continue;
                }
                _fanout.Publish(buffer);
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
            if (_stop.IsCancellationRequested) return;
            _logger.LogWarning("Radio: {Device} stopped sending", Name);
            _lost.Cancel();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        _stop.Cancel();
        _client.Dispose();
        _fanout.CompleteAll();
    }
}
