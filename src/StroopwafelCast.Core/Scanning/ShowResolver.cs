using System.Globalization;
using System.Text.RegularExpressions;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Naming;
using StroopwafelCast.Core.Nfo;

namespace StroopwafelCast.Core.Scanning;

/// <summary>
/// Turns a series folder into a series with seasons and episodes. Extras folders are recognised first, so
/// "Featurettes/Season 2/…" stays an extra. Only direct children of the series folder can be season folders; anything
/// deeper inherits its parent's season. Numbers from an episode NFO win, then the file name, then the folder.
/// </summary>
public static partial class ShowResolver
{
    public static List<TopLevelResult> ResolveRoot(FsDir root, NfoSource readNfo)
    {
        var results = new List<TopLevelResult>();
        foreach (var file in root.Files.Where(f => f.IsVideo))
        {
            var loose = new TopLevelResult(file.RelativePath);
            loose.Issues.Add(new(ScanIssueKind.Unparsed, file.RelativePath, "Episode file directly in the library folder; put it in a folder named after the show."));
            results.Add(loose);
        }
        foreach (var dir in root.Dirs.Where(d => !NamingRules.SidecarFolders.Contains(d.Name)))
            results.Add(ResolveEntry(dir, readNfo));
        return results;
    }

    public static TopLevelResult ResolveEntry(FsDir dir, NfoSource readNfo)
    {
        var result = new TopLevelResult(dir.RelativePath);
        var nfo = dir.FindFile("tvshow.nfo") is { } nfoFile ? readNfo(nfoFile) : null;
        var parsed = NameParser.Parse(dir.Name);

        var series = new ResolvedSeries
        {
            FolderPath = dir.RelativePath,
            Title = nfo?.Title ?? parsed.Title,
            Year = nfo?.Year ?? parsed.Year ?? YearFromEpisodeNames(dir, parsed.Title),
            Ids = (nfo?.Ids ?? ProviderIds.None).Or(parsed.Ids),
            Nfo = nfo,
            ResolvedBy = nfo?.Title is not null ? "nfo" : "folder",
            Art = ArtFinder.ForItemFolder(dir),
        };

        var walker = new Walker(series, parsed.Title, readNfo, result);
        walker.Walk(dir, depth: 0, folderSeason: null, extraType: null);

        foreach (var (number, art) in ArtFinder.SeasonArtInSeriesFolder(dir))
        {
            if (series.Seasons.TryGetValue(number, out var season))
                season.Art.AddRange(art);
        }

        // A season exists when it has episodes or extras; empty season folders are dropped.
        foreach (var number in series.Seasons.Keys.ToList())
        {
            if (!series.Episodes.Any(e => e.Season == number) && !series.Extras.Any(x => x.SeasonNumber == number))
                series.Seasons.Remove(number);
        }

        foreach (var group in series.Episodes.Where(e => e.Episode is not null)
                     .GroupBy(e => (e.Season, e.Episode)).Where(g => g.Count() > 1))
        {
            foreach (var episode in group)
                result.Issues.Add(new(ScanIssueKind.Duplicate, episode.File.RelativePath,
                    $"Several files are S{group.Key.Season:00}E{group.Key.Episode:00}."));
        }

        if (series.Episodes.Count == 0 && series.Extras.Count == 0)
        {
            result.Issues.Add(new(ScanIssueKind.EmptyFolder, dir.RelativePath, "No video files."));
            return result;
        }

        result.Series = series;
        return result;
    }

