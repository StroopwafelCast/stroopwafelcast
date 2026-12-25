using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using StroopwafelCast.Core.Radio.Dsp;
using Microsoft.Extensions.Logging;

namespace StroopwafelCast.Core.Radio.Sdr;

/// <summary>
/// Any radio that SoapySDR knows, through SoapySDRServer (SoapyRemote). One connection for calls, each with an answer
/// (<see cref="SoapyMessage"/>), and two for a stream of samples: the samples, and a status that we don't use. The
/// server only sends as much as we said that we have room for, and we say that again and again.
/// </summary>
public sealed class SoapySdrSource : ConvertedIqSource
{
    private const byte Rx = 1; // the direction: receiving
    private const int StreamHeader = 24, BlockLength = 32 * 1024, Window = 4 << 20;

    // What a driver still has of the old frequency after it says that it tuned. An RTL-SDR: 31 ms, measured, with the
    // small buffers that we ask for. Others choose their own.
    private const double RtlSettleSeconds = 0.05, SettleSeconds = 0.15;

    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(8); // opening a device takes some
    private static readonly TimeSpan Silence = TimeSpan.FromSeconds(5);

    /// <summary>Without it a server looks for other servers in its network, and finds itself.</summary>
    private const string NoDeeper = "soapy_remote_no_deeper";

    /// <summary>These are no radios: the sound cards of the server, a device for tests, and other servers.</summary>
    private static readonly string[] NoRadios = ["audio", "null", "remote"];

    private readonly SoapyConnection _calls;
    private readonly bool _rtl, _automatic;
    private readonly SoapyRange _gains;
    private readonly List<SoapyRange> _rates;
    private readonly string _format;
    private readonly double _fullScale;
    private OpenedStream? _stream;
    private int _rate;

    /// <summary>A stream of the server, with its two connections.</summary>
    private sealed record OpenedStream(int Id, TcpClient Samples, TcpClient Status) : IDisposable
    {
        /// <summary>We asked the server to end it: that it stops is no problem then.</summary>
        public volatile bool Ending;

        public void Dispose()
        {
            Ending = true;
            Samples.Dispose();
            Status.Dispose();
        }
    }

    private SoapySdrSource(string name, SoapyConnection calls, bool rtl, bool automatic, SoapyRange gains, List<SoapyRange> rates, string format, double fullScale, ILogger logger)
        : base(name, new GainControl((int)((gains.High - gains.Low) / GainStep), rtl ? (int)((RadioPool.FmGain / 10.0 - gains.Low) / GainStep) : null), fixedFm: rtl, logger)
    {
        (_calls, _rtl, _automatic, _gains, _rates) = (calls, rtl, automatic, gains, rates);
        // What we can't read, the server converts.
        (_format, _fullScale) = format is "CU8" or "CS8" or "CS16" or "CF32" && fullScale > 0 ? (format, fullScale) : ("CS16", 32768);
    }

    private const double GainStep = 2; // dB

    protected override bool HasAutomaticGain => _automatic;
    protected override double GainDb(int step) => _gains.Low + step * GainStep;

    /// <summary>Our own rate when the device has it, else the next one up that leaves room for its filters, else its highest.</summary>
    public static int RateFor(int sampleRate, IReadOnlyList<SoapyRange> rates)
    {
        if (rates.Any(r => r.Low <= sampleRate && r.High >= sampleRate)) return sampleRate;
        var wanted = sampleRate * 1.2;
        var enough = rates.Where(r => r.High >= wanted).ToList();
        return (int)(enough.Count > 0 ? enough.Min(r => Math.Max(r.Low, wanted)) : rates.Max(r => r.High));
    }

    protected override int BandwidthFor(int sampleRate) => RateFor(sampleRate, _rates) is var rate && rate == sampleRate ? rate : (int)(rate * 0.8);

    /// <summary>Connects; throws <see cref="RadioTunerException"/> with what to look at.</summary>
    public static IIqSource Open(RadioDevice device, ILogger logger) => Task.Run(() => ConnectAsync(device, logger)).GetAwaiter().GetResult();

