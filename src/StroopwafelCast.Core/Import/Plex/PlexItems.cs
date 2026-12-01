using System.Globalization;
using StroopwafelCast.Core.Naming;

namespace StroopwafelCast.Core.Import.Plex;

/// <summary>
/// Plex's items as the import's source-neutral ones (pure). Plex has no favourites: with the option on, a rating of
/// 4 stars or more (<c>userRating</c> ≥ 8 out of 10) counts as one.
/// </summary>
public static class PlexItems
{
    public const double FavoriteRating = 8;

    public static ImportItem? ToItem(PlexMetadata m, bool ratingFavorites)
    {
        if (string.IsNullOrEmpty(m.RatingKey)) return null;
        ImportItemKind? kind = m.Type switch
        {
            "movie" => ImportItemKind.Movie,
            "episode" => ImportItemKind.Episode,
            "show" => ImportItemKind.Series,
            _ => null,
        };
        if (kind is null) return null;

        var data = new WatchData(
            m.ViewCount > 0,
            Math.Max(0, m.ViewCount ?? 0),
            m.LastViewedAt is > 0 and var at ? DateTime.UnixEpoch.AddSeconds(at) : null,
            Math.Max(0, m.ViewOffset ?? 0) * TimeSpan.TicksPerMillisecond,
            ratingFavorites && m.UserRating >= FavoriteRating);
        var files = (m.Media ?? [])
            .SelectMany(media => media.Part ?? [])
            .Where(p => !string.IsNullOrEmpty(p.File))
            .Select(p => new ImportFile(p.File!, p.Size))
            .ToList();

        return new ImportItem(
            kind.Value,
            m.RatingKey,
            m.Title ?? "",
            m.Year,
            PlexGuids.Parse(m.Guid, m.Guids?.Select(g => g.Id), kind == ImportItemKind.Episode),
            kind == ImportItemKind.Series ? [] : files,
            data,
            m.GrandparentRatingKey,
            m.GrandparentTitle,
            m.ParentIndex,
            m.Index,
            kind == ImportItemKind.Series ? m.Location?.FirstOrDefault()?.Path : files.FirstOrDefault()?.Path);
    }

    /// <summary>What's worth importing: played, half-watched, or (shows only by this) a favourite.</summary>
    public static bool HasWatchData(ImportItem item) =>
        item.Data.IsFavorite || (item.Kind != ImportItemKind.Series && (item.Data.Played || item.Data.PositionTicks > 0));

    public static ImportSeries ToSeries(PlexMetadata m) => new(
        m.RatingKey ?? "",
        m.Title ?? "",
        m.Year,
        PlexGuids.Parse(m.Guid, m.Guids?.Select(g => g.Id), episode: false),
        m.Location?.FirstOrDefault()?.Path);
}

/// <summary>
/// Plex's ids: the new agents' <c>Guid</c> list (<c>imdb://tt0137523</c>, <c>tmdb://550</c>, <c>tvdb://81189</c>) and
/// the legacy agents' <c>guid</c> (<c>com.plexapp.agents.imdb://tt0137523?lang=en</c>, <c>…themoviedb://550</c>,
/// <c>…thetvdb://81189</c>). A legacy episode guid (<c>…thetvdb://81189/1/1</c>) is its show's id plus the numbers,
/// never the episode's own, so it's left out; <c>plex://</c>, <c>local://</c> and the like say nothing here.
/// </summary>
public static class PlexGuids
{
    public static ProviderIds Parse(string? guid, IEnumerable<string?>? guids, bool episode)
    {
        var ids = ProviderIds.None;
        foreach (var id in guids ?? [])
            ids = ids.Or(One(id, legacy: false, episode));
        return ids.Or(One(guid, legacy: true, episode));
    }

    private static ProviderIds? One(string? value, bool legacy, bool episode)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var split = value.IndexOf("://", StringComparison.Ordinal);
        if (split <= 0) return null;
        var scheme = value[..split].ToLowerInvariant();
        var rest = value[(split + 3)..];
        var query = rest.IndexOf('?');
        if (query >= 0) rest = rest[..query];
        if (rest.Contains('/'))
        {
            if (episode && legacy) return null; // the show's id and the episode's numbers
            rest = rest[..rest.IndexOf('/')];
        }

        if (legacy)
        {
            if (!scheme.StartsWith("com.plexapp.agents.", StringComparison.Ordinal)) return null;
            scheme = scheme["com.plexapp.agents.".Length..];
        }
        return scheme switch
        {
            "imdb" when rest.StartsWith("tt", StringComparison.OrdinalIgnoreCase) => new ProviderIds(ImdbId: rest),
            "tmdb" or "themoviedb" when Int(rest) is { } tmdb => new ProviderIds(TmdbId: tmdb),
            "tvdb" or "thetvdb" when Int(rest) is { } tvdb => new ProviderIds(TvdbId: tvdb),
            _ => null,
        };
    }

    private static int? Int(string s) => int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : null;
}
