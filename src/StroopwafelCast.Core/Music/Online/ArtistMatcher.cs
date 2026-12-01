using System.Globalization;
using System.Text.RegularExpressions;

namespace StroopwafelCast.Core.Music.Online;

/// <summary>
/// Which online artist is ours (pure). A name isn't enough (MusicBrainz has several "Anton"s): a candidate must be
/// called what we call them (name or alias, by <see cref="MusicNaming.Key"/>) and have a release titled like one of our
/// albums or songs. Anyone else stays unmatched: a wrong picture is worse than none.
/// </summary>
public static partial class ArtistMatcher
{
    /// <summary>Artists nobody looks up.</summary>
    public static bool IsLookedUp(string name) => name is not (MusicNaming.VariousArtists or MusicNaming.UnknownArtist);

    public static List<MbArtist> ByName(string name, IEnumerable<MbArtist> found)
    {
        var key = MusicNaming.Key(name);
        return found.Where(a => MusicNaming.Key(a.Name) == key || a.Aliases.Any(x => MusicNaming.Key(x) == key)).DistinctBy(a => a.Id).ToList();
    }

    public static List<DeezerArtist> ByName(string name, IEnumerable<DeezerArtist> found)
    {
        var key = MusicNaming.Key(name);
        return found.Where(a => MusicNaming.Key(a.Name) == key).DistinctBy(a => a.Id).OrderByDescending(a => a.Fans).ToList();
    }

    /// <summary>
    /// Whether two lists of titles share one (case, accents and punctuation aside), also without what's in brackets at
    /// the end (<see cref="TitleForms"/>), so "Young and Wild (Extended)" is "Young and Wild".
    /// </summary>
    public static bool Overlaps(IEnumerable<string> theirs, IEnumerable<string> ours)
    {
        var keys = ours.SelectMany(TitleForms).Select(MusicNaming.Key).Where(k => k.Length >= 2).ToHashSet(StringComparer.Ordinal);
        return theirs.SelectMany(TitleForms).Any(t => keys.Contains(MusicNaming.Key(t)));
    }

    /// <summary>A title, and the same without the bracketed parts at its end (a version, a featured artist).</summary>
    public static IEnumerable<string> TitleForms(string title)
    {
        yield return title;
        var bare = TrailingBrackets().Replace(title, "").Trim();
        if (bare.Length > 0 && bare != title) yield return bare;
    }

    /// <summary>What to search for: the titles without bracketed endings (a search phrase needs every word), one per key.</summary>
    public static List<string> SearchTitles(IEnumerable<string> titles, int count = 15) =>
        titles.Select(t => TitleForms(t).Last()).Where(t => t.Count(char.IsLetterOrDigit) >= 2).DistinctBy(MusicNaming.Key).Take(count).ToList();

    [GeneratedRegex(@"(\s*[\(\[][^\(\)\[\]]*[\)\]])+\s*$")]
    private static partial Regex TrailingBrackets();

    /// <summary>Deezer's stand-in picture for artists without one (an empty image hash in its address).</summary>
    public static bool IsPicture(string? url) => !string.IsNullOrWhiteSpace(url) && !url.Contains("/artist//", StringComparison.Ordinal);

    /// <summary>MusicBrainz's most voted genres, title-cased ("synth-pop" → "Synth-Pop").</summary>
    public static List<string> TopGenres(IEnumerable<(string Name, int Count)> genres, int count = 3) =>
        genres.Where(g => g.Count > 0).OrderByDescending(g => g.Count).ThenBy(g => g.Name, StringComparer.Ordinal).Take(count)
            .Select(g => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(g.Name)).ToList();

    /// <summary>A looked-up artist as the scan sees it: our name, MusicBrainz's id, and MusicBrainz's own name first in its aliases.</summary>
    public sealed record Known(string Title, string? MusicBrainzId, IReadOnlyList<string> Names);