    private static async Task<IIqSource> ConnectAsync(RadioDevice device, ILogger logger)
    {
        var address = NetworkStick.Address(device.Key)!;
        var calls = new SoapyConnection(await NetworkStick.ConnectAsync(address, "SoapySDRServer", ConnectTimeout), CallTimeout);
        try
        {
            var found = calls.Call(new SoapyMessage(SoapyCall.Find).Dictionary(new Dictionary<string, string> { [NoDeeper] = "" })).Read();
            var radio = found.Dictionaries().FirstOrDefault(d => !NoRadios.Contains(d.GetValueOrDefault("driver", "")))
                ?? throw new RadioTunerException($"SoapySDRServer at {address} has no radio, or another program uses it.");
            radio[NoDeeper] = "";
            try
            {
                calls.Call(new SoapyMessage(SoapyCall.Make).Dictionary(radio));
            }
            catch (SoapyException ex)
            {
                logger.LogWarning("Radio: {Device} can't open its radio: {Problem}", device.Name, ex.Message);
                throw new RadioTunerException($"SoapySDRServer at {address} can't open its radio. Another program may be using it.");
            }

            SoapyMessage Ask(SoapyCall call) => new SoapyMessage(call).Char(Rx).Int(0);
            var mode = calls.Call(Ask(SoapyCall.HasGainMode));
            var gain = calls.Call(Ask(SoapyCall.GetGainRange));
            var rate = calls.Call(Ask(SoapyCall.GetSampleRateRange));
            var native = calls.Call(Ask(SoapyCall.GetNativeStreamFormat));
            var rates = rate.Read().Ranges().Where(r => r.High is > 0 and < int.MaxValue).ToList();
            if (rates.Count == 0) throw new InvalidDataException("No sample rates.");
            var format = native.Read();
            var source = new SoapySdrSource(device.Name, calls, radio.GetValueOrDefault("driver") == "rtlsdr", mode.Read().Bool(), gain.Read().Range(), rates, format.String(), format.Double(), logger);
            if (source.BandwidthFor(RadioPool.FmRate) >= FmBandwidth) return source;
            throw new RadioTunerException($"The radio of SoapySDRServer at {address} has too little bandwidth.");
        }
        catch (Exception ex) when (ex is not RadioTunerException)
        {
            calls.Dispose();
            if (ex is not (IOException or InvalidDataException or SoapyException or ObjectDisposedException)) throw;
            logger.LogDebug("Radio: no SoapySDRServer at {Address}: {Problem}", address, ex.Message);
            throw new RadioTunerException($"What answers at {address} isn't SoapySDRServer.");
        }
        catch
        {
            calls.Dispose();
            throw;
        }
    }

    protected override int Send(long hz, int sampleRate, int? gain)
    {
        var rate = RateFor(sampleRate, _rates);
        try
        {
            var other = rate != _rate || _stream is null;
            if (other)
            {
                // Not every driver changes its rate while it streams.
                CloseStream();
                _calls.Call(new SoapyMessage(SoapyCall.SetSampleRate).Char(Rx).Int(0).Double(rate));
                _rate = rate;
            }
            _calls.Call(new SoapyMessage(SoapyCall.SetFrequency).Char(Rx).Int(0).Double(hz).Dictionary(new Dictionary<string, string>()));
            if (other)
            {
                ApplyGain(gain);
                OpenStream();
            }
            Arrived((long)((_rtl ? RtlSettleSeconds : SettleSeconds) * rate));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or SoapyException or ObjectDisposedException or RadioTunerException)
        {
            Failed(ex);
        }
        return rate;
    }

    protected override void SendGain(int? gain)
    {
        try
        {
            ApplyGain(gain);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or SoapyException or ObjectDisposedException)
        {
            Failed(ex);
        }
    }

    private void ApplyGain(int? gain)
    {
        if (_automatic) _calls.Call(new SoapyMessage(SoapyCall.SetGainMode).Char(Rx).Int(0).Bool(gain is null));
        if (gain is { } step) _calls.Call(new SoapyMessage(SoapyCall.SetGain).Char(Rx).Int(0).Double(GainDb(step)));
    }

    private void Failed(Exception ex)
    {
        if (Stop.IsCancellationRequested) return;
        Logger.LogWarning("Radio: {Device} refused a setting: {Problem}", Name, ex.Message);
        Gone();
    }

