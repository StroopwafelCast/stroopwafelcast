using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Metadata.Tmdb;
using StroopwafelCast.Core.Naming;
using StroopwafelCast.Core.Scanning;

namespace StroopwafelCast.Core.Metadata;

/// <summary>Item fields from a TMDB movie or series, in the library language with English for anything missing.</summary>
public sealed record MappedItem(
    string Title,
    string? OriginalTitle,
    string? Overview,
    string? Tagline,
    int? Year,
    DateOnly? PremiereDate,
    DateOnly? EndDate,
    string? Status,
    long? RuntimeTicks,
    double? CommunityRating,
    string? OfficialRating,
    List<string> Genres,
    List<string> Studios,
    string? ImdbId,
    int? TvdbId,
    List<MappedCredit> Credits,
    List<MappedImage> Images,
    MappedCollection? Collection = null);

/// <summary>The TMDB collection a movie belongs to, with its poster and backdrop paths.</summary>
public sealed record MappedCollection(int TmdbId, string Name, string? PosterPath, string? BackdropPath);

public sealed record MappedCredit(int TmdbId, string Name, string? ProfilePath, CreditKind Kind, string? Role, int Order);

public sealed record MappedImage(ArtKind Kind, string Path, string? Language, int Width, int Height);

public sealed record MappedSeason(string? Title, string? Overview, DateOnly? AirDate, MappedImage? Poster);

/// <summary>An episode's fields. Title is null when TMDB only has a placeholder ("Aflevering 3") in both languages.</summary>
public sealed record MappedEpisode(string? Title, string? Overview, DateOnly? AirDate, long? RuntimeTicks, double? CommunityRating, MappedImage? Still);

/// <summary>Pure mapping from TMDB responses to StroopwafelCast fields. No I/O, so it's tested with recorded responses.</summary>
public static class TmdbMapper
{
    public const int MaxCast = 30;
    public const int MaxWriters = 5;

    public static MappedItem Movie(TmdbMovie m, string language)
    {
        var (lang, region) = Split(language);
        var own = Translation(m.Translations, lang, region);
        var english = Translation(m.Translations, "en", "US");
        // A film made in the library's language keeps its own title ("Brief voor de koning", not "The Letter for the King").
        var title = FirstNonEmpty(own?.Data.Title, m.OriginalLanguage == lang ? m.OriginalTitle : null, lang == "en" ? m.Title : null,
            english?.Data.Title, m.Title, m.OriginalTitle) ?? "";
        return new MappedItem(
            title,
            m.OriginalTitle,
            FirstNonEmpty(own?.Data.Overview, m.Overview, english?.Data.Overview),
            FirstNonEmpty(own?.Data.Tagline, m.Tagline, english?.Data.Tagline),
            m.ReleaseDate?.Year,
            m.ReleaseDate,
            null,
            m.Status,
            m.Runtime is > 0 ? TimeSpan.FromMinutes(m.Runtime.Value).Ticks : null,
            Rating(m.VoteAverage, m.VoteCount),
            MovieCertification(m, region),
            m.Genres.Select(g => g.Name).Where(n => n.Length > 0).ToList(),
            m.ProductionCompanies.Select(c => c.Name).Where(n => n.Length > 0).Take(3).ToList(),
            m.ExternalIds?.ImdbId ?? m.ImdbId,
            null,
            MovieCredits(m.Credits),
            Images(m.Images, lang, m.PosterPath, m.BackdropPath),
            m.BelongsToCollection is { Id: > 0, Name: { Length: > 0 } name } c
                ? new MappedCollection(c.Id, name, c.PosterPath, c.BackdropPath)
                : null);
    }

    /// <summary>A collection's overview in the library language (same region first), else TMDB's, else the English one.</summary>
    public static string? CollectionOverview(TmdbCollection c, string language)
    {
        var (lang, region) = Split(language);
        return FirstNonEmpty(Translation(c.Translations, lang, region)?.Data.Overview, c.Overview,
            Translation(c.Translations, "en", "US")?.Data.Overview);
    }

    public static MappedItem Series(TmdbTv t, string language)
    {
        var (lang, region) = Split(language);
        var own = Translation(t.Translations, lang, region);
        var english = Translation(t.Translations, "en", "US");
        var title = FirstNonEmpty(own?.Data.Name, t.OriginalLanguage == lang ? t.OriginalName : null, lang == "en" ? t.Name : null,
            english?.Data.Name, t.Name, t.OriginalName) ?? "";
        var ended = t.Status is "Ended" or "Canceled";
        var runtime = t.EpisodeRunTime.FirstOrDefault(r => r > 0);
        return new MappedItem(
            title,
            t.OriginalName,
            FirstNonEmpty(own?.Data.Overview, t.Overview, english?.Data.Overview),
            FirstNonEmpty(own?.Data.Tagline, t.Tagline, english?.Data.Tagline),
            t.FirstAirDate?.Year,
            t.FirstAirDate,
            ended ? t.LastAirDate : null,
            t.Status,
            runtime > 0 ? TimeSpan.FromMinutes(runtime).Ticks : null,
            Rating(t.VoteAverage, t.VoteCount),
            ContentRating(t.ContentRatings, region, t.OriginCountry),
            t.Genres.Select(g => g.Name).Where(n => n.Length > 0).ToList(),
            t.Networks.Select(n => n.Name).Where(n => n.Length > 0).Take(3).ToList(),
            t.ExternalIds?.ImdbId,
            t.ExternalIds?.TvdbId,
            SeriesCredits(t),
            Images(t.Images, lang, t.PosterPath, t.BackdropPath));
    }

