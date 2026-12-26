using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace StroopwafelCast.Tests.Support;

/// <summary>A web server on this computer for tests of real connections: one answer for each request, "wafels" unless a test says otherwise.</summary>
public sealed class TinyServer : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

    public TinyServer()
    {
        _listener.Start();
        _ = Task.Run(async () =>
        {
            try
            {
                while (true) _ = ServeAsync(await _listener.AcceptTcpClientAsync());
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException or InvalidOperationException) { }
        });
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>The paths asked for, in order.</summary>
    public ConcurrentQueue<string> Paths { get; } = new();

    /// <summary>Answers a path, then the connection ends. Without it, the connection stays open for the next request.</summary>
    public Func<string, NetworkStream, Task>? Respond { get; set; }

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                await using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.Latin1);
                while (await reader.ReadLineAsync() is { } line)
                {
                    var path = line.Split(' ')[1];
                    while (await reader.ReadLineAsync() is { Length: > 0 }) { }
                    Paths.Enqueue(path);
                    if (Respond is not { } respond)
                    {
                        await stream.AnswerAsync("wafels"u8.ToArray(), keepOpen: true);
                        continue;
                    }
                    await respond(path, stream);
                    return;
                }
            }
            catch (IOException) { }
        }
    }

    public void Dispose() => _listener.Dispose();
}

public static class TinyServerAnswers
{
    public static async Task AnswerAsync(this NetworkStream stream, byte[] body, bool keepOpen = false)
    {
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\n{(keepOpen ? "" : "Connection: close\r\n")}\r\n"));
        await stream.WriteAsync(body);
    }

    /// <summary>An answer that goes on until the other side hangs up.</summary>
    public static async Task Endless(this NetworkStream stream, long? length)
    {
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\n{(length is { } l ? $"Content-Length: {l}\r\n" : "")}Connection: close\r\n\r\n"));
        var part = new byte[1 << 20];
        while (true) await stream.WriteAsync(part);
    }
}
