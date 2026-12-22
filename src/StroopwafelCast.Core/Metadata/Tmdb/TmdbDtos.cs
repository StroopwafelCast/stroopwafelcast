using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace StroopwafelCast.Core.Metadata.Tmdb;

// The subset of TMDB v3 responses StroopwafelCast uses. Property names map through SnakeCaseLower; the ISO fields need explicit
// names because the naming policy doesn't split digits.

public sealed class TmdbResults<T>
{
    public List<T> Results { get; set; } = [];
}

public sealed class TmdbMovieResult
{
    public int Id { get; set; }
    public string? Title { get; set; }
    public string? OriginalTitle { get; set; }
    public DateOnly? ReleaseDate { get; set; }
    public string? Overview { get; set; }
    public string? PosterPath { get; set; }
    public double Popularity { get; set; }
}

public sealed class TmdbTvResult
{
    public int Id { get; set; }
    public string? Name { get; set; }
    public string? OriginalName { get; set; }
    public DateOnly? FirstAirDate { get; set; }
    public string? Overview { get; set; }
    public string? PosterPath { get; set; }
    public double Popularity { get; set; }
}

public sealed class TmdbFindResult
{
    public List<TmdbMovieResult> MovieResults { get; set; } = [];
    public List<TmdbTvResult> TvResults { get; set; } = [];
}

public sealed class TmdbNamed
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
}

public sealed class TmdbMovie
{
    public int Id { get; set; }
    public string? ImdbId { get; set; }
    public string? Title { get; set; }
    public string? OriginalTitle { get; set; }
    public string? OriginalLanguage { get; set; }
    public List<string> OriginCountry { get; set; } = [];
    public string? Overview { get; set; }
    public string? Tagline { get; set; }
    public DateOnly? ReleaseDate { get; set; }
    public int? Runtime { get; set; }
    public double VoteAverage { get; set; }
    public int VoteCount { get; set; }
    public string? Status { get; set; }
    public List<TmdbNamed> Genres { get; set; } = [];
    public List<TmdbNamed> ProductionCompanies { get; set; } = [];
    public string? PosterPath { get; set; }
    public string? BackdropPath { get; set; }
    public TmdbCredits? Credits { get; set; }
    public TmdbImages? Images { get; set; }
    public TmdbResults<TmdbCountryReleases>? ReleaseDates { get; set; }
    public TmdbExternalIds? ExternalIds { get; set; }
    public TmdbTranslations? Translations { get; set; }
    public TmdbCollectionRef? BelongsToCollection { get; set; }
}

/// <summary>The collection a movie is part of, as the movie lists it.</summary>
public sealed class TmdbCollectionRef
{
    public int Id { get; set; }
    public string? Name { get; set; }
    public string? PosterPath { get; set; }
    public string? BackdropPath { get; set; }
}

/// <summary>A collection with its films (<c>collection/{id}</c>) and its translations.</summary>
public sealed class TmdbCollection
{
    public int Id { get; set; }
    public string? Name { get; set; }
    public string? Overview { get; set; }
    public List<TmdbMovieResult> Parts { get; set; } = [];
    public TmdbTranslations? Translations { get; set; }
}

public sealed class TmdbTv
{
    public int Id { get; set; }
    public string? Name { get; set; }
    public string? OriginalName { get; set; }
    public string? OriginalLanguage { get; set; }
    public List<string> OriginCountry { get; set; } = [];
    public string? Overview { get; set; }
    public string? Tagline { get; set; }
    public DateOnly? FirstAirDate { get; set; }
    public DateOnly? LastAirDate { get; set; }
    public string? Status { get; set; }
    public double VoteAverage { get; set; }
    public int VoteCount { get; set; }
    public List<int> EpisodeRunTime { get; set; } = [];
    public List<TmdbNamed> Genres { get; set; } = [];
    public List<TmdbNamed> Networks { get; set; } = [];
    public List<TmdbPersonRef> CreatedBy { get; set; } = [];
    public string? PosterPath { get; set; }
    public string? BackdropPath { get; set; }
    public List<TmdbSeasonSummary> Seasons { get; set; } = [];
    public TmdbAggregateCredits? AggregateCredits { get; set; }
    public TmdbImages? Images { get; set; }
    public TmdbResults<TmdbContentRating>? ContentRatings { get; set; }
    public TmdbExternalIds? ExternalIds { get; set; }
    public TmdbTranslations? Translations { get; set; }

