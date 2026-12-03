using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Options;
using StroopwafelCast.Core.Configuration;

namespace StroopwafelCast.Api.Infrastructure;

/// <summary>
/// Answers apps looking for servers on the network (docs/discovery.md): the exact UDP question <see cref="Question"/> on
/// <c>StroopwafelCast:Discovery:Port</c> (8097) gets this server's id, version and HTTP port, sent back to the asker
/// alone; the app connects to the address the answer came from. Only askers on private networks are answered, at most
/// 20 a second (the answer is bigger than the question). Broadcasts don't cross Docker's default bridge network, so a
/// container there never hears the question; apps also scan their network's port 8097, which finds it. Nothing is
/// answered while the server only listens on loopback (a dev server), and a port already taken is logged, not fatal.
/// </summary>
public sealed class DiscoveryService(
    IOptions<StroopwafelCastOptions> options,
    IServer server,
    IHostApplicationLifetime lifetime,
    ServerIdentity identity,
    TimeProvider time,
    ILogger<DiscoveryService> log) : BackgroundService
{
    public const string Question = "stroopwafelcast:discover:1";
    private const int RepliesPerSecond = 20;
    private static readonly IReadOnlyList<System.Net.IPNetwork> PrivateNetworks = KnownProxies.Parse("private");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value.Discovery;
        if (!settings.Enabled) return;
        try
        {
            // The addresses are only known once Kestrel listens.
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using (lifetime.ApplicationStarted.Register(() => started.TrySetResult()))
            using (stoppingToken.Register(() => started.TrySetCanceled()))
                await started.Task;

            if (HttpAddress(server.Features.Get<IServerAddressesFeature>()?.Addresses ?? []) is not { } http)
            {
                log.LogDebug("Discovery: the server only listens on loopback, so it isn't offered on the network");
                return;
            }
            var reply = Reply(await identity.EnsureAsync(stoppingToken), AppVersion.Version, http.Scheme, http.Port);
            using var udp = Bind(settings.Port);
            if (udp is null) return;
            log.LogInformation("Discovery: answering apps on UDP port {Port}", settings.Port);
            await AnswerAsync(udp, reply, time, log, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }

    private UdpClient? Bind(int port)
    {
        var udp = new UdpClient(AddressFamily.InterNetwork);
        try
        {
            // A dev server and the e2e may share the port. Not on Windows: there SO_REUSEADDR lets any other program
            // take the port over, so the port is ours alone.
            if (OperatingSystem.IsWindows())
                udp.ExclusiveAddressUse = true;
            else
                udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, port));
            return udp;
        }
        catch (SocketException ex)
        {
            udp.Dispose();
            log.LogWarning("Discovery: UDP port {Port} can't be used ({Error}), so apps won't find this server by broadcast", port, ex.Message);
            return null;
        }
    }

    /// <summary>Answers the question on <paramref name="udp"/> until cancelled (public for its socket test).</summary>
    public static async Task AnswerAsync(UdpClient udp, byte[] reply, TimeProvider time, ILogger log, CancellationToken ct)
    {
        var window = time.GetUtcNow();
        var answered = 0;
        while (true)
        {
            UdpReceiveResult received;
            try
            {
                received = await udp.ReceiveAsync(ct);
            }
            catch (SocketException ex)
            {
                // An unreachable asker's ICMP reported on the next receive, and the like.
                log.LogDebug("Discovery: {Error}", ex.Message);
                continue;
            }
            if (!IsQuestion(received.Buffer) || !IsPrivate(received.RemoteEndPoint.Address)) continue;
            var now = time.GetUtcNow();
            if (now - window >= TimeSpan.FromSeconds(1))
            {
                window = now;
                answered = 0;
            }
            if (++answered > RepliesPerSecond) continue;
            try
            {
                await udp.SendAsync(reply, received.RemoteEndPoint, ct);
            }
            catch (SocketException ex)
            {
                log.LogDebug("Discovery: couldn't answer {Asker}: {Error}", received.RemoteEndPoint, ex.Message);
            }
        }
    }

    public static bool IsQuestion(ReadOnlySpan<byte> datagram) => datagram.SequenceEqual("stroopwafelcast:discover:1"u8);

    public static bool IsPrivate(IPAddress address) => PrivateNetworks.Any(n => n.Contains(address));

    /// <summary>The answer: <c>{"app":"StroopwafelCast","id":…,"version":…,"port":8097,"scheme":"http"}</c>.</summary>
    public static byte[] Reply(string id, string version, string scheme, int port) =>
        JsonSerializer.SerializeToUtf8Bytes(new { app = "StroopwafelCast", id, version, port, scheme });

    /// <summary>
    /// The scheme and port apps connect to: the first non-loopback http address Kestrel listens on (`http://[::]:8097`,
    /// `http://+:8097`, `http://192.168.1.10:8097`), else https; none when it only listens on loopback.
    /// </summary>
    public static (string Scheme, int Port)? HttpAddress(IEnumerable<string> addresses)
    {
        (string, int)? https = null;
        foreach (var text in addresses)
        {
            BindingAddress address;
            try
            {
                address = BindingAddress.Parse(text);
            }
            catch (FormatException)
            {
                continue;
            }
            if (IsLoopback(address.Host)) continue;
            if (address.Scheme == "http") return ("http", address.Port);
            if (address.Scheme == "https") https ??= ("https", address.Port);
        }
        return https;
    }

    private static bool IsLoopback(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || (IPAddress.TryParse(host.Trim('[', ']'), out var ip) && IPAddress.IsLoopback(ip));
}
