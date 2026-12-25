using System.Buffers.Binary;
using System.Net.Sockets;
using StroopwafelCast.Core.Radio.Dsp;
using Microsoft.Extensions.Logging;

namespace StroopwafelCast.Core.Radio.Sdr;

/// <summary>
/// An Airspy or RTL-SDR through SpyServer. Commands are a type, a length and a body; what comes back has a 20-byte
/// header (protocol, type, stream, sequence number, length) before each block. All little endian. The device keeps one
/// sample rate; the server halves it as often as we ask (the decimation).
/// </summary>
public sealed class SpyServerSource : ConvertedIqSource
{
    private const uint Protocol = 2 << 24 | 1700; // 2.0.1700
    private const int HeaderLength = 20, MaxBody = 1 << 20;

    private enum Command { Hello = 0, Set = 2, Ping = 3 }

    private enum Setting { Mode = 0, Streaming = 1, Gain = 2, Format = 100, Frequency = 101, Decimation = 102, DigitalGain = 103 }

    private enum Message { Device = 0, Sync = 1, Pong = 2, U8 = 100, S16 = 101, F32 = 103 }

    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan GreetTimeout = TimeSpan.FromSeconds(8); // it first starts the device
    private static readonly TimeSpan Silence = TimeSpan.FromSeconds(5);

    /// <summary>What it says about its device: 12 numbers.</summary>
    private sealed record Info(int Type, int MaxRate, int MaxBandwidth, int Stages, int LastGain, int Bits, int MinDecimation, int ForcedFormat)
    {
        private const int AirspyOne = 1;

        public static Info Parse(ReadOnlySpan<byte> body) => new(Int(body, 0), Int(body, 2), Int(body, 3), Math.Clamp(Int(body, 4), 0, 16),
            Math.Clamp(Int(body, 6), 0, 255), Int(body, 9), Math.Clamp(Int(body, 10), 0, 16), Int(body, 11));

        public int Rate(int decimation) => MaxRate >> decimation;
        public int Bandwidth(int decimation) => (int)((long)MaxBandwidth >> decimation);

        /// <summary>The lowest rate that still holds what we need, else the highest there is.</summary>
        public int DecimationFor(int sampleRate)
        {
            var needed = sampleRate == RadioPool.DabRate ? DabBandwidth : 2 * (RadioPool.FmReach + 100_000);
            for (var d = Math.Max(Stages, MinDecimation); d > MinDecimation; d--)
                if (Bandwidth(d) >= needed && Rate(d) >= DabBandwidth) return d;
            return MinDecimation;
        }

        /// <summary>1 is 8 bits, 2 is 16. More bits when the device has them, or when the server adds samples up.</summary>
        public int FormatFor(int decimation) => ForcedFormat != 0 ? ForcedFormat : Bits > 8 || decimation > 0 ? 2 : 1;

        /// <summary>In dB: what the server makes up for, so that the signal uses the bits it is sent in.</summary>
        public int DigitalGain(int decimation, int gain) => (int)(3.01 * decimation) + (Type == AirspyOne ? LastGain - gain : 0);
    }

    private readonly TcpClient _client;
    private readonly NetworkStream _stream;
    private readonly Info _info;
    private readonly Lock _sending = new();
    private int _decimation;
    private ulong _ping;
    private bool _streaming;
    private uint? _sequence;
    private long _warnedAt;

    private SpyServerSource(TcpClient client, string name, Info info, ILogger logger) : base(name, info.LastGain, logger)
    {
        _client = client;
        _stream = client.GetStream();
        _info = info;
        _ = Task.Run(ReadAsync);
    }

    protected override int BandwidthFor(int sampleRate) => _info.Bandwidth(_info.DecimationFor(sampleRate));

    /// <summary>Connects; throws <see cref="RadioTunerException"/> with what to look at.</summary>
    public static IIqSource Open(RadioDevice device, ILogger logger) => Task.Run(() => ConnectAsync(device, logger)).GetAwaiter().GetResult();

