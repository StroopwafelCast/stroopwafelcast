using System.Net;
using System.Net.Sockets;
using StroopwafelCast.Core.Radio;
using StroopwafelCast.Core.Radio.Fm;
using StroopwafelCast.Core.Radio.Sdr;
using Microsoft.Extensions.Logging.Abstractions;

namespace StroopwafelCast.Tests.Radio;

public sealed class SpyServerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly NullLoggerFactory Loggers = NullLoggerFactory.Instance;

    private static string Key(string address) => NetworkStick.KeyOf(address, NetworkStickKind.SpyServer)!;

    private static IIqSource Open(string address) => SpyServerSource.Open(NetworkStick.Device(Key(address)), NullLogger.Instance);

    private static IIqSource Stick(SimulatedRadioSetup setup)
    {
        var backend = new SimulatedRadioBackend(setup, Loggers);
        return backend.Open(backend.Discover()[0]);
    }

    private static readonly SimulatedRadioSetup Fm = new()
    {
        Devices = [new() { Key = "sim:far", Name = "Made-up radio" }],
        Fm = [new() { FrequencyMhz = 88.9, Pi = "1234", Name = "MADE UP" }],
    };

    private static RadioPool Pool() => new(new NetworkRadioBackend(new NoRadioBackend(), Loggers), TimeProvider.System, Loggers);

    [Fact]
    public async Task Finds_FM_stations()
    {
        using var stick = Stick(Fm);
        using var radio = new MadeUpRadio(stick, -45, 1.7);
        await using var server = new SpyServer(SpyDevice.RtlSdr, radio);
        using var pool = Pool();
        Assert.True(await pool.CheckAsync(Key(server.Address)));
        await using var tuner = await pool.TakeForScanAsync(Key(server.Address), Ct);
        var result = await new RadioScanner(NullLogger<RadioScanner>.Instance).ScanAsync(tuner, fm: true, dab: false, _ => { }, Ct);
        Assert.Null(result.Problem);
        Assert.Equal(["88900000 MADE UP True"], result.Fm.Select(s => $"{s.FrequencyHz} {s.Name} {s.Stereo}" + (s.Name is null ? $" {s.SignalDb} {s.Pi}" : "")));
        Assert.Equal((0u, 1u), (server.Settings[102], server.Settings[100])); // as the stick gives them: nothing to win with more bits
    }

    [Fact]
    public async Task A_narrow_radio_receives_FM_and_no_DAB()
    {
        using var stick = Stick(Fm);
        using var radio = new MadeUpRadio(stick, -20, 6);
        await using var server = new SpyServer(SpyDevice.AirspyHf, radio);
        using var pool = Pool();
        Assert.False(await pool.CheckAsync(Key(server.Address)));
        await using var tuner = await pool.TakeForScanAsync(Key(server.Address), Ct);
        var scan = await new RadioScanner(NullLogger<RadioScanner>.Instance).ScanAsync(tuner, fm: false, dab: true, _ => { }, Ct);
        Assert.Equal((RadioScanner.TooNarrow, 0), (scan.Problem, scan.Dab.Count));
        var reach = tuner.Source.FmReach;
        Assert.InRange(reach, 200_000, 260_000);

        var centre = RadioPool.Centre(88_900_000, [], reach);
        Assert.True(new RadioPool.FmWindow(centre, reach).Fits(88_900_000));
        var receiver = new FmReceiver(88_900_000 - centre, RadioPool.FmRate);
        var pcm = new List<byte>();
        tuner.Source.SetGain(RadioPool.FmGain);
        tuner.Source.Tune(centre, RadioPool.FmRate);
        using var subscription = tuner.Source.Subscribe(iq => receiver.Process(iq, pcm), "test");
        while (receiver.Rds.Name is null || !receiver.Stereo) await Task.Delay(50, Ct);
        Assert.Equal("MADE UP", receiver.Rds.Name);
    }

    [Theory]
    [InlineData(800_000)]
    [InlineData(230_000)]
    [InlineData(150_000)]
    public void The_windows_measure_every_channel(double reach)
    {
        var noise = new byte[200_000];
        new Random(4).NextBytes(noise);
        var measured = RadioScanner.FmWindows(reach).SelectMany(c => RadioScanner.ChannelPowers(noise, c, RadioPool.FmRate, reach)).Select(c => c.Frequency).Distinct().Order();
        Assert.Equal(Enumerable.Range(875, 206).Select(f => f * 100_000L), measured);
    }

    [Theory]
    [InlineData(-70)] // so weak that the gain has to go up
    [InlineData(0)] // clips until it goes down
    public async Task Receives_DAB_from_a_radio_with_other_rates_and_no_automatic_gain(double levelDb)
    {
        const long hz = 220_352_000;
        using var stick = Stick(new SimulatedRadioSetup
        {
            Devices = [new() { Key = "sim:far", Name = "Made-up radio", Ppm = 14 }],
            Dab = [new() { Channel = "11C", Label = "Made up", Snr = 20, Services = [new() { Sid = "8AB1", Label = "Alpha" }, new() { Sid = "8AB2", Label = "Beta" }] }],
        });
        using var radio = new MadeUpRadio(stick, levelDb, 2.5);
        await using var server = new SpyServer(SpyDevice.AirspyMini, radio);
        using var pool = Pool();
        await using var tuner = await pool.TakeForScanAsync(Key(server.Address), Ct);
        Assert.True(tuner.Source.CanDab);
        tuner.Source.SetGain(null);
        await tuner.CaptureAsync(hz, RadioPool.DabRate, 0.3, Ct); // as a scan does: the gain settles meanwhile
        using (var decoder = tuner.Decode("11C", hz))
        {
            while (decoder.Ensemble is not { CorrectionHz: not null } e || e.Services.Count(s => s is { Label.Length: > 0, SoundRight: > 0.9 }) < 2) await Task.Delay(100, Ct);
            Assert.Equal(["Alpha", "Beta"], decoder.Ensemble.Services.Select(s => s.Label).Order());
            tuner.Learn(hz, decoder.Ensemble.CorrectionHz!.Value);
        }
        Assert.Equal((3_000_000, 2u), (SpyDevice.AirspyMini.MaxRate >> (int)server.Settings[102], server.Settings[100])); // 16 bits
        Assert.InRange((int)server.Settings[2], levelDb < 0 ? 16 : 0, levelDb < 0 ? 21 : 6);
        // The radio is 14 ppm off, so the next window is asked for that much off too.
        await tuner.CaptureAsync(174_928_000, RadioPool.DabRate, 0.1, Ct);
        Assert.InRange(((double)server.Settings[101] / 174_928_000 - 1) * 1e6, 11, 17);
    }

    [Fact]
    public async Task After_a_retune_no_old_samples_come_through()
    {
        // Old samples are at the top, new ones at the bottom.
        var (old, now) = (Enumerable.Repeat((byte)200, 48_000).ToArray(), Enumerable.Repeat((byte)50, 48_000).ToArray());
        await using var server = new SpyServer(SpyDevice.RtlSdr)
        {
            OnPing = (stream, ping) =>
            {
                for (var n = 0; n < 40; n++) stream.Write(SpyServer.Message(100, old)); // half a second that waited in the network
                stream.Write(SpyServer.Message(2, ping));
                for (var n = 0; n < 5; n++) stream.Write(SpyServer.Message(100, old)); // the device's own buffers
                for (var n = 0; n < 20; n++) stream.Write(SpyServer.Message(100, now));
            },
        };
        using var source = Open(server.Address);
        var got = new System.Collections.Concurrent.ConcurrentQueue<byte[]>();
        using var subscription = source.Subscribe(got.Enqueue, "test");
        foreach (var hz in new[] { 98_000_000, 104_000_000 })
        {
            source.Tune(hz, RadioPool.FmRate);
            while (got.Sum(b => b.Length) < 200_000) await Task.Delay(20, Ct);
            Assert.All(got.SelectMany(b => b), b => Assert.InRange(b, 0, 140)); // around 128 while the converter's filter fills up
            await Task.Delay(300, Ct);
            got.Clear();
        }
    }

    [Fact]
    public async Task Says_what_is_wrong()
    {
        async Task<string> ProblemOf(Func<NetworkStream, Task> answer)
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var other = Task.Run(async () =>
            {
                using var client = await listener.AcceptTcpClientAsync(Ct);
                await client.GetStream().ReadExactlyAsync(new byte[27], Ct); // the hello
                await answer(client.GetStream());
            }, Ct);
            var problem = Assert.Throws<RadioTunerException>(() => Open($"127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}")).Message;
            await other;
            return problem;
        }

        async Task<string> ProblemWith(SpyDevice device)
        {
            await using var server = new SpyServer(device);
            return Assert.Throws<RadioTunerException>(() => Open(server.Address)).Message;
        }

        Assert.Contains("isn't SpyServer", await ProblemOf(s => s.WriteAsync("HTTP/1.1 400 Bad Request\r\n\r\n"u8.ToArray(), Ct).AsTask()));
        Assert.Contains("isn't SpyServer", await ProblemOf(s => s.WriteAsync("RTL0\0\0\0\u0005\0\0\0\u001d\u007f\u007f\u007f\u007f\u007f\u007f\u007f\u007f"u8.ToArray(), Ct).AsTask()));
        Assert.Contains("another program uses it", await ProblemOf(_ => Task.CompletedTask));
        Assert.Contains("doesn't let us tune", await ProblemWith(SpyDevice.RtlSdr with { Control = false }));
        Assert.Contains("has no radio", await ProblemWith(SpyDevice.RtlSdr with { Type = 0 }));
        Assert.Contains("maximum_bandwidth", await ProblemWith(SpyDevice.RtlSdr with { MaxBandwidth = 15_000 }));
        Assert.Contains("a format", await ProblemWith(SpyDevice.RtlSdr with { ForcedFormat = 3 }));
        var gone = new TcpListener(IPAddress.Loopback, 0);
        gone.Start();
        var port = ((IPEndPoint)gone.LocalEndpoint).Port;
        gone.Stop();
        Assert.Contains("Nothing answers", Assert.Throws<RadioTunerException>(() => Open($"127.0.0.1:{port}")).Message);
    }

    public static TheoryData<string> Endings() => ["closes", "is silent", "sends nonsense", "stops in a message", "says a wrong length"];

    [Theory]
    [MemberData(nameof(Endings))]
    public async Task A_server_that_breaks_ends_the_source(string how)
    {
        await using var server = new SpyServer(SpyDevice.RtlSdr)
        {
            OnPing = (stream, ping) =>
            {
                stream.Write(SpyServer.Message(2, ping));
                stream.Write(SpyServer.Message(999, new byte[5])); // one we don't know, which is no problem
                stream.Write(SpyServer.Message(2, [])); // nor a short one
                for (var n = 0; n < 20; n++) stream.Write(SpyServer.Message(100, new byte[48_001])); // half a sample too many
                switch (how)
                {
                    case "closes": stream.Close(); break;
                    case "sends nonsense":
                        var nonsense = new byte[200_000];
                        new Random(5).NextBytes(nonsense);
                        stream.Write(nonsense);
                        break;
                    case "stops in a message": stream.Write(SpyServer.Message(100, new byte[48_000])[..1000]); break;
                    case "says a wrong length":
                        var message = SpyServer.Message(100, []);
                        message[19] = 0x7F;
                        stream.Write(message);
                        break;
                }
            },
        };
        using var source = Open(server.Address);
        var got = 0;
        using var subscription = source.Subscribe(b => Interlocked.Add(ref got, b.Length), "test");
        source.Tune(98_000_000, RadioPool.FmRate);
        var lost = new TaskCompletionSource();
        await using var _ = source.Lost.Register(lost.SetResult);
        await lost.Task.WaitAsync(TimeSpan.FromSeconds(9), Ct);
        if (how == "closes") return;
        for (var n = 0; n < 200 && Volatile.Read(ref got) < 500_000; n++) await Task.Delay(20, Ct);
        Assert.InRange(got, 500_000, 768_000); // what came before it is not lost
    }
}
