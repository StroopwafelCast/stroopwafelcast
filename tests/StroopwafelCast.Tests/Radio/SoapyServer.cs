using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using StroopwafelCast.Core.Radio.Dsp;
using StroopwafelCast.Core.Radio.Sdr;

namespace StroopwafelCast.Tests.Radio;

/// <summary>What a made-up SoapySDRServer says about its device.</summary>
internal sealed record SoapyDevice(string Driver, bool AutomaticGain, SoapyRange Gains, SoapyRange[] Rates, string Format, double FullScale)
{
    public static readonly SoapyDevice RtlSdr = new("rtlsdr", true, new(0, 49.6), [new(225_001, 300_000), new(900_001, 3_200_000)], "CS8", 128);
    public static readonly SoapyDevice HackRf = new("hackrf", false, new(0, 116), [new(2_000_000, 20_000_000)], "CS8", 128);
    public static readonly SoapyDevice Airspy = new("airspy", false, new(0, 45), [new(2_500_000, 2_500_000), new(10_000_000, 10_000_000)], "CS12", 2048);
}

/// <summary>A minimal SoapySDRServer on 127.0.0.1 for one client, with a made-up device.</summary>
internal sealed class SoapyServer : IAsyncDisposable
{
    private readonly SoapyDevice? _device;
    private readonly MadeUpRadio? _radio;
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private double _hz, _rate;
    private int _streams;

    /// <summary>Without a device it finds only the sound card of its computer.</summary>
    public SoapyServer(SoapyDevice? device, MadeUpRadio? radio = null)
    {
        (_device, _radio) = (device, radio);
        _listener.Start(1);
        _ = AcceptAsync();
    }

    public string Address => $"127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";

    /// <summary>The calls it got, and the last values of the settings.</summary>
    public ConcurrentQueue<SoapyCall> Calls { get; } = [];

    public double Hz => _hz;
    public double Rate => _rate;
    public double Gain { get; private set; } = double.NaN;
    public bool? Automatic { get; private set; }
    public string? Format { get; private set; }

    /// <summary>A call that fails, and with what.</summary>
    public (SoapyCall Call, string Problem)? Fails { get; init; }

