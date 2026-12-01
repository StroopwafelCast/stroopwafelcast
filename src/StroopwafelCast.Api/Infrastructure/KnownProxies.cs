using System.Net;
using System.Net.Sockets;

namespace StroopwafelCast.Api.Infrastructure;

/// <summary>
/// Reads <c>StroopwafelCast:KnownProxies</c> into the networks whose X-Forwarded-* headers are believed. IPv4 networks also get
/// their IPv4-mapped IPv6 form, because Kestrel on a dual-stack socket reports IPv4 clients as <c>::ffff:a.b.c.d</c>.
/// </summary>
public static class KnownProxies
{
    private static readonly string[] Private =
        ["127.0.0.0/8", "::1/128", "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "169.254.0.0/16", "fc00::/7", "fe80::/10"];

    public static IReadOnlyList<System.Net.IPNetwork> Parse(string? setting)
    {
        var entries = setting?.Trim() is "private" ? Private
            : (setting ?? "").Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var networks = new List<System.Net.IPNetwork>();
        foreach (var entry in entries)
        {
            var network = entry.Contains('/') ? System.Net.IPNetwork.Parse(entry)
                : IPAddress.Parse(entry) is var address ? new System.Net.IPNetwork(address, address.AddressFamily == AddressFamily.InterNetwork ? 32 : 128) : default;
            networks.Add(network);
            if (network.BaseAddress.AddressFamily == AddressFamily.InterNetwork)
                networks.Add(new System.Net.IPNetwork(network.BaseAddress.MapToIPv6(), network.PrefixLength + 96));
        }
        return networks;
    }
}
