using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using StroopwafelCast.Core.Configuration;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;

namespace StroopwafelCast.Api.Infrastructure;

/// <summary>Where a valid proxy URL points.</summary>
public sealed record ProxyTarget(Guid ChannelId, Uri Url);

public enum ProxyTokenError
{
    Invalid,
    Expired,
}

/// <summary>
/// Proxy URLs: <c>/api/livetv/proxy/{token}/{rest}</c>. The token is encrypted and signed (DataProtection) over the
/// channel, an expiry and an upstream prefix (scheme, host and directory); <c>rest</c> is the remainder in clear,
/// so one token covers every segment in a directory and a playlist reload mints almost nothing. A joined URL must stay
/// under its prefix, so a token only ever reaches URLs StroopwafelCast read from an admin's playlist. Tokens work without a
/// cookie (native players, AirPlay) and never show the upstream URL, which may hold credentials.
/// </summary>
public sealed class LiveProxyTokens(IDataProtectionProvider dataProtection, TimeProvider time, IOptions<StroopwafelCastOptions> options)
{
    public const string RoutePrefix = "/api/livetv/proxy/";

    /// <summary>Kestrel's request line is 8 KB; the token adds about a third plus a hundred bytes.</summary>
    public const int MaxUpstreamLength = 6 * 1024;

    private readonly IDataProtector _protector = dataProtection.CreateProtector("StroopwafelCast.LiveTv.Proxy.v1");
    private readonly ConcurrentDictionary<(Guid, string), (string Token, DateTime Expires)> _cache = new();

    private TimeSpan Lifetime => TimeSpan.FromHours(Math.Max(0.01, options.Value.LiveTv.ProxyTokenHours));

    /// <summary>The proxy URL (path and query) for an upstream URL, or null when it's too long to carry.</summary>
    public string? UrlFor(Guid channelId, Uri upstream)
    {
        if (upstream.AbsoluteUri.Length > MaxUpstreamLength) return null;
        var (prefix, rest) = Split(upstream);
        return RoutePrefix + TokenFor(channelId, prefix) + "/" + rest;
    }

    /// <summary>Mints a token with a given expiry (tests use one in the past).</summary>
    public string Mint(Guid channelId, string prefix, DateTime expiresUtc) =>
        _protector.Protect(string.Join('\n', channelId.ToString("N"), expiresUtc.Ticks.ToString(CultureInfo.InvariantCulture), prefix));

    private string TokenFor(Guid channelId, string prefix)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var key = (channelId, prefix);
        if (_cache.TryGetValue(key, out var cached) && cached.Expires - now > Lifetime / 2) return cached.Token;
        var expires = now + Lifetime;
        var token = Mint(channelId, prefix, expires);
        if (_cache.Count > 10_000) _cache.Clear(); // bounded; tokens are cheap to mint again
        _cache[key] = (token, expires);
        return token;
    }

    /// <summary>"https://h/a/b/c.m3u8?x" → ("https://h/a/b/", "c.m3u8?x"), keeping the escaping exactly as given.</summary>
    public static (string Prefix, string Remainder) Split(Uri upstream)
    {
        var path = upstream.GetComponents(UriComponents.Path | UriComponents.KeepDelimiter, UriFormat.UriEscaped);
        if (path.Length == 0) path = "/";
        var slash = path.LastIndexOf('/');
        var prefix = upstream.GetLeftPart(UriPartial.Authority) + path[..(slash + 1)];
        var rest = path[(slash + 1)..] + upstream.GetComponents(UriComponents.Query | UriComponents.KeepDelimiter, UriFormat.UriEscaped);
        return (prefix, rest);
    }

    /// <summary>The upstream URL for a request, or why not. <paramref name="rest"/> is the raw remainder (path and query).</summary>
    public ProxyTarget? Resolve(string token, string rest, out ProxyTokenError error)
    {
        error = ProxyTokenError.Invalid;
        string plain;
        try
        {
            plain = _protector.Unprotect(token);
        }
        catch (CryptographicException)
        {
            return null;
        }
        catch (FormatException)
        {
            return null;
        }
        var parts = plain.Split('\n', 3);
        if (parts.Length != 3 || !Guid.TryParseExact(parts[0], "N", out var channelId)
            || !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)) return null;
        if (new DateTime(ticks, DateTimeKind.Utc) <= time.GetUtcNow().UtcDateTime)
        {
            error = ProxyTokenError.Expired;
            return null;
        }
        var prefix = parts[2];
        var question = rest.IndexOf('?');
        var restPath = question >= 0 ? rest[..question] : rest;
        foreach (var segment in restPath.Split('/'))
        {
            var decoded = Uri.UnescapeDataString(segment);
            if (decoded is "." or ".." || decoded.Contains('\\')) return null;
        }
        if (!Uri.TryCreate(prefix + rest, UriKind.Absolute, out var url)) return null;
        if (!url.AbsoluteUri.StartsWith(prefix, StringComparison.Ordinal)) return null; // left its directory
        return new ProxyTarget(channelId, url);
    }
}
