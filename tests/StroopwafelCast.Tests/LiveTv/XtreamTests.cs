using System.Text.Json;
using StroopwafelCast.Core.LiveTv;
using StroopwafelCast.Core.LiveTv.Xtream;

namespace StroopwafelCast.Tests.LiveTv;

public sealed class XtreamTests
{
    private static readonly DateTime Now = new(2026, 11, 14, 12, 0, 0, DateTimeKind.Utc);

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void An_account_is_read_whether_numbers_come_as_strings_or_numbers()
    {
        var account = XtreamClient.ParseAccount(Json("""
            {"user_info":{"username":"u","password":"p","auth":1,"status":"Active","exp_date":"1803859200","is_trial":"0",
              "active_cons":"1","max_connections":"2","allowed_output_formats":["m3u8","ts","rtmp"]},
             "server_info":{"url":"line.test","port":"8080","timezone":"Europe/Amsterdam","timestamp_now":1763121600}}
            """), Now);
        Assert.True(account.IsActive);
        Assert.Equal(new DateTime(2027, 3, 1, 0, 0, 0, DateTimeKind.Utc), account.ExpiresAt);
        Assert.Equal((2, 1), (account.MaxConnections, account.ActiveConnections));
        Assert.True(account.OffersHls);
        Assert.Equal("Europe/Amsterdam", account.TimeZone);

        var numbers = XtreamClient.ParseAccount(Json("""
            {"user_info":{"auth":"1","status":"Expired","exp_date":null,"max_connections":1,"active_cons":0,"allowed_output_formats":["ts"]}}
            """), Now);
        Assert.False(numbers.IsActive);
        Assert.Null(numbers.ExpiresAt);
        Assert.Equal(1, numbers.MaxConnections);
        Assert.False(numbers.OffersHls);
    }

    [Theory]
    [InlineData("""{"user_info":{"auth":0}}""", "didn't accept the username or password")]
    [InlineData("""[]""", "not an Xtream Codes server")]
    [InlineData("""{"error":"x"}""", "not an Xtream Codes server")]
    public void A_refused_login_or_another_server_says_so(string json, string message)
    {
        var ex = Assert.Throws<LiveTvException>(() => XtreamClient.ParseAccount(Json(json), Now));
        Assert.Contains(message, ex.Message);
    }

    [Fact]
    public void Live_streams_and_categories_are_read_leniently()
    {
        var streams = XtreamClient.ParseStreams(Json("""
            [{"num":1,"name":"Kanaal Een HD","stream_type":"live","stream_id":101,"stream_icon":"http://logo.test/kanaal1.png","epg_channel_id":"kanaal1.test",
              "category_id":"5","tv_archive":1,"tv_archive_duration":"7"},
             {"num":"2","name":" ","stream_id":"102","stream_icon":"","epg_channel_id":null,"category_id":5,"tv_archive":"0"},
             {"name":"no id"}]
            """));
        Assert.Equal(2, streams.Count);
        Assert.Equal(new XtreamStream(101, "Kanaal Een HD", "1", "http://logo.test/kanaal1.png", "kanaal1.test", "5", 7), streams[0]);
        Assert.Equal(new XtreamStream(102, "Channel 102", "2", null, null, "5", 0), streams[1]);

        var categories = XtreamClient.ParseCategories(Json("""[{"category_id":"5","category_name":"NL | General","parent_id":0},{"category_id":6}]"""));
        Assert.Equal([new XtreamCategory("5", "NL | General"), new XtreamCategory("6", "6")], categories);
        Assert.Empty(XtreamClient.ParseStreams(Json("""{"user_info":{"auth":0}}""")));
    }

    [Theory]
    [InlineData("http://line.test:8080", "http://line.test:8080/")]
    [InlineData("http://line.test:8080/", "http://line.test:8080/")]
    [InlineData("http://line.test:8080/get.php?username=u&password=p&type=m3u_plus", "http://line.test:8080/")]
    [InlineData("https://line.test/panel/player_api.php", "https://line.test/panel/")]
    [InlineData("line.test:8080", null)]
    public void The_server_is_everything_before_the_panels_files(string input, string? server)
    {
        Assert.Equal(server, XtreamClient.Server(input)?.AbsoluteUri);
    }

    [Fact]
    public void Urls_carry_the_login_escaped()
    {
        var credentials = new XtreamCredentials(new Uri("http://line.test:8080/"), "jan@home", "p/ss w0rd");
        Assert.Equal("http://line.test:8080/live/jan%40home/p%2Fss%20w0rd/101.m3u8", XtreamClient.StreamUrl(credentials, 101, ts: false).AbsoluteUri);
        Assert.EndsWith("/101.ts", XtreamClient.StreamUrl(credentials, 101, ts: true).AbsoluteUri);
        Assert.Equal("http://line.test:8080/xmltv.php?username=jan%40home&password=p%2Fss%20w0rd", XtreamClient.GuideUrl(credentials).AbsoluteUri);
        Assert.Equal("http://line.test:8080/player_api.php?username=jan%40home&password=p%2Fss%20w0rd&action=get_live_streams",
            XtreamClient.ApiUrl(credentials, "get_live_streams").AbsoluteUri);
    }

    [Fact]
    public void Links_limits_and_redaction()
    {
        Assert.Equal("xtream:101", XtreamSources.Link(101));
        Assert.Equal(101, XtreamSources.StreamId("xtream:101"));
        Assert.Null(XtreamSources.StreamId("http://x.test/101.ts"));

        var account = new XtreamAccount("Active", null, 2, 0, [], null, Now);
        Assert.Equal(2, XtreamSources.Limit(null, account));
        Assert.Equal(1, XtreamSources.Limit(1, account)); // the admin may set it lower
        Assert.Equal(2, XtreamSources.Limit(5, account)); // never higher than the account allows
        Assert.Equal(3, XtreamSources.Limit(3, null));
        Assert.Null(XtreamSources.Limit(null, null));

        // ffmpeg quotes the URLs it opens: the password must not reach logs or the player.
        var redacted = LiveTvHttp.Redact("http://line.test:8080/live/jan/secret/101.ts: Server returned 403 Forbidden (access denied)");
        Assert.DoesNotContain("secret", redacted);
        Assert.StartsWith("http://line.test:8080/…", redacted);
        Assert.EndsWith("Server returned 403 Forbidden (access denied)", redacted);
        Assert.Equal("Opening 'https://cdn.test/…' failed", LiveTvHttp.Redact("Opening 'https://user:pw@cdn.test/a/b.m3u8?token=x' failed"));
    }
}
