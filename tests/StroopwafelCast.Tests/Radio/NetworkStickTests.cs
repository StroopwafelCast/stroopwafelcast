using System.Net;
using System.Net.Sockets;
using StroopwafelCast.Core.Radio;
using StroopwafelCast.Core.Radio.Dab;
using StroopwafelCast.Core.Radio.Sdr;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace StroopwafelCast.Tests.Radio;

public sealed class NetworkStickTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("192.0.2.7", "rtltcp:192.0.2.7:1234")]
    [InlineData(" Attic.test:5000 ", "rtltcp:attic.test:5000")]
    [InlineData("rtl_tcp://192.0.2.7:1234/", "rtltcp:192.0.2.7:1234")]
    [InlineData("[2001:db8::7]:99", "rtltcp:[2001:db8::7]:99")]
    [InlineData("", null)]
    [InlineData("attic.test/path", null)]
    [InlineData("someone@attic.test", null)]
    [InlineData("two words", null)]
    public void An_address_becomes_a_key(string address, string? key)
    {
        Assert.Equal(key, NetworkStick.KeyOf(address));
        if (key is not null) Assert.True(NetworkStick.IsKey(key));
    }

    [Fact]
    public void Each_program_has_its_own_keys()
    {
        var key = NetworkStick.KeyOf("attic.test", NetworkStickKind.SpyServer);
        Assert.Equal("spyserver:attic.test:5555", key);
        Assert.Equal(NetworkStickKind.SpyServer, NetworkStick.KindOf(key));
        Assert.Equal(NetworkStickKind.RtlTcp, NetworkStick.KindOf("rtltcp:attic.test:1234"));
        Assert.Equal("attic.test:5555", NetworkStick.Address(key!));
        foreach (var other in new[] { null, "", "usb:1", "spyserver:", "spyserver:attic.test", "spyserver:ATTIC.test:5555" }) Assert.Null(NetworkStick.KindOf(other));
    }

    private static (TcpListener Listener, RadioDevice Device) Listen()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return (listener, NetworkStick.Device($"rtltcp:127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}"));
    }

    [Fact]
    public async Task After_a_retune_no_old_samples_come_through()
    {
        var (listener, device) = Listen();
        using var _ = listener;
        var commands = new List<byte>();
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync(Ct);
            var stream = client.GetStream();
            await stream.WriteAsync("RTL0\0\0\0\u0005\0\0\0\u001d"u8.ToArray(), Ct);
            var command = new byte[5];
            for (var i = 0; i < 4; i++) // the rate and the frequency, both twice
            {
                await stream.ReadExactlyAsync(command, Ct);
                commands.Add(command[0]);
            }
            var samples = new byte[64 * 1024];
            Array.Fill(samples, (byte)1); // at the old frequency, still in its buffers
            for (var sent = 0; sent < RtlTcpSource.InFlight; sent += samples.Length) await stream.WriteAsync(samples, Ct);
            Array.Fill(samples, (byte)2);
            await stream.WriteAsync(samples, Ct);
            await Task.Delay(500, Ct);
        }, Ct);

        using var source = RtlTcpSource.Open(device, NullLogger.Instance);
        var first = new TaskCompletionSource<byte[]>();
        using var subscription = source.Subscribe(b => first.TrySetResult(b), "test");
        source.Tune(98_000_000, RadioPool.FmRate);

        Assert.All(await first.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct), b => Assert.Equal(2, b));
        Assert.Equal([0x02, 0x02, 0x01, 0x01], commands);
        Assert.Equal(29, source.Gains.Count);
        await server;
        await Task.Delay(300, Ct);
        Assert.True(source.Lost.IsCancellationRequested); // the other side is gone
    }

    /// <summary>A stick can miss the first command after a pause, and rtl_tcp doesn't say so.</summary>
    [Fact]
    public async Task A_command_lost_after_a_pause_still_arrives()
    {
        var (listener, device) = Listen();
        using var _ = listener;
        var applied = new System.Collections.Concurrent.ConcurrentDictionary<byte, int>();
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync(Ct);
            var stream = client.GetStream();
            await stream.WriteAsync("RTL0\0\0\0\u0005\0\0\0\u001d"u8.ToArray(), Ct);
            var command = new byte[5];
            while (true)
            {
                var waited = System.Diagnostics.Stopwatch.StartNew();
                if (await stream.ReadAtLeastAsync(command, 5, throwOnEndOfStream: false, Ct) < 5) return;
                if (waited.ElapsedMilliseconds < 250) applied[command[0]] = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(command.AsSpan(1));
            }
        }, Ct);

        using (var source = RtlTcpSource.Open(device, NullLogger.Instance))
        {
            await Task.Delay(400, Ct);
            source.Tune(98_000_000, RadioPool.FmRate);
            await Task.Delay(400, Ct);
            source.SetGain(null);
            await Task.Delay(400, Ct);
            source.Tune(104_000_000, RadioPool.FmRate);
            await Task.Delay(400, Ct);
        }
        await server;
        Assert.Equal(RadioPool.FmRate, applied[0x02]);
        Assert.Equal(0, applied[0x03]);
        Assert.Equal(104_000_000, applied[0x01]);
    }

    [Fact]
    public async Task Says_what_is_wrong()
    {
        var (listener, device) = Listen();
        var other = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync(Ct);
            await client.GetStream().WriteAsync("HTTP/1.1 400 Bad"u8.ToArray(), Ct);
            await Task.Delay(200, Ct);
        }, Ct);
        Assert.Contains("isn't rtl_tcp", Assert.Throws<RadioTunerException>(() => RtlTcpSource.Open(device, NullLogger.Instance)).Message);
        await other;
        listener.Stop();
        Assert.Contains("Nothing answers", Assert.Throws<RadioTunerException>(() => RtlTcpSource.Open(device, NullLogger.Instance)).Message);
    }

    /// <summary>The whole way: a simulated stick behind our own rtl_tcp server, found and measured over the network.</summary>
    [Fact]
    [Trait("Category", "Media")]
    public async Task Measures_a_stick_on_another_device()
    {
        var loggers = NullLoggerFactory.Instance;
        var simulated = new SimulatedRadioBackend(new SimulatedRadioSetup
        {
            Devices = [new() { Key = "sim:far", Name = "Made-up stick" }],
            Fm = [new() { FrequencyMhz = 88.9, Pi = "1234", Name = "MADE UP" }],
        }, loggers);
        using var stick = simulated.Open(simulated.Discover()[0]);
        await using var server = new RtlTcpServer(stick, NullLogger.Instance);
        using var pool = new RadioPool(new NetworkRadioBackend(new NoRadioBackend(), loggers), TimeProvider.System, loggers);
        using var meter = new AntennaMeter(pool, NullLogger<AntennaMeter>.Instance);
        var key = NetworkStick.KeyOf($"127.0.0.1:{server.Port}")!;

        AntennaReading reading;
        do
        {
            await Task.Delay(300, Ct);
            reading = meter.Read(key, fm: true, dab: false);
            Assert.Null(reading.Problem);
        } while (reading.Bands[0].Signals.Count == 0 && !reading.Bands[0].Missed);

        Assert.Equal("FM 88.9", Assert.Single(reading.Bands[0].Signals).Label);
        Assert.True(pool.IsConnected(key));
        Assert.Empty(pool.Discover()); // it isn't one of this server's sticks
    }
}
