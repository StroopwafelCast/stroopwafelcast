using StroopwafelCast.Core.Metadata;
using StroopwafelCast.Core.Metadata.Tmdb;

namespace StroopwafelCast.Tests.Metadata;

/// <summary>Which country's rating a film or show from TMDB gets.</summary>
public sealed class RatingChoiceTests
{
    [Theory]
    [InlineData("US:PG NL:12 DE:6", "NL", "PG")]
    [InlineData("NL:12 DE:16", "NL", "NL:12")]
    [InlineData("US:NR NL:AL DE:16", "NL", "NL:AL")]
    [InlineData("DE:6 FR:12 AU:MA", "NL", "AU:MA")]
    [InlineData("US:NR", "NL", "NR")]
    [InlineData("", "NL", null)]
    public void A_film_and_a_show_take_the_nearest_rating_with_an_age(string ratings, string origin, string? expected)
    {
        var all = ratings.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(r => r.Split(':')).ToList();
        var film = new TmdbMovie
        {
            Title = "Film", OriginCountry = [origin],
            ReleaseDates = new() { Results = all.Select(r => new TmdbCountryReleases { Country = r[0], ReleaseDates = [new() { Type = 3, Certification = r[1] }] }).ToList() },
        };
        var show = new TmdbTv
        {
            Name = "Serie", OriginCountry = [origin],
            ContentRatings = new() { Results = all.Select(r => new TmdbContentRating { Country = r[0], Rating = r[1] }).ToList() },
        };
        Assert.Equal(expected, TmdbMapper.Movie(film, "en-US").OfficialRating);
        Assert.Equal(expected, TmdbMapper.Series(show, "en-US").OfficialRating);
    }

    [Theory]
    [InlineData("NL:AL", "AL")]
    [InlineData("PG-13", "PG-13")]
    [InlineData("US:R / NL:12", "US:R / NL:12")]
    [InlineData(null, null)]
    public void People_see_a_rating_without_its_country(string? rating, string? shown) => Assert.Equal(shown, AgeRatings.Display(rating));
}
