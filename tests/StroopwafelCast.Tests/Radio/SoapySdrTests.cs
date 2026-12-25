using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using StroopwafelCast.Core.Radio;
using StroopwafelCast.Core.Radio.Fm;
using StroopwafelCast.Core.Radio.Sdr;
using Microsoft.Extensions.Logging.Abstractions;

namespace StroopwafelCast.Tests.Radio;

public sealed class SoapySdrTests
{
    private const long DabHz = 220_352_000;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly NullLoggerFactory Loggers = NullLoggerFactory.Instance;

    private static string Key(string address) => NetworkStick.KeyOf(address, NetworkStickKind.SoapySdr)!;

    private static IIqSource Open(string address) => SoapySdrSource.Open(NetworkStick.Device(Key(address)), NullLogger.Instance);

    private static IIqSource Stick()
    {
        var backend = new SimulatedRadioBackend(new SimulatedRadioSetup
        {
            Devices = [new() { Key = "sim:far", Name = "Made-up radio" }],
            Fm = [new() { FrequencyMhz = 88.9, Pi = "1234", Name = "MADE UP" }],
            Dab = [new() { Channel = "11C", Label = "Made up", Snr = 20, Services = [new() { Sid = "8AB1", Label = "Alpha" }, new() { Sid = "8AB2", Label = "Beta" }] }],
        }, Loggers);
        return backend.Open(backend.Discover()[0]);
    }

    [Theory]
    [InlineData("rtlsdr", 2_048_000, "CS8")] // has our rates, and an automatic gain
    [InlineData("hackrf", 2_048_000, "CS8")] // one of our rates, and no automatic gain
    [InlineData("airspy", 2_500_000, "CS16")] // neither, and samples that the server has to convert
    public async Task Receives_DAB_and_then_FM(string driver, int dabRate, string format)
    {
        var device = driver switch { "rtlsdr" => SoapyDevice.RtlSdr, "hackrf" => SoapyDevice.HackRf, _ => SoapyDevice.Airspy };
        using var stick = Stick();
        using var radio = new MadeUpRadio(stick, -40, 1);
        await using var server = new SoapyServer(device, radio);
        using var pool = new RadioPool(new NetworkRadioBackend(new NoRadioBackend(), Loggers), TimeProvider.System, Loggers);
        Assert.True(await pool.CheckAsync(Key(server.Address)));
        await using var tuner = await pool.TakeForScanAsync(Key(server.Address), Ct);
        tuner.Source.SetGain(null);
        await tuner.CaptureAsync(DabHz, RadioPool.DabRate, 0.3, Ct); // as a scan does: the gain settles meanwhile
        using (var decoder = tuner.Decode("11C", DabHz))
        {
            while (decoder.Ensemble is not { } e || e.Services.Count(s => s is { Label.Length: > 0, SoundRight: > 0.9 }) < 2) await Task.Delay(100, Ct);
            Assert.Equal(["Alpha", "Beta"], decoder.Ensemble.Services.Select(s => s.Label).Order());
        }
        Assert.Equal((dabRate, format), (server.Rate, server.Format));
        Assert.Equal(device.AutomaticGain ? true : null, server.Automatic);
        if (!device.AutomaticGain) Assert.InRange(server.Gain, 20, 40); // where the level is right

        var centre = RadioPool.Centre(88_900_000, [], tuner.Source.FmReach);
        var receiver = new FmReceiver(88_900_000 - centre, RadioPool.FmRate);
        var pcm = new List<byte>();
        tuner.Source.SetGain(RadioPool.FmGain);
        tuner.Source.Tune(centre, RadioPool.FmRate);
        using var subscription = tuner.Source.Subscribe(iq => receiver.Process(iq, pcm), "test");
        while (receiver.Rds.Name is null || !receiver.Stereo) await Task.Delay(50, Ct);
        Assert.Equal("MADE UP", receiver.Rds.Name);
        Assert.Equal(device.AutomaticGain ? false : null, server.Automatic);
        if (driver == "rtlsdr") Assert.Equal(28, server.Gain); // about 30 dB, in steps of 2
        Assert.Equal(driver == "airspy" ? 0 : 1, server.Calls.Count(c => c == SoapyCall.CloseStream)); // another rate is another stream
        Assert.False(tuner.Source.Lost.IsCancellationRequested);
    }

    [Theory]
    [InlineData(1_920_000, 1_920_000, 225_001, 300_000, 900_001, 3_200_000)] // an RTL-SDR
    [InlineData(1_920_000, 2_304_000, 2_000_000, 20_000_000)] // a HackRF
    [InlineData(2_048_000, 2_500_000, 2_500_000, 2_500_000, 10_000_000, 10_000_000)] // an Airspy R2
    [InlineData(1_920_000, 3_000_000, 6_000_000, 6_000_000, 3_000_000, 3_000_000)] // an Airspy Mini
    [InlineData(2_048_000, 912_000, 192_000, 912_000)] // an Airspy HF+
    public void Picks_a_rate_that_the_device_has(int wanted, int expected, params int[] ranges) =>
        Assert.Equal(expected, SoapySdrSource.RateFor(wanted, [.. ranges.Chunk(2).Select(r => new SoapyRange(r[0], r[1]))]));

