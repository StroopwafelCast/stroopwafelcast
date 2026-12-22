using StroopwafelCast.Core.Metadata;

namespace StroopwafelCast.Tests.Metadata;

public sealed class AgeRatingsTests
{
    [Theory]
    [InlineData("PG-13", "US", 13)]
    [InlineData("pg-13", null, 13)]
    [InlineData("R", "US", 17)]
    [InlineData("TV-Y7", "US", 7)]
    [InlineData("TV-14", "NL", 14)] // no rating of its own country: TMDB's American one
    [InlineData("AL", "NL", 0)]
    [InlineData("12", "NL", 12)]
    [InlineData("PG", "GB", 8)]
    [InlineData("12A", "GB", 12)]
    [InlineData("FSK 16", "DE", 16)]
    [InlineData("M/12", "PT", 12)]
    [InlineData("K-7", "FI", 7)]
    [InlineData("MA15+", "AU", 15)]
    [InlineData("R", "AU", 18)]
    [InlineData("A", "IN", 18)] // the same letter: adults here, everyone in Denmark
    [InlineData("A", "DK", 0)]
    [InlineData("19", "KR", 18)]
    [InlineData("Rated PG-13 for 20 made-up reasons", "US", 13)]
    [InlineData("US:R / NL:12", "NL", 12)]
    [InlineData("US:R / NL:12", "DE", 17)]
    [InlineData("DE:FSK 6", "US", 6)]
    [InlineData("NR", "US", null)]
    [InlineData("Not Rated", "US", null)]
    [InlineData("Unknown 1987", "US", null)]
    [InlineData("", "US", null)]
    [InlineData(null, "US", null)]
    public void A_rating_stands_for_a_minimum_age(string? rating, string? country, int? age) =>
        Assert.Equal(age, AgeRatings.MinAge(rating, country));
}
