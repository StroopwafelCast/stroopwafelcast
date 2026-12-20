using System.Text.RegularExpressions;
using StroopwafelCast.Api.Infrastructure;

namespace StroopwafelCast.Tests.Infrastructure;

public sealed class ServerFeaturesTests
{
    [Fact]
    public void Names_are_kebab_case_and_listed_once()
    {
        Assert.NotEmpty(ServerFeatures.All);
        Assert.All(ServerFeatures.All, name => Assert.Matches(new Regex("^[a-z0-9]+(-[a-z0-9]+)*$"), name));
        Assert.Equal(ServerFeatures.All.Count, ServerFeatures.All.Distinct().Count());
    }

    [Fact]
    public void Sign_in_codes_are_listed()
    {
        Assert.Contains("sign-in-codes", ServerFeatures.All);
    }

    [Fact]
    public void Downloads_are_listed()
    {
        Assert.Contains("downloads", ServerFeatures.All);
    }

    [Fact]
    public void Dvd_downloads_are_listed()
    {
        Assert.Contains("dvd-downloads", ServerFeatures.All);
    }

    [Fact]
    public void Picture_subtitles_are_listed()
    {
        Assert.Contains("picture-subtitles", ServerFeatures.All);
    }
    [Fact]
    public void Hls_streams_are_listed()
    {
        Assert.Contains("hls-streams", ServerFeatures.All);
        Assert.Contains("picture-area", ServerFeatures.All);
    }
}