    [Fact]
    public async Task After_a_retune_no_old_samples_come_through()
    {
        var value = (sbyte)90; // at the first frequency
        await using var server = new SoapyServer(SoapyDevice.RtlSdr)
        {
            OnStream = stream =>
            {
                var samples = new byte[8192];
                Array.Fill(samples, (byte)value);
                value = (sbyte)-value;
                for (var n = 0u; n < 100; n++) stream.Write(SoapyServer.Block(n, samples.Length / 2, samples));
            },
        };
        using var source = Open(server.Address);
        var got = new ConcurrentQueue<byte[]>();
        using var subscription = source.Subscribe(got.Enqueue, "test");
        foreach (var hz in new[] { 98_000_000, 104_000_000 })
        {
            got.Clear();
            source.Tune(hz, RadioPool.FmRate);
            await Task.Delay(300, Ct);
            Assert.True(got.Sum(b => b.Length) > 400_000);
            Assert.All(got.SelectMany(b => b), b => Assert.True(b > 128 == hz < 100_000_000));
        }
    }

    [Fact]
    public async Task Says_what_is_wrong()
    {
        async Task<string> ProblemOf(byte[] answer)
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var other = Task.Run(async () =>
            {
                using var client = await listener.AcceptTcpClientAsync(Ct);
                await client.GetStream().WriteAsync(answer, Ct);
                await client.GetStream().ReadAtLeastAsync(new byte[16], 16, false, Ct);
            }, Ct);
            var problem = Assert.Throws<RadioTunerException>(() => Open($"127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}")).Message;
            await other;
            return problem;
        }

        async Task<string> ProblemWith(SoapyServer made)
        {
            await using var server = made;
            return Assert.Throws<RadioTunerException>(() => Open(server.Address)).Message;
        }

        Assert.Contains("isn't SoapySDRServer", await ProblemOf("HTTP/1.1 400 Bad Request\r\n\r\n"u8.ToArray()));
        Assert.Contains("isn't SoapySDRServer", await ProblemOf(new SoapyMessage().Int(3).ToArray())); // an answer to something else
        Assert.Contains("isn't SoapySDRServer", await ProblemOf([]));
        Assert.Contains("has no radio", await ProblemWith(new SoapyServer(null))); // a sound card is none
        Assert.Contains("can't open its radio", await ProblemWith(new SoapyServer(SoapyDevice.RtlSdr) { Fails = (SoapyCall.Make, "usb_claim_interface error -6") }));
        Assert.Contains("too little bandwidth", await ProblemWith(new SoapyServer(SoapyDevice.HackRf with { Rates = [new(8_000, 250_000)] })));
        Assert.Contains("isn't SoapySDRServer", await ProblemWith(new SoapyServer(SoapyDevice.HackRf with { Rates = [] })));
        var gone = new TcpListener(IPAddress.Loopback, 0);
        gone.Start();
        var port = ((IPEndPoint)gone.LocalEndpoint).Port;
        gone.Stop();
        Assert.Contains("Nothing answers", Assert.Throws<RadioTunerException>(() => Open($"127.0.0.1:{port}")).Message);
    }

    [Theory]
    [InlineData("closes")]
    [InlineData("is silent")]
    [InlineData("sends nonsense")]
    [InlineData("stops in a block")]
    public async Task A_stream_that_breaks_ends_the_source(string how)
    {
        await using var server = new SoapyServer(SoapyDevice.RtlSdr)
        {
            OnStream = stream =>
            {
                for (var n = 0u; n < 30; n++) stream.Write(SoapyServer.Block(n, 4096, new byte[8192]));
                stream.Write(SoapyServer.Block(30, -4, [])); // samples got lost at the server, which is no end
                stream.Write(SoapyServer.Block(31, 1_000_000, new byte[8192])); // says that it has more than it has
                switch (how)
                {
                    case "closes": stream.Close(); break;
                    case "sends nonsense": stream.Write("this is not a block of samples at all"u8); break;
                    case "stops in a block": stream.Write(SoapyServer.Block(32, 4096, new byte[8192])[..100]); break;
                }
            },
        };
        using var source = Open(server.Address);
        var lost = new TaskCompletionSource();
        await using var _ = source.Lost.Register(lost.SetResult);
        source.Tune(98_000_000, RadioPool.FmRate);
        await lost.Task.WaitAsync(TimeSpan.FromSeconds(9), Ct);
    }

    [Theory]
    [InlineData(SoapyCall.SetFrequency)]
    [InlineData(SoapyCall.SetupStream)]
    [InlineData(SoapyCall.ActivateStream)]
    [InlineData(SoapyCall.SetGain)]
    public async Task A_setting_that_fails_ends_the_source(SoapyCall call)
    {
        await using var server = new SoapyServer(SoapyDevice.RtlSdr) { Fails = (call, "device lost"), OnStream = _ => { } };
        using var source = Open(server.Address);
        source.SetGain(RadioPool.FmGain);
        source.Tune(98_000_000, RadioPool.FmRate);
        Assert.True(source.Lost.IsCancellationRequested);
    }
}