    /// <summary>What it sends on a stream in place of samples.</summary>
    public Action<NetworkStream>? OnStream { get; init; }

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            OpenedStream? stream = null;
            try
            {
                using var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                client.NoDelay = true;
                var calls = client.GetStream();
                var header = new byte[SoapyMessage.HeaderLength];
                while (true)
                {
                    await calls.ReadExactlyAsync(header, _stop.Token);
                    var body = new byte[SoapyMessage.LengthAfter(header)];
                    await calls.ReadExactlyAsync(body, _stop.Token);
                    var answer = Answer(header, body, calls, ref stream).ToArray();
                    await calls.WriteAsync(answer, _stop.Token);
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or OperationCanceledException or SocketException or ObjectDisposedException)
            {
                if (_stop.IsCancellationRequested) return; // else the client went away, or it speaks something else
            }
            finally
            {
                _radio?.Stop();
                stream?.Dispose();
            }
        }
    }

    private SoapyMessage Answer(byte[] header, byte[] body, NetworkStream calls, ref OpenedStream? stream)
    {
        var ask = new SoapyMessage.Reader(header, body);
        var call = ask.Call();
        Calls.Enqueue(call);
        if (Fails is { } fails && fails.Call == call) return new SoapyMessage().Exception(fails.Problem);
        switch (call)
        {
            case SoapyCall.Find:
                Assert.Contains("soapy_remote_no_deeper", ask.Dictionary().Keys);
                var card = new Dictionary<string, string> { ["driver"] = "audio", ["label"] = "Made-up sound card" };
                return new SoapyMessage().Dictionaries(_device is null ? [card] : [card, new Dictionary<string, string> { ["driver"] = _device.Driver, ["serial"] = "1" }]);
            case SoapyCall.Make:
                Assert.Equal(_device!.Driver, ask.Dictionary()["driver"]);
                return new SoapyMessage().Void();
            case SoapyCall.CloseStream:
                Assert.Equal(_streams, ask.Int());
                _radio?.Stop();
                stream!.Dispose();
                stream = null;
                return new SoapyMessage().Void();
            case SoapyCall.ActivateStream:
                Assert.Equal((_streams, 0, 0L, 0), (ask.Int(), ask.Int(), ask.Long(), ask.Int()));
                stream!.Active = true;
                Start(stream);
                return new SoapyMessage().Int(0);
            case SoapyCall.HangUp:
                return new SoapyMessage().Void();
        }
        Assert.Equal(1, ask.Char()); // receiving
        if (call == SoapyCall.SetupStream)
        {
            Format = ask.String();
            Assert.Equal([0], ask.Sizes());
            var settings = ask.Dictionary();
            Assert.Equal("tcp", settings["remote:prot"]);
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port.ToString();
            calls.Write(new SoapyMessage().String(port).ToArray());
            stream = new OpenedStream(listener.AcceptTcpClient(), listener.AcceptTcpClient(), int.Parse(settings["remote:mtu"]) - 48 - 24, IqConverter.BytesOf(FormatOf(Format)));
            listener.Stop();
            return new SoapyMessage().Int(++_streams).String(port);
        }
        Assert.Equal(0, ask.Int()); // the channel
        switch (call)
        {
            case SoapyCall.HasGainMode: return new SoapyMessage().Bool(_device!.AutomaticGain);
            case SoapyCall.GetGainRange: return new SoapyMessage().Range(_device!.Gains);
            case SoapyCall.GetSampleRateRange: return new SoapyMessage().Ranges(_device!.Rates);
            case SoapyCall.GetNativeStreamFormat: return new SoapyMessage().String(_device!.Format).Double(_device.FullScale);
            case SoapyCall.SetSampleRate:
                Assert.Null(stream);
                _rate = ask.Double();
                return new SoapyMessage().Void();
            case SoapyCall.SetGainMode:
                Automatic = ask.Bool();
                if (Automatic == true && _radio is not null) _radio.Gain = 30;
                return new SoapyMessage().Void();
            case SoapyCall.SetGain:
                Gain = ask.Double();
                if (_radio is not null) _radio.Gain = (int)Gain;
                return new SoapyMessage().Void();
            case SoapyCall.SetFrequency:
                _hz = ask.Double();
                Assert.Empty(ask.Dictionary());
                if (stream is { Active: true }) Start(stream);
                return new SoapyMessage().Void();
            default:
                return new SoapyMessage().Exception($"{call} is not for this test");
        }
    }

    private void Start(OpenedStream stream)
    {
        if (OnStream is not null) OnStream(stream.Samples);
        else _radio?.Start((long)_hz, (int)_rate, FormatOf(Format), stream.Send);
    }

    private static IqFormat FormatOf(string? format) => format switch { "CU8" => IqFormat.U8, "CS8" => IqFormat.S8, "CS16" => IqFormat.S16, _ => IqFormat.F32 };

    /// <summary>A block of a stream: 24 bytes in front (length, number, samples or an error, flags, time).</summary>
    public static byte[] Block(uint number, int elements, ReadOnlySpan<byte> samples)
    {
        var block = new byte[24 + samples.Length];
        BinaryPrimitives.WriteInt32BigEndian(block, block.Length);
        BinaryPrimitives.WriteUInt32BigEndian(block.AsSpan(4), number);
        BinaryPrimitives.WriteInt32BigEndian(block.AsSpan(8), elements);
        samples.CopyTo(block.AsSpan(24));
        return block;
    }

    private sealed class OpenedStream : IDisposable
    {
        private readonly TcpClient _samples, _status;
        private readonly int _most, _sampleBytes;
        private readonly Lock _gate = new();
        private uint _number, _acknowledged, _room;

        public OpenedStream(TcpClient samples, TcpClient status, int most, int sampleBytes)
        {
            (_samples, _status, _most, _sampleBytes) = (samples, status, most / 8 * 8, sampleBytes);
            Samples = samples.GetStream();
            _ = Task.Run(async () =>
            {
                var header = new byte[24];
                try
                {
                    while (true)
                    {
                        await Samples.ReadExactlyAsync(header);
                        lock (_gate) (_acknowledged, _room) = (BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4)), BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(8)));
                    }
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException)
                {
                    // closed
                }
            });
        }

        public NetworkStream Samples { get; }
        public bool Active { get; set; }

        /// <summary>Only as much as the client has room for, as the real one: a client that never says so gets nothing.</summary>
        public void Send(byte[] samples)
        {
            for (var at = 0; at < samples.Length; at += _most)
            {
                for (var waited = 0; ; waited++)
                {
                    lock (_gate)
                        if (_room > 0 && _number - _acknowledged < _room) break;
                    if (waited == 200) return;
                    Thread.Sleep(5);
                }
                var part = samples.AsSpan(at, Math.Min(_most, samples.Length - at));
                try
                {
                    Samples.Write(Block(_number++, part.Length / _sampleBytes, part));
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException)
                {
                    return;
                }
            }
        }

        public void Dispose()
        {
            _samples.Dispose();
            _status.Dispose();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        _radio?.Stop();
    }
}
