using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.LiveTv;
using StroopwafelCast.Core.LiveTv.Tvheadend;
using StroopwafelCast.Tests.Support;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Tests.LiveTv;

/// <summary>A tvheadend server as a channel source: its login, its API, and its channels played on its address.</summary>
public sealed class TvheadendTests
{
    private static readonly DateTime Now = new(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);
    private static readonly HttpLogin Login = new("kijker", "geheim w8woord");

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement;

    private static HttpResponseMessage Challenge(string scheme, string parameters)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("") };
        response.Headers.WwwAuthenticate.Add(new AuthenticationHeaderValue(scheme, parameters));
        return response;
    }

    // ---- The login ---------------------------------------------------------------------------------------------------

    [Fact]
    public void A_digest_challenge_is_answered_with_md5_and_qop_auth()
    {
        using var challenge = Challenge("Digest", "realm=\"tvheadend\", qop=auth, nonce=\"abc123nonce\", opaque=\"op4que\"");
        var answer = HttpChallenge.Answer(challenge, Login, new Uri("http://tvh.test:9981/api/channel/grid?limit=5"), cnonce: "0a4f113b");
        Assert.NotNull(answer);
        var p = HttpChallenge.Parameters(answer["Digest ".Length..]);
        Assert.Equal("kijker", p["username"]);
        Assert.Equal("/api/channel/grid?limit=5", p["uri"]);
        Assert.Equal("op4que", p["opaque"]);
        Assert.Equal(("auth", "00000001", "0a4f113b"), (p["qop"], p["nc"], p["cnonce"]));
        Assert.Equal("a65b7bb1001a5d04e490e1db186c0d00", p["response"]); // worked out apart from this code
        Assert.DoesNotContain("geheim", answer);
    }

    [Fact]
    public void Sha256_and_challenges_without_qop_are_answered_too()
    {
        using var sha = Challenge("Digest", "realm=\"tvheadend\", qop=\"auth\", algorithm=SHA-256, nonce=\"n0nce\"");
        var answer = HttpChallenge.Answer(sha, Login, new Uri("http://tvh.test:9981/xmltv/channels"), cnonce: "0a4f113b")!;
        Assert.Equal("4bfb30968bd01d51730422c1dc3cb71c4b1acf0c32775915dded3724b6d97dbf", HttpChallenge.Parameters(answer[7..])["response"]);

        using var old = Challenge("Digest", "realm=\"tvheadend\", nonce=\"old\"");
        var plain = HttpChallenge.Parameters(HttpChallenge.Answer(old, Login, new Uri("http://tvh.test:9981/stream/channel/x?profile=pass"))![7..]);
        Assert.Equal("da7c7fe7b18be53adedfe6af44f15c29", plain["response"]);
        Assert.False(plain.ContainsKey("qop"));

        // An algorithm .NET can't do, with Basic offered too: Basic.
        var response = new HttpResponseMessage(HttpStatusCode.Unauthorized);
        response.Headers.WwwAuthenticate.Add(new AuthenticationHeaderValue("Digest", "realm=\"tvheadend\", nonce=\"x\", algorithm=SHA-512-256"));
        response.Headers.WwwAuthenticate.Add(new AuthenticationHeaderValue("Basic", "realm=\"tvheadend\""));
        Assert.Equal(HttpChallenge.Basic(Login), HttpChallenge.Answer(response, Login, new Uri("http://tvh.test/")));
        Assert.Null(HttpChallenge.Answer(new HttpResponseMessage(HttpStatusCode.Unauthorized), Login, new Uri("http://tvh.test/")));
    }

    [Fact]
    public void Quoted_parameters_keep_their_commas()
    {
        var p = HttpChallenge.Parameters("realm=\"a, b\", qop=\"auth,auth-int\", nonce=x1, stale=FALSE");
        Assert.Equal("a, b", p["realm"]);
        Assert.Equal("auth,auth-int", p["qop"]);
        Assert.Equal("x1", p["nonce"]);
        Assert.Equal("FALSE", p["stale"]);
    }

    [Fact]
    public void A_login_never_prints_its_password()
    {
        Assert.DoesNotContain("geheim", Login.ToString());
        Assert.Contains("kijker", Login.ToString());
    }

    [Fact]
    public async Task A_401_is_answered_once_and_only_to_the_host_that_asked()
    {
        var fake = new FakeHttp
        {
            Respond = (request, _) => Task.FromResult(request.RequestUri!.Host switch
            {
                "tvh.test" when request.Headers.Authorization is null => Challenge("Digest", "realm=\"tvheadend\", qop=auth, nonce=\"n1\""),
                "tvh.test" when request.RequestUri.AbsolutePath == "/moved" => Redirect("http://other.test/elsewhere"),
                "tvh.test" => FakeHttp.Json("""{"sw_version":"4.3-1"}"""),
                _ when request.Headers.Authorization is not null => throw new InvalidOperationException("The login went to another host."),
                _ => Challenge("Basic", "realm=\"other\""),
            }),
        };
        using var client = new HttpClient(fake);
        var (ok, _) = await LiveTvHttp.GetAsync(client, new Uri("http://tvh.test:9981/api/serverinfo"), null, null, default, login: Login);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(2, fake.Requests.Count); // the challenge, then the answer

        // Another host a redirect leads to never gets it: its 401 stays a 401.
        var (refused, final) = await LiveTvHttp.GetAsync(client, new Uri("http://tvh.test:9981/moved"), null, null, default, login: Login);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Equal("other.test", final.Host);

        // Without a login a 401 is just a 401.
        var (anonymous, _) = await LiveTvHttp.GetAsync(client, new Uri("http://tvh.test:9981/api/serverinfo"), null, null, default);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    private static HttpResponseMessage Redirect(string to)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Found);
        response.Headers.Location = new Uri(to);
        return response;
    }

    // ---- The API -----------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("http://tvh.test:9981", "http://tvh.test:9981/")]
    [InlineData("http://tvh.test:9981/", "http://tvh.test:9981/")]
    [InlineData("http://tvh.test:9981/extjs.html", "http://tvh.test:9981/")]
    [InlineData("https://home.test/tvh/api/serverinfo", "https://home.test/tvh/")]
    [InlineData("http://tvh.test:9981/playlist/channels", "http://tvh.test:9981/")]
    [InlineData("tvh.test:9981", null)]
    public void The_server_is_what_comes_before_its_pages(string input, string? server)
    {
        Assert.Equal(server, TvheadendClient.Server(input)?.AbsoluteUri);
    }

    [Fact]
    public void The_server_its_tags_and_channels_are_read_leniently()
    {
        var server = TvheadendClient.ParseServer(Json("""{"sw_version":"4.3-2001~gabc","api_version":20,"name":"Tvheadend","capabilities":["libav"]}"""), Now);
        Assert.Equal(new TvheadendServer("Tvheadend", "4.3-2001~gabc", Now), server);
        Assert.Throws<LiveTvException>(() => TvheadendClient.ParseServer(Json("""{"name":"x"}"""), Now));

        var tags = TvheadendClient.ParseTags(Json("""
            {"entries":[{"uuid":"t1","enabled":true,"index":0,"name":"Algemeen","internal":false},
                        {"uuid":"t2","name":"Verborgen","internal":true},{"uuid":"t3"}],"total":3}
            """));
        Assert.Equal([new TvheadendTag("t1", "Algemeen", true, false, 0), new TvheadendTag("t2", "Verborgen", true, true, 0)], tags);

        var channels = TvheadendClient.ParseChannels(Json("""
            {"entries":[{"uuid":"c1","enabled":true,"name":"Kanaal Een","number":1,"icon_public_url":"imagecache/3","tags":["t1"]},
                        {"uuid":"c2","enabled":false,"name":" ","number":0},
                        {"uuid":"c3","name":"Kanaal Half","number":"4.5","icon":"http://logo.test/half.png"},
                        {"name":"no uuid"}]}
            """));
        Assert.Equal(3, channels.Count);
        Assert.Equal(("Kanaal Een", "1", "imagecache/3", true), (channels[0].Name, channels[0].Number, channels[0].Icon, channels[0].Enabled));
        Assert.Equal(["t1"], channels[0].Tags);
        Assert.Equal(("Channel", null, false), (channels[1].Name, channels[1].Number, channels[1].Enabled));
        Assert.Equal(("4.5", "http://logo.test/half.png"), (channels[2].Number, channels[2].Icon));

        Assert.Throws<LiveTvException>(() => TvheadendClient.ParseChannels(Json("[]"))); // not a grid
    }

    [Fact]
    public void Tv_channels_leave_out_disabled_and_radio_and_take_a_group_from_their_tags()
    {
        IReadOnlyList<TvheadendTag> tags =
        [
            new("tv", "TV channels", true, false, 0), new("sd", "SDTV", true, false, 0), new("radio", "Radio channels", true, false, 0),
            new("news", "Nieuws", true, false, 2), new("main", "Algemeen", true, false, 1), new("hidden", "Intern", true, true, 0),
            new("off", "Uitgezet", false, false, 0),
        ];
        IReadOnlyList<TvheadendChannel> channels =
        [
            new("c7", "Kanaal Zeven", true, "7", null, ["tv", "sd", "news", "main"]),
            new("c1", "Kanaal Een", true, "1", null, ["hidden", "off", "tv"]),
            new("cx", "Kanaal Zonder Nummer", true, null, null, []),
            new("c2", "Kanaal Uit", false, "2", null, ["main"]),
            new("r1", "Radio Vier", true, "40", null, ["radio"]),
        ];
        var tv = TvheadendClient.TvChannels(channels, tags);
        Assert.Equal(["c1", "c7", "cx"], tv.Select(c => c.Channel.Id));
        Assert.Equal([null, "Algemeen", null], tv.Select(c => c.Group)); // tvheadend's tag order (index) decides
    }

    [Fact]
    public void Urls_logos_and_refusals()
    {
        var server = new Uri("http://tvh.test:9981/tvh/");
        Assert.Equal("http://tvh.test:9981/tvh/stream/channel/c1?profile=pass", TvheadendClient.StreamUrl(server, "c1").AbsoluteUri);
        Assert.Equal("http://tvh.test:9981/tvh/xmltv/channels", TvheadendClient.GuideUrl(new TvheadendCredentials(server, null)).AbsoluteUri);
        Assert.Equal("http://tvh.test:9981/tvh/imagecache/12", TvheadendClient.IconUrl(server, "imagecache/12"));
        Assert.Equal("https://logo.test/een.png", TvheadendClient.IconUrl(server, "https://logo.test/een.png"));
        Assert.Null(TvheadendClient.IconUrl(server, "file:///config/logo.png"));
        Assert.Null(TvheadendClient.IconUrl(server, " "));

        Assert.Contains("no free tuner", TvheadendClient.Refusal(503));
        Assert.Contains("connection limit", TvheadendClient.Refusal(405));
        Assert.Null(TvheadendClient.Refusal(500));

        Assert.Equal("tvh:c1", TvheadendSources.Link("c1"));
        Assert.Equal("c1", TvheadendSources.ChannelId("tvh:c1"));
        Assert.Null(TvheadendSources.ChannelId("http://tvh.test/c1"));
        Assert.Null(TvheadendSources.ChannelId("tvh:"));

        Assert.True(TvheadendImageLogins.Under(new Uri("http://tvh.test:9981/tvh/imagecache/3"), server));
        Assert.False(TvheadendImageLogins.Under(new Uri("http://tvh.test:9982/tvh/imagecache/3"), server));
        Assert.False(TvheadendImageLogins.Under(new Uri("http://logo.test:9981/tvh/imagecache/3"), server));
        Assert.False(TvheadendImageLogins.Under(new Uri("http://tvh.test:9981/other/imagecache/3"), server));
    }

    // ---- Playing a stored channel -------------------------------------------------------------------------------------

    private sealed class PrefixSecrets : ISecretProtector
    {
        public string Protect(string secret) => "sealed:" + secret;

        public string? Unprotect(string protectedSecret) => protectedSecret.StartsWith("sealed:", StringComparison.Ordinal) ? protectedSecret[7..] : null;
    }

    [Fact]
    public async Task A_channel_plays_converted_on_the_servers_address_with_its_login()
    {
        var file = Path.Combine(Path.GetTempPath(), $"stroopwafelcast-tvheadend-{Guid.NewGuid():N}.db");
        var options = new DbContextOptionsBuilder<StroopwafelCastDbContext>().UseSqlite($"Data Source={file}").Options;
        try
        {
            var secrets = new PrefixSecrets();
            Guid channelId, lockedId;
            await using (var db = new StroopwafelCastDbContext(options))
            {
                await db.Database.MigrateAsync();
                var source = new M3uSource
                {
                    Name = "Thuis", Location = "http://tvh.test:9981/", Kind = PlaylistKind.Tvheadend, Username = "kijker",
                    ProtectedPassword = secrets.Protect("geheim w8woord"), MaxStreams = 2,
                };
                var locked = new M3uSource
                {
                    Name = "Oud", Location = "http://old.test:9981/", Kind = PlaylistKind.Tvheadend, Username = "kijker", ProtectedPassword = "other-keys",
                };
                db.M3uSources.AddRange(source, locked);
                var channel = new TvChannel { M3uSourceId = source.Id, Name = "Kanaal Een", StreamUrl = TvheadendSources.Link("c1"), Kind = ChannelKind.Ts };
                var lockedChannel = new TvChannel { M3uSourceId = locked.Id, Name = "Kanaal Twee", StreamUrl = TvheadendSources.Link("c2"), Kind = ChannelKind.Ts };
                db.TvChannels.AddRange(channel, lockedChannel);
                await db.SaveChangesAsync();
                (channelId, lockedId) = (channel.Id, lockedChannel.Id);
            }

            await using (var db = new StroopwafelCastDbContext(options))
            {
                var resolved = Assert.IsType<ResolvedChannel.Playlist>(await ChannelResolver.ResolveAsync(db, secrets, channelId, false, false, default));
                Assert.Equal("http://tvh.test:9981/stream/channel/c1?profile=pass", resolved.Channel.StreamUrl);
                Assert.Equal(new HttpLogin("kijker", "geheim w8woord"), resolved.Channel.Login);
                Assert.Equal((PlaylistPlayMode.ConvertTs, PlaylistKind.Tvheadend, 2), (resolved.Channel.Mode, resolved.Channel.SourceKind, resolved.Channel.MaxStreams));
                Assert.Equal("tvh:c1", resolved.StoredLink);

                var conflict = Assert.IsType<ResolvedChannel.Conflict>(await ChannelResolver.ResolveAsync(db, secrets, lockedId, false, false, default));
                Assert.Contains("enter it again", conflict.Title);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            foreach (var f in new[] { file, file + "-wal", file + "-shm" }) File.Delete(f);
        }
    }

    [Fact]
    public void Without_a_user_name_there_is_no_login()
    {
        var secrets = new PrefixSecrets();
        var open = new M3uSource { Name = "Open", Location = "http://tvh.test:9981", Kind = PlaylistKind.Tvheadend };
        Assert.Equal(new TvheadendCredentials(new Uri("http://tvh.test:9981/"), null), TvheadendSources.Credentials(open, secrets));
        Assert.Null(TvheadendSources.Credentials(new M3uSource { Name = "M3U", Location = "http://tvh.test/", Kind = PlaylistKind.M3u }, secrets));
    }
}
