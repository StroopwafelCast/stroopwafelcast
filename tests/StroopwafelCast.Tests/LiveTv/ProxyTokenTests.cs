using StroopwafelCast.Api.Infrastructure;
using StroopwafelCast.Core.Configuration;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;

namespace StroopwafelCast.Tests.LiveTv;

public sealed class ProxyTokenTests
{
    private static readonly IDataProtectionProvider Keys = new EphemeralDataProtectionProvider();
    private static LiveProxyTokens Tokens(double hours = 12) =>
        new(Keys, TimeProvider.System, Options.Create(new StroopwafelCastOptions { LiveTv = { ProxyTokenHours = hours } }));

    /// <summary>Splits a proxy URL into its token and the rest, as the endpoint sees them.</summary>
    private static (string Token, string Remainder) Parts(string proxyUrl)
    {
        var after = proxyUrl[LiveProxyTokens.RoutePrefix.Length..];
        var slash = after.IndexOf('/');
        return (after[..slash], after[(slash + 1)..]);
    }

    [Fact]
    public void A_url_round_trips_and_one_token_covers_its_directory()
    {
        var tokens = Tokens();
        var channel = Guid.NewGuid();
        var master = tokens.UrlFor(channel, new Uri("https://cdn.test/live/tv/index.m3u8?hd=1"))!;
        var segment = tokens.UrlFor(channel, new Uri("https://cdn.test/live/tv/seg-1.ts"))!;
        var (token, rest) = Parts(master);
        Assert.Equal("index.m3u8?hd=1", rest);
        Assert.Equal(token, Parts(segment).Token); // the same directory: the token is reused
        Assert.DoesNotContain("cdn.test", master); // encrypted, not just signed

        var target = tokens.Resolve(token, rest, out _)!;
        Assert.Equal(channel, target.ChannelId);
        Assert.Equal("https://cdn.test/live/tv/index.m3u8?hd=1", target.Url.AbsoluteUri);
        Assert.Equal("https://cdn.test/live/tv/seg-2.ts", tokens.Resolve(token, "seg-2.ts", out _)!.Url.AbsoluteUri);
    }

    [Fact]
    public void Escapes_in_the_upstream_path_survive()
    {
        var tokens = Tokens();
        var url = new Uri("https://siloh.test/mp4/v1/c(ts)/p(9cb%2F6ae8%2F720p%2F)/seg.ts?m=1&x=%2F");
        var (token, rest) = Parts(tokens.UrlFor(Guid.NewGuid(), url)!);
        Assert.Equal("https://siloh.test/mp4/v1/c(ts)/p(9cb%2F6ae8%2F720p%2F)/seg.ts?m=1&x=%2F", tokens.Resolve(token, rest, out _)!.Url.AbsoluteUri);
    }

    [Theory]
    [InlineData("../secret.txt")]
    [InlineData("a/../../secret.txt")]
    [InlineData("%2e%2e/secret.txt")]
    [InlineData("..%5Csecret.txt")]
    public void A_url_cant_leave_its_directory(string rest)
    {
        var tokens = Tokens();
        var (token, _) = Parts(tokens.UrlFor(Guid.NewGuid(), new Uri("https://cdn.test/live/tv/index.m3u8"))!);
        Assert.Null(tokens.Resolve(token, rest, out var error));
        Assert.Equal(ProxyTokenError.Invalid, error);
    }

    [Fact]
    public void Tampered_foreign_and_expired_tokens_are_refused()
    {
        var tokens = Tokens();
        var (token, rest) = Parts(tokens.UrlFor(Guid.NewGuid(), new Uri("https://cdn.test/live/index.m3u8"))!);
        Assert.Null(tokens.Resolve(token[..^4] + "AAAA", rest, out var tampered));
        Assert.Equal(ProxyTokenError.Invalid, tampered);
        Assert.Null(tokens.Resolve("not-a-token", rest, out _));

        var other = new LiveProxyTokens(new EphemeralDataProtectionProvider(), TimeProvider.System, Options.Create(new StroopwafelCastOptions()));
        Assert.Null(other.Resolve(token, rest, out _)); // another server's keys

        var expired = tokens.Mint(Guid.NewGuid(), "https://cdn.test/live/", DateTime.UtcNow.AddMinutes(-1));
        Assert.Null(tokens.Resolve(expired, "index.m3u8", out var error));
        Assert.Equal(ProxyTokenError.Expired, error);
    }

    [Fact]
    public void Urls_too_long_to_carry_get_no_proxy_url()
    {
        var url = new Uri("https://cdn.test/live/index.m3u8?jwt=" + new string('a', LiveProxyTokens.MaxUpstreamLength));
        Assert.Null(Tokens().UrlFor(Guid.NewGuid(), url));
    }
}
