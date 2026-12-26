using System.Net;
using Microsoft.Extensions.Options;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Music.Online;
using StroopwafelCast.Tests.Support;

namespace StroopwafelCast.Tests.Music;

/// <summary>MusicBrainz refuses many requests at busy times: the same request is tried again until it answers.</summary>
public sealed class MusicBrainzRetryTests
{
    private const string Found = """{"artists":[{"id":"11111111-1111-1111-1111-111111111111","name":"De Wafelbakkers"}]}""";

    private readonly FakeHttp _http = new();
    private readonly InstantTimeProvider _time = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private MusicInfoClients Clients()
    {
        var options = new StroopwafelCastOptions();
        options.MusicInfo.MusicBrainzUrl = "https://musicbrainz.test/ws/2/";
        options.MusicInfo.MusicBrainzPerSecond = 1000;
        return new MusicInfoClients(new FakeHttpClientFactory(_http), Options.Create(options), time: _time);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task A_refused_request_is_tried_again_until_it_answers(HttpStatusCode refusal)
    {
        var refusals = MusicInfoClients.MusicBrainzBackoff.Count;
        _http.Respond = (_, _) => Task.FromResult(_http.Requests.Count <= refusals ? FakeHttp.Status(refusal) : FakeHttp.Json(Found));

        var artists = await Clients().SearchArtistsAsync("De Wafelbakkers", Ct);

        Assert.Equal("De Wafelbakkers", Assert.Single(artists).Name);
        Assert.Equal(refusals + 1, _http.Requests.Count);
        Assert.Equal(MusicInfoClients.MusicBrainzBackoff, _time.Waits);
    }

    [Fact]
    public async Task Refused_every_time_it_gives_up()
    {
        _http.Respond = (_, _) => Task.FromResult(FakeHttp.Status(HttpStatusCode.ServiceUnavailable));

        var error = await Assert.ThrowsAsync<MusicInfoUnavailableException>(() => Clients().SearchArtistsAsync("De Wafelbakkers", Ct));

        Assert.Equal("MusicBrainz is too busy right now.", error.Message);
        Assert.Equal(MusicInfoClients.MusicBrainzBackoff.Count + 1, _http.Requests.Count);
    }

    [Fact]
    public async Task Other_errors_are_not_tried_again()
    {
        _http.Respond = (_, _) => Task.FromResult(FakeHttp.Status(HttpStatusCode.InternalServerError));

        await Assert.ThrowsAsync<MusicInfoUnavailableException>(() => Clients().SearchArtistsAsync("De Wafelbakkers", Ct));

        Assert.Single(_http.Requests);
    }
}