    private sealed class Walker(ResolvedSeries series, string folderTitle, NfoSource readNfo, TopLevelResult result)
    {
        public void Walk(FsDir dir, int depth, int? folderSeason, ExtraType? extraType)
        {
            foreach (var file in dir.Files.Where(f => f.IsVideo))
            {
                var type = extraType ?? NamingRules.ExtraSuffixType(file.BaseName);
                if (type is { } t)
                {
                    series.Extras.Add(new ResolvedExtra(file, t, MovieResolver.ExtraTitle(file), folderSeason));
                    if (folderSeason is { } s) Season(s);
                    continue;
                }
                AddEpisode(dir, file, folderSeason);
            }

            foreach (var sub in dir.Dirs)
            {
                if (NamingRules.SidecarFolders.Contains(sub.Name)) continue;

                if (NamingRules.ExtrasFolderType(sub.Name) is { } subType)
                {
                    Walk(sub, depth + 1, folderSeason, subType);
                }
                else if (extraType is not null)
                {
                    Walk(sub, depth + 1, folderSeason, extraType);
                }
                else if (depth == 0)
                {
                    var seasonNfo = sub.FindFile("season.nfo") is { } f ? readNfo(f) : null;
                    var number = seasonNfo?.SeasonNumber ?? SeasonFolderParser.Parse(sub.Name);
                    if (number is { } n)
                    {
                        var season = Season(n);
                        season.FolderPaths.Add(sub.RelativePath);
                        season.Nfo ??= seasonNfo;
                        season.Art.AddRange(ArtFinder.ForSeasonFolder(sub));
                    }
                    Walk(sub, depth + 1, number, null);
                }
                else
                {
                    Walk(sub, depth + 1, folderSeason, null);
                }
            }
        }

        private void AddEpisode(FsDir dir, FsFile file, int? folderSeason)
        {
            var nfo = dir.FindFile(file.BaseName + ".nfo") is { } nfoFile ? readNfo(nfoFile) : null;
            var parsed = EpisodeParser.Parse(file.BaseName, folderTitle, folderSeason);
            // "Aflevering 15" / "Episode 3" in an NFO is a placeholder; a real title in the file name is better.
            if (nfo?.Title is { } nfoTitle && parsed.Title is not null && EpisodeTitles.IsPlaceholder(nfoTitle))
                nfo.Title = null;

            int? season = parsed.Season, episode = parsed.Episode, end = parsed.EpisodeEnd;
            var resolvedBy = parsed.ResolvedBy;
            if (nfo?.Episode is { } nfoEpisode)
            {
                season = nfo.Season ?? season ?? folderSeason ?? 1;
                episode = nfoEpisode;
                end = nfo.EpisodeEnd > nfoEpisode ? nfo.EpisodeEnd : null;
                resolvedBy = "nfo";
            }

            if (season is not { } seasonNumber)
            {
                result.Issues.Add(new(ScanIssueKind.Unparsed, file.RelativePath, "No season or episode number in the name."));
                return;
            }

            var title = nfo?.Title ?? parsed.Title ?? (episode is { } e ? $"Episode {e}" : file.BaseName);
            if (episode is null)
                result.Issues.Add(new(ScanIssueKind.Unnumbered, file.RelativePath,
                    $"No episode number; shown in {(seasonNumber == 0 ? "Specials" : $"season {seasonNumber}")} as \"{title}\"."));

            Season(seasonNumber);
            series.Episodes.Add(new ResolvedEpisode
            {
                File = file,
                Season = seasonNumber,
                Episode = episode,
                EpisodeEnd = end,
                Title = title,
                Nfo = nfo,
                ResolvedBy = resolvedBy,
                Art = ArtFinder.ForEpisode(dir, file),
            });
        }

        private ResolvedSeason Season(int number)
        {
            if (!series.Seasons.TryGetValue(number, out var season))
                series.Seasons[number] = season = new ResolvedSeason(number);
            return season;
        }
    }

    /// <summary>"Lucifer (2016) - S01E01 - …" gives Lucifer a year when its folder has none. Only when all episodes agree.</summary>
    private static int? YearFromEpisodeNames(FsDir dir, string title)
    {
        var years = new HashSet<int>();
        foreach (var file in dir.AllFiles().Where(f => f.IsVideo))
        {
            var m = ShowYearPrefixRegex().Match(file.BaseName);
            if (m.Success && m.Groups["show"].Value.Trim().Equals(title, StringComparison.OrdinalIgnoreCase))
                years.Add(int.Parse(m.Groups["y"].ValueSpan, CultureInfo.InvariantCulture));
        }
        return years.Count == 1 ? years.First() : null;
    }

    [GeneratedRegex(@"^(?<show>.+?)\s*\((?<y>(?:19|20)\d{2})\)\s*-")]
    private static partial Regex ShowYearPrefixRegex();

}
