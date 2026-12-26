using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace StroopwafelCast.Core.Network;

/// <summary>
/// Which addresses are on the home network, or are this computer: the private networks, loopback, link-local, Tailscale's
/// (CGNAT) 100.64.0.0/10, and the IPv6 networks this computer is in, because devices at home have public IPv6 addresses.
/// </summary>
public static class HomeAddresses
{
    private static readonly IPNetwork[] Networks = new[]
    {
        "0.0.0.0/8", "10.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8", "169.254.0.0/16", "172.16.0.0/12", "192.168.0.0/16",
        "224.0.0.0/3", // multicast, reserved, broadcast
        "::/127", "fc00::/7", "fe80::/10", "fec0::/10", "ff00::/8",
    }.Select(n => IPNetwork.Parse(n)).ToArray();

    private static readonly IPNetwork Nat64 = IPNetwork.Parse("64:ff9b::/96");
    private static readonly IPNetwork SixToFour = IPNetwork.Parse("2002::/16");
    private static readonly TimeSpan LookUpLimit = TimeSpan.FromSeconds(5);

    private sealed record OwnNetworks(long At, IPNetwork[] Networks);

    private static volatile OwnNetworks? _own;

    public static bool Contains(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (Networks.Any(n => n.Contains(address))) return true;
        if (address.AddressFamily != AddressFamily.InterNetworkV6) return false;
        // An IPv4 address inside an IPv6 one, for networks that translate.
        var bytes = address.GetAddressBytes();
        if (Nat64.Contains(address)) return Contains(new IPAddress(bytes.AsSpan(12, 4)));
        if (SixToFour.Contains(address)) return Contains(new IPAddress(bytes.AsSpan(2, 4)));
        return Own().Any(n => n.Contains(address));
    }

    /// <summary>Whether a name or address leads home; null when it can't be looked up now.</summary>
    public static async Task<bool?> ContainsAsync(string host, CancellationToken ct)
    {
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(LookUpLimit);
            var addresses = await Dns.GetHostAddressesAsync(host.Trim('[', ']'), limit.Token);
            return addresses.Length == 0 ? null : addresses.Any(Contains);
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>The /64 networks of this computer's public IPv6 addresses, read again after a minute.</summary>
    private static IPNetwork[] Own()
    {
        if (_own is { } known && Environment.TickCount64 - known.At < 60_000) return known.Networks;
        IPNetwork[] networks = [];
        try
        {
            networks = NetworkInterface.GetAllNetworkInterfaces().SelectMany(i => i.GetIPProperties().UnicastAddresses)
                .Select(a => a.Address).Where(a => a.AddressFamily == AddressFamily.InterNetworkV6 && !a.IsIPv6LinkLocal)
                .Select(a => new IPNetwork(new IPAddress([.. a.GetAddressBytes().AsSpan(0, 8), .. new byte[8]]), 64)).Distinct().ToArray();
        }
        catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException or IOException)
        {
            // A sandbox without the right to list them: the ranges above still count.
        }
        _own = new OwnNetworks(Environment.TickCount64, networks);
        return networks;
    }
}