    private static async Task<IIqSource> ConnectAsync(RadioDevice device, ILogger logger)
    {
        var address = NetworkStick.Address(device.Key)!;
        var client = await NetworkStick.ConnectAsync(address, "SpyServer", ConnectTimeout);
        try
        {
            var stream = client.GetStream();
            using var greeting = new CancellationTokenSource(GreetTimeout);
            Info? info = null;
            bool? control = null;
            try
            {
                var hello = new byte[4 + 15];
                BinaryPrimitives.WriteUInt32LittleEndian(hello, Protocol);
                "StroopwafelCast"u8.CopyTo(hello.AsSpan(4));
                await stream.WriteAsync(Frame(Command.Hello, hello), greeting.Token);
                var header = new byte[HeaderLength];
                while (info is null || control is null)
                {
                    await stream.ReadExactlyAsync(header, greeting.Token);
                    var (type, length) = ((Message)(Int(header, 1) & 0xFFFF), Int(header, 4));
                    if (header[3] != Protocol >> 24 || length is < 0 or > MaxBody) throw new RadioTunerException($"What answers at {address} isn't SpyServer.");
                    var body = new byte[length];
                    await stream.ReadExactlyAsync(body, greeting.Token);
                    if (type == Message.Device && length >= 48) info = Info.Parse(body);
                    if (type == Message.Sync && length >= 4) control = Int(body, 0) != 0;
                }
            }
            catch (OperationCanceledException)
            {
                throw new RadioTunerException($"What answers at {address} isn't SpyServer.");
            }
            catch (IOException)
            {
                // It closes the connection both without a device and with too many programs.
                throw new RadioTunerException($"SpyServer at {address} has no radio, or another program uses it.");
            }
            if (control == false) throw new RadioTunerException($"SpyServer at {address} doesn't let us tune. Another program uses it, or allow_control is off in its settings.");
            if (info.Type == 0 || info.MaxRate <= 0) throw new RadioTunerException($"SpyServer at {address} has no radio.");
            if (info.ForcedFormat is not (0 or 1 or 2 or 4)) throw new RadioTunerException($"SpyServer at {address} sends samples in a format we can't read.");
            var source = new SpyServerSource(client, device.Name, info, logger);
            if (source.BandwidthFor(RadioPool.FmRate) >= FmBandwidth) return source;
            source.Dispose();
            throw new RadioTunerException($"SpyServer at {address} shares too little bandwidth. Remove maximum_bandwidth from its settings.");
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private static int Int(ReadOnlySpan<byte> body, int index) => BinaryPrimitives.ReadInt32LittleEndian(body[(4 * index)..]);

    private static byte[] Frame(Command command, ReadOnlySpan<byte> body)
    {
        var frame = new byte[8 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, (int)command);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(4), body.Length);
        body.CopyTo(frame.AsSpan(8));
        return frame;
    }

    private static byte[] Set(Setting setting, long value)
    {
        var body = new byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(body, (int)setting);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4), (uint)value);
        return Frame(Command.Set, body);
    }

    protected override int Send(long hz, int sampleRate, int gain)
    {
        _decimation = _info.DecimationFor(sampleRate);
        var ping = new byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(ping, Interlocked.Increment(ref _ping)); // the answer comes after what was still under way
        Write([
            .. Set(Setting.Mode, 1), // only I/Q
            .. Set(Setting.Format, _info.FormatFor(_decimation)), .. Set(Setting.Decimation, _decimation), .. Set(Setting.Frequency, hz),
            .. Set(Setting.DigitalGain, _info.DigitalGain(_decimation, gain)), .. Set(Setting.Gain, gain), .. Set(Setting.Streaming, 1),
            .. Frame(Command.Ping, ping),
        ]);
        Volatile.Write(ref _streaming, true);
        return _info.Rate(_decimation);
    }

    protected override void SendGain(int gain) =>
        Write([.. Set(Setting.DigitalGain, _info.DigitalGain(_decimation, gain)), .. Set(Setting.Gain, gain)]);

    private void Write(byte[] commands)
    {
        try
        {
            lock (_sending) _stream.Write(commands);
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
            using var silence = CancellationTokenSource.CreateLinkedTokenSource(Stop.Token);
            var header = new byte[HeaderLength];
            var body = new byte[128 * 1024];
            while (true)
            {
                if (Volatile.Read(ref _streaming)) silence.CancelAfter(Silence);
                await _stream.ReadExactlyAsync(header, silence.Token);
                var (kind, length) = (Int(header, 1), Int(header, 4));
                if (length is < 0 or > MaxBody) throw new IOException("Not a message of SpyServer.");
                if (length > body.Length) body = new byte[length];
                await _stream.ReadExactlyAsync(body.AsMemory(0, length), silence.Token);
                Handle((Message)(kind & 0xFFFF), kind >>> 16, (uint)Int(header, 3), body.AsSpan(0, length));
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
            Gone();
        }
    }

    private void Handle(Message type, int digitalGain, uint sequence, ReadOnlySpan<byte> body)
    {
        if (type is Message.Pong)
        {
            // The device's own buffers come after the answer: 30 ms, measured with an RTL-SDR.
            if (body.Length >= 8 && BinaryPrimitives.ReadUInt64LittleEndian(body) == Interlocked.Read(ref _ping))
                Arrived(_info.Rate(_decimation) * 3L / 100);
            return;
        }
        if (type is not (Message.U8 or Message.S16 or Message.F32)) return;
        if (_sequence is { } last && sequence != last + 1 && Environment.TickCount64 - _warnedAt > 60_000)
        {
            _warnedAt = Environment.TickCount64;
            Logger.LogWarning("Radio: samples of {Device} are missing: the network or the device is too slow", Name);
        }
        _sequence = sequence;
        Receive(body, type switch { Message.U8 => IqFormat.U8, Message.S16 => IqFormat.S16, _ => IqFormat.F32 }, Math.Pow(10, -digitalGain / 20.0));
    }

    protected override void Close() => _client.Dispose();
}
