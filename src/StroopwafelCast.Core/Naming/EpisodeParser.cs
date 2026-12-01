using System.Globalization;
using System.Text.RegularExpressions;

namespace StroopwafelCast.Core.Naming;

/// <summary>Season/episode numbers found in a file name. Null episode with a season = unnumbered episode.</summary>
public sealed record EpisodeInfo(int? Season, int? Episode, int? EpisodeEnd, string? Title, string ResolvedBy)
{
    public bool IsParsed => Season is not null;
}

public static partial class SeasonFolderParser
{
    /// <summary>
    /// Season number of a folder directly below a series folder: "Season 1", "Seizoen 2", "Futurama Season 5 Part 2 Movies",
    /// "Initial D - Season 3", "Season 1 (BluRay)", "S1", "3", "Specials" → 0. Null when the folder isn't a season folder.
    /// </summary>
    public static int? Parse(string folderName)
    {
        var name = folderName.Trim();
        if (SpecialsRegex().IsMatch(name)) return 0;

        var m = SeasonWordRegex().Match(name);
        if (m.Success) return int.Parse(m.Groups["n"].ValueSpan, CultureInfo.InvariantCulture);

        m = ShortRegex().Match(name);
        if (m.Success) return int.Parse(m.Groups["n"].ValueSpan, CultureInfo.InvariantCulture);

        return null;
    }

    [GeneratedRegex(@"(?:^|[\s\-_.])specials?$|^specials?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SpecialsRegex();

    [GeneratedRegex(@"(?:^|[\s\-_.])(?:season|seizoen|saison|staffel|temporada|series|serie|stagione)[\s._-]*(?<n>\d{1,4})(?!\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SeasonWordRegex();

    [GeneratedRegex(@"^s?(?<n>\d{1,4})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ShortRegex();
}

public static partial class EpisodeParser
{
    /// <summary>
    /// Parses an episode file name (without extension). The order of the fallbacks follows Jellyfin:
    /// SxxEyy (season from the file wins), NxNN, an episode word ("Episode 3", "Aflevering 3") or leading number with
    /// the season from the folder (or 1), then "unnumbered" when only the folder gives a season.
    /// </summary>
    public static EpisodeInfo Parse(string fileName, string? seriesTitle, int? folderSeason)
    {
        var dots = NameParser.HasNoSpaces(fileName);

        var m = SxxEyyRegex().Match(fileName);
        if (m.Success)
        {
            var season = Int(m.Groups["s"]);
            var episode = Int(m.Groups["e"]);
            return new EpisodeInfo(season, episode, End(m.Groups["cont"].Value, episode),
                Title(fileName[(m.Index + m.Length)..], seriesTitle, dots), "SxxEyy");
        }

        m = NxNNRegex().Match(fileName);
        if (m.Success)
        {
            var episode = Int(m.Groups["e"]);
            int? end = m.Groups["end"].Success ? Int(m.Groups["end"]) : null;
            return new EpisodeInfo(Int(m.Groups["s"]), episode, end > episode ? end : null,
                Title(fileName[(m.Index + m.Length)..], seriesTitle, dots), "NxNN");
        }

        m = EpisodeWordRegex().Match(fileName);
        if (m.Success)
            return new EpisodeInfo(folderSeason ?? 1, Int(m.Groups["e"]), null,
                Title(fileName[(m.Index + m.Length)..], seriesTitle, dots), "EpisodeWord");

        var bare = BareNumberRegex().Match(fileName.Trim());
        if (bare.Success)
        {
            var n = Int(bare.Groups["n"]);
            // "101" = S1E01, only when the name is just that number and the folder doesn't say otherwise.
            if (bare.Groups["n"].Length == 3 && (folderSeason is null || folderSeason == n / 100))
                return new EpisodeInfo(n / 100, n % 100, null, null, "BareNumber");
            return new EpisodeInfo(folderSeason ?? 1, n, null, null, "BareNumber");
        }

        m = LeadingNumberRegex().Match(fileName);
        if (m.Success)
            return new EpisodeInfo(folderSeason ?? 1, Int(m.Groups["e"]), null,
                Title(fileName[(m.Index + m.Length)..], seriesTitle, dots), "LeadingNumber");

        if (folderSeason is not null)
            return new EpisodeInfo(folderSeason, null, null, UnnumberedTitle(fileName, seriesTitle), "Unnumbered");

        return new EpisodeInfo(null, null, null, UnnumberedTitle(fileName, seriesTitle), "Unparsed");
    }

    /// <summary>Title of a file without an episode number: the cleaned name minus a "Show - " prefix.</summary>
    public static string UnnumberedTitle(string fileName, string? seriesTitle)
    {
        var parsed = NameParser.Parse(fileName).Title;
        return StripShowName(parsed, seriesTitle) is { Length: > 0 } stripped ? stripped : parsed;
    }

    private static string? Title(string rest, string? seriesTitle, bool dotsAreSpaces)
    {
        var title = NameParser.CleanTitle(rest, dotsAreSpaces);
        title = NameParser.Tidy(StripShowName(title, seriesTitle));
        return title.Length == 0 ? null : title;
    }

    /// <summary>
    /// Removes the show name only when it's separated by " - ": "Isolation - Mind Field" → "Isolation",
    /// "Hallo K3 - Poes weg" → "Poes weg", but "St. Lucifer" and "The Call of the Simpsons" stay as they are.
    /// </summary>
    public static string StripShowName(string title, string? seriesTitle)
    {
        if (string.IsNullOrWhiteSpace(seriesTitle)) return title.Trim();
        var show = Regex.Escape(seriesTitle.Trim());
        var stripped = Regex.Replace(title, $@"^\s*{show}\s+-\s+", "", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        stripped = Regex.Replace(stripped, $@"\s+-\s+{show}\s*$", "", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        stripped = stripped.Trim();
        return stripped.Length > 0 ? stripped : title.Trim();
    }

    private static int Int(Group g) => int.Parse(g.ValueSpan, CultureInfo.InvariantCulture);

    /// <summary>"-E16", "E02E03" or "-02" directly after the episode: a multi-episode file, when it goes up.</summary>
    private static int? End(string continuation, int episode)
    {
        if (continuation.Length == 0) return null;
        var numbers = DigitsRegex().Matches(continuation);
        var end = int.Parse(numbers[^1].ValueSpan, CultureInfo.InvariantCulture);
        return end > episode ? end : null;
    }

    [GeneratedRegex(@"(?<![\p{L}\p{N}])s(?<s>\d{1,4})[ ._-]?e(?<e>\d{1,4})(?<cont>(?:-?e\d{1,4})+|-\d{1,4}(?![\d.]))?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SxxEyyRegex();

    [GeneratedRegex(@"(?<![\p{L}\p{N}])(?<s>\d{1,2})x(?<e>\d{2,3})(?:-(?<end>\d{2,3}))?(?!\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NxNNRegex();

    [GeneratedRegex(@"\b(?:episode|aflevering|afl|ep|e)\.?\s*(?<e>\d{1,4})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EpisodeWordRegex();

    [GeneratedRegex(@"^(?<e>\d{1,3})(?:\s*-\s*|\.|\s+)(?!\d)")]
    private static partial Regex LeadingNumberRegex();

    [GeneratedRegex(@"^(?<n>\d{1,3})$")]
    private static partial Regex BareNumberRegex();

    [GeneratedRegex(@"\d+")]
    private static partial Regex DigitsRegex();
}
