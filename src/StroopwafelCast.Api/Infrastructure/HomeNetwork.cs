using System.Net;
using StroopwafelCast.Core.Configuration;
using Microsoft.Extensions.Options;

namespace StroopwafelCast.Api.Infrastructure;

/// <summary>
/// Whether a request comes from the home network (<c>StroopwafelCast:HomeNetworks</c>, docs/sign-in-security.md), judged
/// by the client's address after <c>UseForwardedHeaders</c>: behind a reverse proxy on the home network, the address
/// the proxy passes on. First-run setup, sign-in codes and administrators' passwords are for home by default, and
/// sign-ins from home are never paused. An address everyone shares (Docker's userland proxy, a proxy that doesn't send
/// X-Forwarded-For) makes everyone look home: Administration → Users → Security shows the address the server sees.
/// </summary>
public sealed class HomeNetwork(IOptions<StroopwafelCastOptions> options)
{
    /// <summary>The private networks, loopback and link-local, and Tailscale's (CGNAT) 100.64.0.0/10.</summary>
    public static readonly string[] Private = [.. KnownProxies.Private, "100.64.0.0/10"];

    private readonly IReadOnlyList<System.Net.IPNetwork> _networks = NetworkList.Parse(options.Value.HomeNetworks, Private);

    public bool Contains(IPAddress? address) => address is not null && _networks.Any(n => n.Contains(address));

    public bool IsHome(HttpContext http) => Contains(http.Connection.RemoteIpAddress);

    /// <summary>The client's address as shown and logged: IPv4 without its IPv6 wrapping.</summary>
    public static string AddressOf(HttpContext http) =>
        http.Connection.RemoteIpAddress is { } address
            ? (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString()
            : "unknown";
}