    public static MappedSeason Season(TmdbSeason s, int number) => new(
        FirstNonEmpty(s.Name) ?? (number == 0 ? "Specials" : $"Season {number}"),
        FirstNonEmpty(s.Overview),
        s.AirDate,
        s.PosterPath is { Length: > 0 } p ? new MappedImage(ArtKind.Primary, p, null, 0, 0) : null);

    /// <summary>
    /// The episode (or episode range of a multi-episode file) from a season in the library language, with the English
    /// season as the fallback for placeholder names and empty overviews. Null when TMDB doesn't list the episode.
    /// </summary>
    public static MappedEpisode? Episode(TmdbSeason season, TmdbSeason? english, int episode, int? episodeEnd)
    {
        var last = episodeEnd is { } end && end > episode ? end : episode;
        var parts = Enumerable.Range(episode, last - episode + 1)
            .Select(n => season.Episodes.FirstOrDefault(e => e.EpisodeNumber == n))
            .ToList();
        if (parts[0] is not { } first) return null;
        var found = parts.OfType<TmdbEpisode>().ToList();

        string? NameOf(TmdbEpisode e)
        {
            if (!EpisodeTitles.IsPlaceholder(e.Name)) return e.Name!.Trim();
            var en = english?.Episodes.FirstOrDefault(x => x.EpisodeNumber == e.EpisodeNumber)?.Name;
            return EpisodeTitles.IsPlaceholder(en) ? null : en!.Trim();
        }

        var names = found.Select(NameOf).ToList();
        var title = names.All(n => n is not null) ? string.Join(" / ", names.Distinct()) : null;
        var overview = FirstNonEmpty(first.Overview, english?.Episodes.FirstOrDefault(x => x.EpisodeNumber == first.EpisodeNumber)?.Overview);
        var runtime = found.Sum(e => e.Runtime ?? 0);
        return new MappedEpisode(
            title,
            overview,
            first.AirDate,
            runtime > 0 ? TimeSpan.FromMinutes(runtime).Ticks : null,
            Rating(first.VoteAverage, first.VoteCount),
            first.StillPath is { Length: > 0 } still ? new MappedImage(ArtKind.Primary, still, null, 0, 0) : null);
    }

    /// <summary>Whether the English season is worth one extra call: a placeholder name or an empty overview.</summary>
    public static bool NeedsEnglish(TmdbSeason season) =>
        season.Episodes.Any(e => EpisodeTitles.IsPlaceholder(e.Name) || string.IsNullOrWhiteSpace(e.Overview));

    // ---- Helpers ------------------------------------------------------------------------------

    public static (string Language, string? Region) Split(string language)
    {
        var parts = language.Split('-', 2);
        return (parts[0].ToLowerInvariant(), parts.Length > 1 ? parts[1].ToUpperInvariant() : null);
    }

    private static TmdbTranslation? Translation(TmdbTranslations? translations, string lang, string? region)
    {
        var all = translations?.Translations.Where(t => t.Language == lang).ToList();
        if (all is null || all.Count == 0) return null;
        return all.FirstOrDefault(t => t.Country == region) ?? all[0];
    }

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();

    private static double? Rating(double average, int votes) => votes > 0 && average > 0 ? Math.Round(average, 1) : null;

    private static string? MovieCertification(TmdbMovie m, string? region) =>
        BestRating((m.ReleaseDates?.Results ?? []).Select(r => (r.Country, r.ReleaseDates
            .Where(d => !string.IsNullOrWhiteSpace(d.Certification)).OrderBy(d => d.Type == 3 ? 0 : 1).ThenBy(d => d.Type)
            .Select(d => d.Certification).FirstOrDefault())), region, m.OriginCountry);

    private static string? ContentRating(TmdbResults<TmdbContentRating>? ratings, string? region, List<string> origin) =>
        BestRating((ratings?.Results ?? []).Select(r => (r.Country, r.Rating)), region, origin);