    /// <summary>Everything not mapped above, including the <c>season/N</c> appends.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }

    /// <summary>Season details by number, filled in by <see cref="TmdbClient"/> from the appends.</summary>
    [JsonIgnore]
    public Dictionary<int, TmdbSeason> SeasonDetails { get; set; } = [];
}

public sealed class TmdbSeasonSummary
{
    public int SeasonNumber { get; set; }
    public string? Name { get; set; }
    public int EpisodeCount { get; set; }
}

public sealed class TmdbSeason
{
    public int SeasonNumber { get; set; }
    public string? Name { get; set; }
    public string? Overview { get; set; }
    public DateOnly? AirDate { get; set; }
    public string? PosterPath { get; set; }
    public List<TmdbEpisode> Episodes { get; set; } = [];
}

public sealed class TmdbEpisode
{
    /// <summary>Position inside an episode group (0-based); not set on normal seasons.</summary>
    public int? Order { get; set; }

    public int SeasonNumber { get; set; }
    public int EpisodeNumber { get; set; }
    public string? Name { get; set; }
    public string? Overview { get; set; }
    public DateOnly? AirDate { get; set; }
    public int? Runtime { get; set; }
    public double VoteAverage { get; set; }
    public int VoteCount { get; set; }
    public string? StillPath { get; set; }
}

/// <summary>An alternative episode order of a show (TMDB "episode group"): DVD, absolute, production, ...</summary>
public sealed class TmdbEpisodeGroupSummary
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Description { get; set; }

    /// <summary>1 original air date, 2 absolute, 3 DVD, 4 digital, 5 story arc, 6 production, 7 TV.</summary>
    public int Type { get; set; }

    public int GroupCount { get; set; }
    public int EpisodeCount { get; set; }
}

public sealed class TmdbEpisodeGroup
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public int Type { get; set; }
    public List<TmdbEpisodeGroupPart> Groups { get; set; } = [];
}

/// <summary>One "season" of an episode group, in <see cref="Order"/>; its episodes in their own order.</summary>
public sealed class TmdbEpisodeGroupPart
{
    public string Name { get; set; } = "";
    public int Order { get; set; }
    public List<TmdbEpisode> Episodes { get; set; } = [];
}

public sealed class TmdbPersonRef
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string? ProfilePath { get; set; }
}

public sealed class TmdbPerson
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string? Biography { get; set; }
    public DateOnly? Birthday { get; set; }
    public DateOnly? Deathday { get; set; }
    public string? PlaceOfBirth { get; set; }
    public string? ProfilePath { get; set; }
    public string? ImdbId { get; set; }
    public TmdbTranslations? Translations { get; set; }
}

public sealed class TmdbCredits
{
    public List<TmdbCast> Cast { get; set; } = [];
    public List<TmdbCrew> Crew { get; set; } = [];
}

public sealed class TmdbCast
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string? Character { get; set; }
    public int Order { get; set; }
    public string? ProfilePath { get; set; }
}

public sealed class TmdbCrew
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string? Department { get; set; }
    public string? Job { get; set; }
    public string? ProfilePath { get; set; }
}

public sealed class TmdbAggregateCredits
{
    public List<TmdbAggregateCast> Cast { get; set; } = [];
    public List<TmdbAggregateCrew> Crew { get; set; } = [];
}

public sealed class TmdbAggregateCast
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string? ProfilePath { get; set; }
    public int Order { get; set; }
    public int TotalEpisodeCount { get; set; }
    public List<TmdbRole> Roles { get; set; } = [];
}

