using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Naming;

namespace StroopwafelCast.Core.Import;

/// <summary>A movie, show, episode or extra here, as the matcher needs it.</summary>
public sealed record LibraryEntry(
    Guid Id,
    ItemKind Kind,
    string Title,
    int? Year,
    int? TmdbId,
    string? ImdbId,
    int? TvdbId,
    Guid? SeriesId = null,
    int? Season = null,
    int? Episode = null,
    int? EpisodeEnd = null,
    string? FolderName = null,
    string? TmdbEpisodeGroupId = null,
    string? OriginalTitle = null,
    string? LocalTitle = null);

/// <summary>A file here: its full path (library folder + relative path) and size.</summary>
public sealed record LibraryFileEntry(Guid ItemId, string FullPath, long Size);

public enum MatchMethod
{
    None,
    File,
    Ids,
    Title,
}

/// <param name="Reason">Why nothing was matched, for the report.</param>
public sealed record WatchMatch(Guid? ItemId, ItemKind? Kind, MatchMethod Method, string? Reason)
{
    public static WatchMatch Unmatched(string reason) => new(null, null, MatchMethod.None, reason);
}

/// <summary>
/// Finds the item here for an item on another server (M11). First hit wins:
/// <list type="number">
/// <item>The file: the path's folder and file name (case and separators ignored) plus the size. Both servers usually
/// read the same disks under other mounts, and a file is exact even where metadata or episode order disagree.</item>
/// <item>Ids: movies by TMDB then IMDb id; shows by their folder name, then TMDB, TVDB, IMDb; episodes by their own
/// ids, else their show plus season and episode number, but only when the show here follows TMDB's default order.</item>
/// <item>Title and year, movies only, when exactly one movie has both.</item>
/// </list>
/// Targets are movies, shows and episodes; extras never get watch data.
/// </summary>
public sealed class WatchImportMatcher
{
    private readonly Dictionary<Guid, LibraryEntry> _items;
    private readonly Dictionary<(string Tail, long Size), List<Guid>> _files = [];
    private readonly Dictionary<int, List<Guid>> _moviesByTmdb = [];
    private readonly Dictionary<string, List<Guid>> _moviesByImdb = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string Title, int Year), List<Guid>> _moviesByTitle = [];
    private readonly Dictionary<int, List<Guid>> _seriesByTmdb = [];
    private readonly Dictionary<int, List<Guid>> _seriesByTvdb = [];
    private readonly Dictionary<string, List<Guid>> _seriesByImdb = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<Guid>> _seriesByFolder = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, List<Guid>> _episodesByTvdb = [];
    private readonly Dictionary<string, List<Guid>> _episodesByImdb = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(Guid Series, int Season), List<LibraryEntry>> _episodesBySeason = [];

    public WatchImportMatcher(IEnumerable<LibraryEntry> items, IEnumerable<LibraryFileEntry> files)
    {
        _items = items.ToDictionary(i => i.Id);
        foreach (var item in _items.Values)
        {
            switch (item.Kind)
            {
                case ItemKind.Movie:
                    if (item.TmdbId is { } tmdb) Add(_moviesByTmdb, tmdb, item.Id);
                    if (item.ImdbId is { Length: > 0 } imdb) Add(_moviesByImdb, imdb, item.Id);
                    if (item.Year is { } year)
                        foreach (var title in new[] { item.Title, item.OriginalTitle, item.LocalTitle }.OfType<string>()
                                     .Select(SearchText.Normalize).Where(t => t.Length > 0).Distinct())
                            Add(_moviesByTitle, (title, year), item.Id);
                    break;
                case ItemKind.Series:
                    if (item.TmdbId is { } seriesTmdb) Add(_seriesByTmdb, seriesTmdb, item.Id);
                    if (item.TvdbId is { } seriesTvdb) Add(_seriesByTvdb, seriesTvdb, item.Id);
                    if (item.ImdbId is { Length: > 0 } seriesImdb) Add(_seriesByImdb, seriesImdb, item.Id);
                    if (item.FolderName is { Length: > 0 } folder) Add(_seriesByFolder, folder, item.Id);
                    break;
                case ItemKind.Episode:
                    if (item.TvdbId is { } episodeTvdb) Add(_episodesByTvdb, episodeTvdb, item.Id);
                    if (item.ImdbId is { Length: > 0 } episodeImdb) Add(_episodesByImdb, episodeImdb, item.Id);
                    if (item is { SeriesId: { } series, Season: { } season, Episode: not null })
                    {
                        if (!_episodesBySeason.TryGetValue((series, season), out var list))
                            _episodesBySeason[(series, season)] = list = [];
                        list.Add(item);
                    }
                    break;
            }
        }

        foreach (var file in files)
            if (_items.ContainsKey(file.ItemId) && PathTail(file.FullPath) is { } tail)
                Add(_files, (tail, file.Size), file.ItemId);
    }

    /// <summary>The folder and file name, lower case with forward slashes: "skyfall (2012)/skyfall.mkv".</summary>
    public static string? PathTail(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var parts = path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 0 ? null : string.Join('/', parts[^Math.Min(2, parts.Length)..]).ToLowerInvariant();
    }

    /// <summary>The last segment of a path: a show's folder name.</summary>
    public static string? LastSegment(string? path) =>
        path?.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } parts ? parts[^1] : null;

    public WatchMatch Match(ImportItem item, IReadOnlyDictionary<string, ImportSeries> series) => item.Kind switch
    {
        ImportItemKind.Movie => MatchMovie(item),
        ImportItemKind.Episode => MatchEpisode(item, series),
        _ => MatchSeries(series.GetValueOrDefault(item.SourceId) ?? new ImportSeries(item.SourceId, item.Title, item.Year, item.Ids, item.Path)),
    };

    private WatchMatch MatchMovie(ImportItem item)
    {
        if (ByFile(item, out var byFile)) return byFile;

        if (item.Ids.TmdbId is { } tmdb && One(_moviesByTmdb, tmdb, out var id)) return Found(id, MatchMethod.Ids);
        if (item.Ids.ImdbId is { Length: > 0 } imdb && One(_moviesByImdb, imdb, out id)) return Found(id, MatchMethod.Ids);

        if (item.Year is { } year && SearchText.Normalize(item.Title) is { Length: > 0 } title
            && _moviesByTitle.TryGetValue((title, year), out var byTitle))
        {
            return byTitle.Count == 1
                ? Found(byTitle[0], MatchMethod.Title)
                : WatchMatch.Unmatched($"{byTitle.Count} movies here are called that");
        }

        return WatchMatch.Unmatched(NoFileReason(item, item.Ids.IsEmpty ? "and it has no ids" : "and no movie here has its ids"));
    }

    private WatchMatch MatchEpisode(ImportItem item, IReadOnlyDictionary<string, ImportSeries> series)
    {
        if (ByFile(item, out var byFile)) return byFile;

        if (item.Ids.TvdbId is { } tvdb && One(_episodesByTvdb, tvdb, out var id)) return Found(id, MatchMethod.Ids);
        if (item.Ids.ImdbId is { Length: > 0 } imdb && One(_episodesByImdb, imdb, out id)) return Found(id, MatchMethod.Ids);

        if (item.SeriesSourceId is null || !series.TryGetValue(item.SeriesSourceId, out var show))
            return WatchMatch.Unmatched(NoFileReason(item, "and its show is unknown"));
        var ours = MatchSeries(show);
        if (ours.ItemId is not { } seriesId)
            return WatchMatch.Unmatched(NoFileReason(item, $"and the show isn't here ({ours.Reason})"));
        if (_items[seriesId].TmdbEpisodeGroupId is not null)
            return WatchMatch.Unmatched(NoFileReason(item, "and the show here uses another episode order"));
        if (item is not { Season: { } season, Episode: { } number })
            return WatchMatch.Unmatched(NoFileReason(item, "and it has no season and episode number"));

        var candidates = _episodesBySeason.GetValueOrDefault((seriesId, season))?
            .Where(e => e.Episode == number || (e.Episode < number && e.EpisodeEnd >= number))
            .ToList() ?? [];
        return candidates.Count switch
        {
            1 => Found(candidates[0].Id, MatchMethod.Ids),
            0 => WatchMatch.Unmatched(NoFileReason(item, $"and the show here has no S{season:00}E{number:00}")),
            _ => WatchMatch.Unmatched($"{candidates.Count} episodes here are S{season:00}E{number:00}"),
        };
    }

    private WatchMatch MatchSeries(ImportSeries show)
    {
        if (LastSegment(show.Path) is { } folder && One(_seriesByFolder, folder, out var id)) return Found(id, MatchMethod.File);
        if (show.Ids.TmdbId is { } tmdb && One(_seriesByTmdb, tmdb, out id)) return Found(id, MatchMethod.Ids);
        if (show.Ids.TvdbId is { } tvdb && One(_seriesByTvdb, tvdb, out id)) return Found(id, MatchMethod.Ids);
        if (show.Ids.ImdbId is { Length: > 0 } imdb && One(_seriesByImdb, imdb, out id)) return Found(id, MatchMethod.Ids);
        return WatchMatch.Unmatched(show.Ids.IsEmpty ? "no show here has its folder, and it has no ids" : "no show here has its folder or ids");
    }

    /// <summary>The file pass. True when it decided: a match, or a file that's an extra here.</summary>
    private bool ByFile(ImportItem item, out WatchMatch match)
    {
        var ids = item.Files
            .Select(f => PathTail(f.Path) is { } tail && f.Size is { } size && _files.TryGetValue((tail, size), out var hits) ? hits : null)
            .OfType<List<Guid>>()
            .SelectMany(hits => hits)
            .Distinct()
            .ToList();
        if (ids.Count == 1)
        {
            var target = _items[ids[0]];
            match = target.Kind is ItemKind.Extra
                ? WatchMatch.Unmatched("the file is an extra here")
                : Found(target.Id, MatchMethod.File);
            return true;
        }
        match = null!;
        return false;
    }

    private static string NoFileReason(ImportItem item, string rest) =>
        item.Files.Count == 0 ? $"it has no file, {rest}" : $"no file here has its name and size, {rest}";

    private WatchMatch Found(Guid id, MatchMethod method) => new(id, _items[id].Kind, method, null);

    private static bool One<TKey>(Dictionary<TKey, List<Guid>> index, TKey key, out Guid id) where TKey : notnull
    {
        if (index.TryGetValue(key, out var hits) && hits.Count == 1)
        {
            id = hits[0];
            return true;
        }
        id = default;
        return false;
    }

    private static void Add<TKey>(Dictionary<TKey, List<Guid>> index, TKey key, Guid id) where TKey : notnull
    {
        if (!index.TryGetValue(key, out var list))
            index[key] = list = [];
        if (!list.Contains(id))
            list.Add(id);
    }
}
