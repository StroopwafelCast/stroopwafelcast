using System.Net;
using System.Net.Sockets;

namespace StroopwafelCast.Api.Infrastructure;

/// <summary>
/// Reads <c>StroopwafelCast:KnownProxies</c> into the networks whose X-Forwarded-* headers are believed.
/// </summary>
public static class KnownProxies
{
    public static readonly string[] Private =
        ["127.0.0.0/8", "::1/128", "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "169.254.0.0/16", "fc00::/7", "fe80::/10"];

    public static IReadOnlyList<System.Net.IPNetwork> Parse(string? setting) => NetworkList.Parse(setting, Private);
}

/// <summary>
/// A setting that lists networks: addresses and networks separated by commas, spaces or semicolons, where
/// <c>private</c> stands for the given private networks and <c>none</c> for nothing. IPv4 networks also get their
/// IPv4-mapped IPv6 form, because Kestrel on a dual-stack socket reports IPv4 clients as <c>::ffff:a.b.c.d</c>.
/// </summary>
public static class NetworkList
{
    public static IReadOnlyList<System.Net.IPNetwork> Parse(string? setting, IReadOnlyList<string> privateNetworks)
    {
        var entries = (setting ?? "").Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .SelectMany(entry => entry.ToLowerInvariant() switch
            {
                "private" => privateNetworks,
                "none" => [],
                _ => [entry],
            });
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
