using System.Net;
using System.Net.Sockets;

namespace StroopwafelCast.Api.Infrastructure;

/// <summary>
/// The network a client connects from, coarsely: its IPv4 /24 ("192.168.1.0/24") or IPv6 /64 ("2a02:a46:1:2::/64"),
/// "loopback", or "unknown". The player remembers its download speed per network (a phone measured on home Wi-Fi says
/// nothing about it on 4G), so this only needs to tell networks apart, not identify anyone. It's the client's own
/// address prefix handed back to it (in <c>PlaybackInfo.Network</c>), so it stays readable. Read after
/// <c>UseForwardedHeaders</c>, so behind a known proxy it's the real client's.
/// </summary>
public static class ClientNetwork
{
    public static string Of(IPAddress? address)
    {
        if (address is null) return "unknown";
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return "loopback";
        var prefix = address.AddressFamily == AddressFamily.InterNetwork ? 24 : 64;
        return new IPNetwork(Masked(address, prefix), prefix).ToString();
    }

    private static IPAddress Masked(IPAddress address, int prefix)
    {
        var bytes = address.GetAddressBytes();
        for (var i = 0; i < bytes.Length; i++)
        {
            var keep = Math.Clamp(prefix - i * 8, 0, 8);
            bytes[i] &= (byte)(0xFF << (8 - keep));
        }
        return new IPAddress(bytes);
    }
}