public sealed class TmdbRole
{
    public string? Character { get; set; }
    public int EpisodeCount { get; set; }
}

public sealed class TmdbAggregateCrew
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string? ProfilePath { get; set; }
    public string? Department { get; set; }
    public int TotalEpisodeCount { get; set; }
    public List<TmdbJob> Jobs { get; set; } = [];
}

public sealed class TmdbJob
{
    public string? Job { get; set; }
    public int EpisodeCount { get; set; }
}

public sealed class TmdbImages
{
    public List<TmdbImage> Posters { get; set; } = [];
    public List<TmdbImage> Backdrops { get; set; } = [];
    public List<TmdbImage> Logos { get; set; } = [];
}

public sealed class TmdbImage
{
    public string FilePath { get; set; } = "";

    [JsonPropertyName("iso_639_1")]
    public string? Language { get; set; }

    public int Width { get; set; }
    public int Height { get; set; }
    public double VoteAverage { get; set; }
    public int VoteCount { get; set; }
}

public sealed class TmdbCountryReleases
{
    [JsonPropertyName("iso_3166_1")]
    public string Country { get; set; } = "";

    public List<TmdbReleaseDate> ReleaseDates { get; set; } = [];
}

public sealed class TmdbReleaseDate
{
    public string? Certification { get; set; }

    /// <summary>1 premiere, 2 limited theatrical, 3 theatrical, 4 digital, 5 physical, 6 TV.</summary>
    public int Type { get; set; }
}

public sealed class TmdbContentRating
{
    [JsonPropertyName("iso_3166_1")]
    public string Country { get; set; } = "";

    public string? Rating { get; set; }
}

public sealed class TmdbExternalIds
{
    public string? ImdbId { get; set; }
    public int? TvdbId { get; set; }
}

public sealed class TmdbTranslations
{
    public List<TmdbTranslation> Translations { get; set; } = [];
}

public sealed class TmdbTranslation
{
    [JsonPropertyName("iso_3166_1")]
    public string Country { get; set; } = "";

    [JsonPropertyName("iso_639_1")]
    public string Language { get; set; } = "";

    public TmdbTranslationData Data { get; set; } = new();
}

public sealed class TmdbTranslationData
{
    /// <summary>Movies.</summary>
    public string? Title { get; set; }

    /// <summary>Series.</summary>
    public string? Name { get; set; }

    public string? Overview { get; set; }
    public string? Tagline { get; set; }

    /// <summary>People.</summary>
    public string? Biography { get; set; }
}

/// <summary>TMDB sends <c>""</c> for unknown dates; that reads as null instead of throwing.</summary>
public sealed class LenientDateOnlyConverter : JsonConverter<DateOnly?>
{
    public override DateOnly? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String) return null;
        var text = reader.GetString();
        if (string.IsNullOrWhiteSpace(text) || text.Length < 10) return null;
        return DateOnly.TryParseExact(text.AsSpan(0, 10), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : null;
    }

    public override void Write(Utf8JsonWriter writer, DateOnly? value, JsonSerializerOptions options)
    {
        if (value is { } d) writer.WriteStringValue(d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        else writer.WriteNullValue();
    }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    NumberHandling = JsonNumberHandling.AllowReadingFromString,
    Converters = [typeof(LenientDateOnlyConverter)])]
[JsonSerializable(typeof(TmdbResults<TmdbMovieResult>))]
[JsonSerializable(typeof(TmdbResults<TmdbTvResult>))]
[JsonSerializable(typeof(TmdbFindResult))]
[JsonSerializable(typeof(TmdbMovie))]
[JsonSerializable(typeof(TmdbTv))]
[JsonSerializable(typeof(TmdbSeason))]
[JsonSerializable(typeof(TmdbResults<TmdbEpisodeGroupSummary>))]
[JsonSerializable(typeof(TmdbEpisodeGroup))]
[JsonSerializable(typeof(TmdbPerson))]
[JsonSerializable(typeof(TmdbCollection))]
internal sealed partial class TmdbJsonContext : JsonSerializerContext;