    /// <summary>
    /// The library's country's rating, else the American one, else the title's own country's, else the strictest of the
    /// others: the first that stands for an age. One from another country than the first two says which ("NL:AL"),
    /// because the same letters mean other things elsewhere. With no age anywhere ("NR"): the first two as they are.
    /// </summary>
    private static string? BestRating(IEnumerable<(string Country, string? Rating)> ratings, string? region, List<string> origin)
    {
        var all = ratings.Where(r => !string.IsNullOrWhiteSpace(r.Rating))
            .Select(r => (r.Country, Text: r.Rating!.Trim(), Age: AgeRatings.MinAge(r.Rating, r.Country))).ToList();
        var near = all.Where(r => r.Country == region).Concat(all.Where(r => r.Country == "US")).ToList();
        if (near.FirstOrDefault(r => r.Age is not null).Text is { } known) return known;
        var far = origin.SelectMany(c => all.Where(r => r.Country == c)).Concat(all.OrderByDescending(r => r.Age).ThenBy(r => r.Country, StringComparer.Ordinal))
            .FirstOrDefault(r => r.Age is not null);
        return far.Text is not null ? $"{far.Country}:{far.Text}" : near.FirstOrDefault().Text;
    }

    private static List<MappedCredit> MovieCredits(TmdbCredits? credits)
    {
        var result = new List<MappedCredit>();
        if (credits is null) return result;
        foreach (var group in credits.Cast.OrderBy(c => c.Order).GroupBy(c => c.Id).Take(MaxCast))
        {
            var first = group.First();
            var roles = group.Select(c => c.Character?.Trim()).Where(c => !string.IsNullOrEmpty(c)).Distinct();
            result.Add(new MappedCredit(first.Id, first.Name, first.ProfilePath, CreditKind.Actor, Join(roles), result.Count));
        }
        foreach (var director in credits.Crew.Where(c => c.Job == "Director").DistinctBy(c => c.Id))
            result.Add(new MappedCredit(director.Id, director.Name, director.ProfilePath, CreditKind.Director, "Director", result.Count));
        foreach (var group in credits.Crew.Where(c => c.Department == "Writing").GroupBy(c => c.Id).Take(MaxWriters))
        {
            var first = group.First();
            result.Add(new MappedCredit(first.Id, first.Name, first.ProfilePath, CreditKind.Writer, Join(group.Select(c => c.Job)), result.Count));
        }
        return result;
    }

    private static List<MappedCredit> SeriesCredits(TmdbTv t)
    {
        var result = new List<MappedCredit>();
        foreach (var cast in (t.AggregateCredits?.Cast ?? []).OrderBy(c => c.Order).DistinctBy(c => c.Id).Take(MaxCast))
        {
            var roles = cast.Roles.OrderByDescending(r => r.EpisodeCount).Select(r => r.Character?.Trim()).Where(c => !string.IsNullOrEmpty(c)).Distinct().Take(3);
            result.Add(new MappedCredit(cast.Id, cast.Name, cast.ProfilePath, CreditKind.Actor, Join(roles), result.Count));
        }
        foreach (var creator in t.CreatedBy.DistinctBy(c => c.Id))
            result.Add(new MappedCredit(creator.Id, creator.Name, creator.ProfilePath, CreditKind.Creator, "Creator", result.Count));
        return result;
    }

    private static string? Join(IEnumerable<string?> parts)
    {
        var list = parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!).Distinct().ToList();
        return list.Count == 0 ? null : string.Join(" / ", list);
    }

    /// <summary>
    /// One image per kind. Posters: the library language, then English, then textless, then by votes. Backdrops:
    /// textless first. Logos: PNG only (TMDB doesn't resize SVG, and it can't be decoded here), language then English.
    /// </summary>
    private static List<MappedImage> Images(TmdbImages? images, string lang, string? posterPath, string? backdropPath)
    {
        var result = new List<MappedImage>();
        int Rank(string? imageLang, params string?[] order)
        {
            var i = Array.IndexOf(order, imageLang);
            return i < 0 ? order.Length : i;
        }
        IEnumerable<TmdbImage> Sorted(IEnumerable<TmdbImage> list, params string?[] order) =>
            list.OrderBy(i => Rank(i.Language, order)).ThenByDescending(i => i.VoteAverage).ThenByDescending(i => i.VoteCount);

        var poster = images is null ? null : Sorted(images.Posters, lang, "en", null).FirstOrDefault();
        if (poster is not null) result.Add(new MappedImage(ArtKind.Primary, poster.FilePath, poster.Language, poster.Width, poster.Height));
        else if (!string.IsNullOrEmpty(posterPath)) result.Add(new MappedImage(ArtKind.Primary, posterPath, null, 0, 0));

        var backdrop = images is null ? null : Sorted(images.Backdrops, null, lang, "en").FirstOrDefault();
        if (backdrop is not null) result.Add(new MappedImage(ArtKind.Backdrop, backdrop.FilePath, backdrop.Language, backdrop.Width, backdrop.Height));
        else if (!string.IsNullOrEmpty(backdropPath)) result.Add(new MappedImage(ArtKind.Backdrop, backdropPath, null, 0, 0));

        var logo = images is null ? null
            : Sorted(images.Logos.Where(l => l.FilePath.EndsWith(".png", StringComparison.OrdinalIgnoreCase)), lang, "en", null).FirstOrDefault();
        if (logo is not null) result.Add(new MappedImage(ArtKind.Logo, logo.FilePath, logo.Language, logo.Width, logo.Height));
        return result;
    }
}
