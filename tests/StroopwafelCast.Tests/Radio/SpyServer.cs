using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using StroopwafelCast.Core.Radio.Dsp;

namespace StroopwafelCast.Tests.Radio;

/// <summary>What a made-up SpyServer says about its device.</summary>
internal sealed record SpyDevice(int Type, int MaxRate, int MaxBandwidth, int LastGain, int Bits, int Stages = 8, int ForcedFormat = 0, bool Control = true)
{
    public static readonly SpyDevice RtlSdr = new(3, 2_400_000, 2_000_000, 28, 8);
    public static readonly SpyDevice AirspyMini = new(1, 6_000_000, 5_000_000, 21, 12);
    public static readonly SpyDevice AirspyHf = new(2, 768_000, 660_000, 8, 16);
}

/// <summary>A minimal SpyServer on 127.0.0.1 for one client, with a made-up device.</summary>
internal sealed class SpyServer : IAsyncDisposable
{
    private readonly SpyDevice _device;
    private readonly MadeUpRadio? _radio;
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _sending = new();

    public SpyServer(SpyDevice device, MadeUpRadio? radio = null)
    {
        (_device, _radio) = (device, radio);
        _listener.Start(1);
        _ = AcceptAsync();
    }

    public string Address => $"127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";

    /// <summary>The settings a client made, by number.</summary>
    public System.Collections.Concurrent.ConcurrentDictionary<int, uint> Settings { get; } = [];

    /// <summary>What it does with a ping, and what comes after: for tests that send their own.</summary>
    public Action<NetworkStream, byte[]>? OnPing { get; init; }

    public static byte[] Message(int type, byte[] body, uint sequence = 0)
    {
        var message = new byte[20 + body.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(message, 2 << 24 | 1922);
        BinaryPrimitives.WriteInt32LittleEndian(message.AsSpan(4), type);
        BinaryPrimitives.WriteInt32LittleEndian(message.AsSpan(8), type is >= 100 and < 200 ? 1 : 0);
        BinaryPrimitives.WriteUInt32LittleEndian(message.AsSpan(12), sequence);
        BinaryPrimitives.WriteInt32LittleEndian(message.AsSpan(16), body.Length);
        body.CopyTo(message, 20);
        return message;
    }

    private static byte[] Numbers(params int[] numbers)
    {
        var bytes = new byte[4 * numbers.Length];
        for (var n = 0; n < numbers.Length; n++) BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4 * n), numbers[n]);
        return bytes;
    }

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                using var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                await ServeAsync(client);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException or ObjectDisposedException)
            {
                if (_stop.IsCancellationRequested) return; // else the client went away
            }
            finally
            {
                _radio?.Stop();
            }
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        client.NoDelay = true;
        var stream = client.GetStream();
        var header = new byte[8];
        uint sequence = 0;
        while (true)
        {
            await stream.ReadExactlyAsync(header, _stop.Token);
            var body = new byte[BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4))];
            await stream.ReadExactlyAsync(body, _stop.Token);
            switch (BinaryPrimitives.ReadInt32LittleEndian(header))
            {
                case 0: // hello
                    Send(stream, Message(0, Numbers(_device.Type, 0, _device.MaxRate, _device.MaxBandwidth, _device.Stages, 0, _device.LastGain, 24_000_000, 1_800_000_000,
                        _device.Bits, 0, _device.ForcedFormat)));
                    Send(stream, Message(1, Numbers(_device.Control ? 1 : 0, 0, 0, 0, 0, 0, 0, 0, 0)));
                    break;
                case 2: // a setting
                    var (setting, value) = (BinaryPrimitives.ReadInt32LittleEndian(body), BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(4)));
                    Settings[setting] = value;
                    if (setting == 2 && _radio is not null) _radio.Gain = (int)value;
                    if (setting == 1 && value == 1)
                    {
                        var format = Settings[100] == 1 ? IqFormat.U8 : IqFormat.S16;
                        _radio?.Start(Settings[101], _device.MaxRate >> (int)Settings[102], format, block =>
                        {
                            try
                            {
                                Send(stream, Message(format == IqFormat.U8 ? 100 : 101, block, sequence++));
                            }
                            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
                            {
                                // the client went away
                            }
                        });
                    }
                    break;
                case 3: // ping
                    if (OnPing is not null) OnPing(stream, body);
                    else Send(stream, Message(2, body));
                    break;
            }
        }
    }

    private void Send(NetworkStream stream, byte[] message)
    {
        lock (_sending) stream.Write(message);
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        _radio?.Stop();
    }
}
