using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace StroopwafelCast.Core.Radio.Sdr;

/// <summary>
/// A minimal rtl_tcp server on 127.0.0.1 that lends an open stick to one client (welle-cli, <c>-F rtl_tcp,host:port</c>):
/// a 12-byte header (<c>RTL0</c>, tuner type, gain count), then the I/Q stream; 5-byte commands (frequency, sample
/// rate, gain mode, gain, AGC, frequency correction, gain by index) are applied to the stick. StroopwafelCast keeps the stick,
/// so a decoder never touches USB and can't hold the device after it's gone.
/// </summary>
public sealed class RtlTcpServer : IAsyncDisposable
{
    private readonly IIqSource _source;
    private readonly ILogger _logger;
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();

    public RtlTcpServer(IIqSource source, ILogger logger)
    {
        _source = source;
        _logger = logger;
        _listener.Start(1);
        _ = AcceptAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_stop.Token);
            }
            catch (Exception)
            {
                return;
            }
            await ServeAsync(client); // one client at a time
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using var _ = client;
        client.NoDelay = true;
        var stream = client.GetStream();
        var queue = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(64) { SingleReader = true, FullMode = BoundedChannelFullMode.DropWrite });
        using var connection = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        try
        {
            var header = new byte[12];
            "RTL0"u8.CopyTo(header);
            BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), (uint)_source.TunerType);
            BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(8), (uint)_source.Gains.Count);
            await stream.WriteAsync(header, connection.Token);
            using var subscription = _source.Subscribe(buffer => queue.Writer.TryWrite(buffer), "rtl_tcp");
            var writer = Task.Run(async () =>
            {
                await foreach (var buffer in queue.Reader.ReadAllAsync(connection.Token))
                    await stream.WriteAsync(buffer, connection.Token);
            });
            var command = new byte[5];
            while (!connection.IsCancellationRequested)
            {
                await stream.ReadExactlyAsync(command, connection.Token);
                Apply(command[0], BinaryPrimitives.ReadUInt32BigEndian(command.AsSpan(1)));
            }
            await writer;
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or EndOfStreamException or SocketException or ObjectDisposedException)
        {
            // the client went away
        }
        finally
        {
            await connection.CancelAsync();
            queue.Writer.TryComplete();
        }
    }

    private void Apply(byte command, uint value)
    {
        try
        {
            switch (command)
            {
                case 0x01: _source.Tune(value, _source.SampleRate == 0 ? 2_048_000 : _source.SampleRate); break;
                case 0x02: _source.Tune(_source.CenterHz, (int)value); break;
                case 0x03: if (value == 0) _source.SetGain(null); break;
                case 0x04: _source.SetGain((int)value); break;
                case 0x05: _source.SetFrequencyCorrection((int)value); break;
                case 0x0D when value < _source.Gains.Count: _source.SetGain(_source.Gains[(int)value]); break;
                // AGC, IF gains, test mode, direct sampling, offset tuning, bias tee: not needed
            }
        }
        catch (RadioTunerException ex)
        {
            _logger.LogWarning("Radio: rtl_tcp command {Command} failed: {Message}", command, ex.Message);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
    }
}