    private void OpenStream()
    {
        // Small buffers for the drivers that let us choose (RTL-SDR): a new frequency arrives sooner. Others ignore it.
        var settings = new Dictionary<string, string>
        {
            ["remote:prot"] = "tcp", ["remote:mtu"] = BlockLength.ToString(CultureInfo.InvariantCulture), ["remote:window"] = Window.ToString(CultureInfo.InvariantCulture),
            ["bufflen"] = "65536",
        };
        TcpClient? samples = null, status = null;
        try
        {
            // It answers twice: the port, and when we are connected to that, the number of the stream.
            var where = _calls.Call(new SoapyMessage(SoapyCall.SetupStream).Char(Rx).String(_format).Sizes(0).Dictionary(settings).String("").String("")).Read().String();
            if (!int.TryParse(where, NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is <= 0 or > 65535) throw new InvalidDataException("No port for the stream.");
            samples = _calls.ConnectTo(port);
            status = _calls.ConnectTo(port);
            var stream = new OpenedStream(_calls.Answer().Read().Int(), samples, status);
            _stream = stream;
            _ = Task.Run(() => ReadAsync(stream));
            if (_calls.Call(new SoapyMessage(SoapyCall.ActivateStream).Int(stream.Id).Int(0).Long(0).Int(0)).Read().Int() is var code and not 0) throw new InvalidDataException($"The stream doesn't start ({code}).");
        }
        catch when (_stream is null)
        {
            samples?.Dispose();
            status?.Dispose();
            throw;
        }
    }

    private void CloseStream()
    {
        if (_stream is not { } stream) return;
        _stream = null;
        stream.Ending = true;
        try
        {
            // We keep reading until the server closed its side: it may be waiting to send.
            _calls.Call(new SoapyMessage(SoapyCall.CloseStream).Int(stream.Id));
        }
        finally
        {
            stream.Dispose();
        }
    }

    private async Task ReadAsync(OpenedStream from)
    {
        var format = _format switch { "CU8" => IqFormat.U8, "CS8" => IqFormat.S8, "CS16" => IqFormat.S16, _ => IqFormat.F32 };
        // Our converter takes the whole range of a format as 1; the device may use less of it.
        var scale = format switch { IqFormat.U8 or IqFormat.S8 => 128, IqFormat.S16 => 32768, _ => 1.0 } / _fullScale;
        try
        {
            var stream = from.Samples.GetStream();
            using var silence = CancellationTokenSource.CreateLinkedTokenSource(Stop.Token);
            var header = new byte[StreamHeader];
            var body = new byte[BlockLength];
            const uint room = Window / BlockLength;
            uint next = 0, said = 0;
            await stream.WriteAsync(Room(next, room), silence.Token);
            while (true)
            {
                silence.CancelAfter(Silence);
                await stream.ReadExactlyAsync(header, silence.Token);
                var length = BinaryPrimitives.ReadInt32BigEndian(header) - StreamHeader;
                if (length < 0 || length > body.Length) throw new InvalidDataException("Not a block of samples.");
                await stream.ReadExactlyAsync(body.AsMemory(0, length), silence.Token);
                next = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4)) + 1;
                if (next - said >= room / 8)
                {
                    await stream.WriteAsync(Room(next, room), silence.Token);
                    said = next;
                }
                var elements = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(8));
                if (elements < 0)
                {
                    // −4: the device had more samples than the server could take. The stream goes on.
                    Missing();
                    continue;
                }
                if (ReferenceEquals(_stream, from)) Receive(body.AsSpan(0, Math.Min(length, elements * IqConverter.BytesOf(format))), format, scale);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or OperationCanceledException or ObjectDisposedException)
        {
            if (!from.Ending) Gone();
        }
    }

    /// <summary>Tells the server which block we wait for, and how many may be under way.</summary>
    private static byte[] Room(uint next, uint blocks)
    {
        var message = new byte[StreamHeader];
        BinaryPrimitives.WriteInt32BigEndian(message, StreamHeader);
        BinaryPrimitives.WriteUInt32BigEndian(message.AsSpan(4), next);
        BinaryPrimitives.WriteUInt32BigEndian(message.AsSpan(8), blocks);
        return message;
    }

    protected override void Close()
    {
        try
        {
            // In the right order, or the server fills its log with errors.
            _calls.Hurry();
            CloseStream();
            _calls.Call(new SoapyMessage(SoapyCall.HangUp));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or SoapyException or ObjectDisposedException)
        {
            // It is gone, or busy: closing the connection ends it too.
        }
        _stream?.Dispose();
        _calls.Dispose();
    }
}

/// <summary>The connection to a SoapyRemote server for calls: one at a time, each with an answer.</summary>
internal sealed class SoapyConnection : IDisposable
{
    private readonly TcpClient _client;
    private readonly NetworkStream _stream;

    public SoapyConnection(TcpClient client, TimeSpan timeout)
    {
        _client = client;
        _stream = client.GetStream();
        _stream.ReadTimeout = _stream.WriteTimeout = (int)timeout.TotalMilliseconds;
    }

    /// <summary>An answer; <see cref="Read"/> starts at its first value.</summary>
    internal readonly struct Reply(byte[] header, byte[] body)
    {
        public SoapyMessage.Reader Read() => new(header, body);
    }

    /// <summary>Asks and waits; throws <see cref="SoapyException"/> when the server says that it failed.</summary>
    public Reply Call(SoapyMessage message)
    {
        _stream.Write(message.ToArray());
        return Answer();
    }

    public Reply Answer()
    {
        var header = new byte[SoapyMessage.HeaderLength];
        _stream.ReadExactly(header);
        var body = new byte[SoapyMessage.LengthAfter(header)];
        _stream.ReadExactly(body);
        var reply = new Reply(header, body);
        reply.Read(); // throws the server's error
        return reply;
    }

    public TcpClient ConnectTo(int port)
    {
        var client = new TcpClient { NoDelay = true }; // of both families: the address can be an IPv4 one in IPv6
        try
        {
            using var timeout = new CancellationTokenSource(_stream.ReadTimeout);
            client.ConnectAsync(new IPEndPoint(((IPEndPoint)_client.Client.RemoteEndPoint!).Address, port), timeout.Token).AsTask().GetAwaiter().GetResult();
            return client;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            client.Dispose();
            throw new IOException($"No connection to port {port} for the samples.", ex);
        }
    }

    /// <summary>From now on it waits a second for an answer, no longer.</summary>
    public void Hurry() => _stream.ReadTimeout = _stream.WriteTimeout = 1000;

    public void Dispose() => _client.Dispose();
}