    /// <summary>
    /// The names to merge (name key → the name to use) for <see cref="MusicResolver.Resolve"/>, from every artist of a
    /// library (unmatched ones with no MusicBrainz id). A matched artist's own name and those of its aliases that are
    /// spellings of it (<see cref="IsVariant"/>: "ELO", "Ke$ha"; not a persona or a legal name: Anton isn't DJ Ötzi
    /// here) lead to one artist. It keeps our spelling ("Cafuné", not MusicBrainz's "CAFUNÉ"); when several of ours
    /// are one, the one called what MusicBrainz calls them, else MusicBrainz's name. A name two matched artists both
    /// claim stays itself, and so does the name of an artist matched to someone else.
    /// </summary>
    public static Dictionary<string, string> Redirects(IEnumerable<Known> artists)
    {
        var list = artists.ToList();
        var matched = list.Where(a => a.MusicBrainzId is not null).ToList();
        var claims = new Dictionary<string, (string Id, List<string> Keys)>(StringComparer.Ordinal);
        var conflicts = new HashSet<string>(StringComparer.Ordinal);
        var groups = new List<(string Id, string? Theirs, List<string> Keys)>();
        foreach (var group in matched.GroupBy(a => a.MusicBrainzId!))
        {
            var theirs = group.Select(a => a.Names.FirstOrDefault()).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
            var ours = group.Select(a => a.Title).ToList();
            var names = group.SelectMany(a => a.Names).Where(n => (theirs is not null && IsVariant(n, theirs)) || ours.Any(o => IsVariant(n, o)));
            var keys = ours.Concat(names).Select(MusicNaming.Key).Where(k => k.Length > 0).Distinct(StringComparer.Ordinal).ToList();
            groups.Add((group.Key, theirs, keys));
            foreach (var key in keys)
                if (claims.TryGetValue(key, out var other) && other.Id != group.Key) conflicts.Add(key);
                else claims[key] = (group.Key, keys);
        }
        // An artist here matched to another MusicBrainz artist keeps its own name.
        foreach (var a in matched)
        {
            var key = MusicNaming.Key(a.Title);
            if (claims.TryGetValue(key, out var claim) && claim.Id != a.MusicBrainzId) conflicts.Add(key);
        }

        var titles = list.GroupBy(a => MusicNaming.Key(a.Title)).ToDictionary(g => g.Key, g => g.First().Title, StringComparer.Ordinal);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (_, theirs, all) in groups)
        {
            var keys = all.Where(k => !conflicts.Contains(k)).ToList();
            // Ours that become this one artist: one keeps its name; several take the one MusicBrainz uses, else its name.
            var ours = keys.Where(titles.ContainsKey).Select(k => titles[k]).ToList();
            var name = ours.Count == 1 ? ours[0]
                : ours.FirstOrDefault(t => theirs is not null && MusicNaming.Key(t) == MusicNaming.Key(theirs)) ?? theirs ?? ours.FirstOrDefault();
            if (name is null) continue;
            foreach (var key in keys) result[key] = name;
        }
        return result;
    }

    /// <summary>
    /// Whether one name is a spelling of another: the same key, initials ("ELO" for "Electric Light Orchestra"), the
    /// shorter inside the longer letter by letter ("Simon & Garfunkel", "Simon and Garfunkel"), or a letter (two from
    /// eight letters) off in a name of five letters or more ("Kiki" isn't "Kika").
    /// </summary>
    public static bool IsVariant(string a, string b)
    {
        var (x, y) = (MusicNaming.Key(a), MusicNaming.Key(b));
        if (x.Length == 0 || y.Length == 0) return false;
        if (x == y) return true;
        if ((x.Length >= 2 && x == Initials(b)) || (y.Length >= 2 && y == Initials(a))) return true;
        var (shorter, longer) = x.Length <= y.Length ? (x, y) : (y, x);
        if (shorter.Length < 3) return false;
        if (shorter.Length >= longer.Length * 0.6 && IsSubsequence(shorter, longer)) return true;
        return shorter.Length >= 5 && Distance(x, y) <= (shorter.Length >= 8 ? 2 : 1);
    }

    private static string Initials(string name) => string.Concat(WordRegex().Matches(name).Select(m => MusicNaming.Key(m.Value)[0]));

    private static bool IsSubsequence(string shorter, string longer)
    {
        var i = 0;
        foreach (var c in longer)
            if (i < shorter.Length && shorter[i] == c) i++;
        return i == shorter.Length;
    }

    /// <summary>Levenshtein distance.</summary>
    private static int Distance(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var diagonal = row[0];
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var above = row[j];
                row[j] = Math.Min(Math.Min(row[j] + 1, row[j - 1] + 1), diagonal + (a[i - 1] == b[j - 1] ? 0 : 1));
                diagonal = above;
            }
        }
        return row[b.Length];
    }

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex WordRegex();
}
