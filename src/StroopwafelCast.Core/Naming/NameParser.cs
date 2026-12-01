using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace StroopwafelCast.Core.Naming;

/// <summary>External ids found in a name ("[tmdbid-603]") or an NFO.</summary>
public sealed record ProviderIds(string? ImdbId = null, int? TmdbId = null, int? TvdbId = null)
{
    public static readonly ProviderIds None = new();
    public bool IsEmpty => ImdbId is null && TmdbId is null && TvdbId is null;

    public ProviderIds Or(ProviderIds? other) => other is null
        ? this
        : new(ImdbId ?? other.ImdbId, TmdbId ?? other.TmdbId, TvdbId ?? other.TvdbId);
}

/// <summary>A folder or file name split into a display title, a year and id hints.</summary>
public sealed record ParsedName(string Title, int? Year, ProviderIds Ids);

public static partial class NameParser
{
    /// <summary>Years further in the future than this are part of the title ("Blade Runner 2049").</summary>
    private static int MaxYear => DateTime.UtcNow.Year + 2;

    /// <summary>
    /// Parses a movie/series folder or file name (without extension):
    /// "Free.Guy.2021.1080p.BluRay.x264-[GRP.EX]" → ("Free Guy", 2021),
    /// "Kingsman The Secret Service(2014) [576P DVD]" → ("Kingsman The Secret Service", 2014).
    /// </summary>
    public static ParsedName Parse(string name)
    {
        var ids = ExtractHints(ref name);
        var s = NormalizeSeparators(name);
        s = RemoveReleaseGroups(s);

        int? year = null;
        var paren = ParenYearRegex().Match(s);
        if (paren.Success && int.Parse(paren.Groups["y"].ValueSpan, CultureInfo.InvariantCulture) <= MaxYear && paren.Index > 0)
        {
            year = int.Parse(paren.Groups["y"].ValueSpan, CultureInfo.InvariantCulture);
            s = s[..paren.Index];
        }
        else
        {
            s = CutAtReleaseToken(s);
            Match? last = null;
            foreach (Match m in BareYearRegex().Matches(s))
            {
                if (m.Index > 0 && int.Parse(m.ValueSpan, CultureInfo.InvariantCulture) <= MaxYear)
                    last = m;
            }
            if (last is not null)
            {
                year = int.Parse(last.ValueSpan, CultureInfo.InvariantCulture);
                s = s[..last.Index];
            }
        }

        s = StripDiscRip(s);
        s = Tidy(s);
        if (s.Length == 0)
            s = Tidy(NormalizeSeparators(name));
        return new ParsedName(s, year, ids);
    }

    /// <summary>
    /// Cleans an episode title or other free text that follows an episode marker:
    /// ".Space.Pilot.3000.DVDRip.x264" → "Space Pilot 3000", " - Pilot (1080p WEB-DL x265 GROUP)" → "Pilot".
    /// </summary>
    public static string CleanTitle(string text, bool dotsAreSpaces)
    {
        var s = dotsAreSpaces ? DotsToSpaces(text) : text;
        s = RemoveReleaseGroups(s);
        s = CutAtReleaseToken(s);
        s = GluedReleaseSuffixRegex().Replace(s.TrimEnd(), "");
        return Tidy(s);
    }

    /// <summary>Dots and underscores separate words only in names without spaces ("Free.Guy.2021").</summary>
    public static string NormalizeSeparators(string name)
    {
        var s = name.Replace(' ', ' ');
        return s.Contains(' ') ? s : DotsToSpaces(s);
    }

    public static bool HasNoSpaces(string name) => !name.Contains(' ');

    private static string DotsToSpaces(string s) => s.Replace('.', ' ').Replace('_', ' ');

    public static ProviderIds ExtractHints(ref string name)
    {
        string? imdb = null;
        int? tmdb = null, tvdb = null;
        name = HintRegex().Replace(name, m =>
        {
            var value = m.Groups["v"].Value;
            switch (m.Groups["k"].Value.ToLowerInvariant())
            {
                case "imdb" or "imdbid": imdb ??= value; break;
                case "tmdb" or "tmdbid": tmdb ??= int.Parse(value, CultureInfo.InvariantCulture); break;
                case "tvdb" or "tvdbid": tvdb ??= int.Parse(value, CultureInfo.InvariantCulture); break;
            }
            return " ";
        });
        return new ProviderIds(imdb, tmdb, tvdb);
    }

    /// <summary>Removes (...) and [...] groups that contain a release token: "[576p DVD]", "(1080p BluRay x265 GROUP)".</summary>
    private static string RemoveReleaseGroups(string s) =>
        BracketGroupRegex().Replace(s, m => ContainsReleaseToken(m.Groups["inner"].Value) ? " " : m.Value);

    public static bool ContainsReleaseToken(string s) =>
        ReleaseTokenRegex().IsMatch(s) || AmbiguousTokenRegex().IsMatch(s);

    /// <summary>Everything from the first unambiguous release token on is junk ("x264-GROUP" goes with it).</summary>
    private static string CutAtReleaseToken(string s)
    {
        var m = ReleaseTokenRegex().Match(s);
        return m.Success ? s[..m.Index] : s;
    }

    /// <summary>MakeMKV/disc-rip leftovers: "B1_t00", "C1 T05", "Saving Private Ryan Disc 1_t00", "Bonus Disc".</summary>
    private static string StripDiscRip(string s)
    {
        s = MakeMkvSuffixRegex().Replace(s, "");
        s = DiscSuffixRegex().Replace(s, "");
        return s;
    }

    /// <summary>Trailing group tags ("[Group]"), stray separators and doubled spaces.</summary>
    public static string Tidy(string s)
    {
        string before;
        do
        {
            before = s;
            s = TrailingBracketTagRegex().Replace(s, "");
            s = s.Trim().TrimEnd('-', '_', ',', ':', '–', '—').TrimStart('-', '_', '.', ',', ':').Trim();
        } while (s != before);
        return MultiSpaceRegex().Replace(s, " ");
    }

    /// <summary>Title for sorting: no leading article, numbers zero-padded so "Part 10" sorts after "Part 9".</summary>
    public static string SortTitle(string title, string? language = null)
    {
        var s = RemoveDiacritics(title).ToLowerInvariant().Trim();
        s = LeadingArticleRegex().Replace(s, "");
        if (language?.StartsWith("nl", StringComparison.OrdinalIgnoreCase) == true)
            s = LeadingDutchArticleRegex().Replace(s, "");
        s = NonWordRegex().Replace(s, " ").Trim();
        return DigitsRegex().Replace(s, m => m.Value.PadLeft(8, '0'));
    }

    /// <summary>Title for searching: lower case, no diacritics or punctuation.</summary>
    public static string SearchTitle(string title) =>
        MultiSpaceRegex().Replace(NonWordRegex().Replace(RemoveDiacritics(title).ToLowerInvariant(), " "), " ").Trim();

    public static string RemoveDiacritics(string s)
    {
        var normalized = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(normalized.Length);
        foreach (var c in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                sb.Append(c);
        }
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    // Separators around tokens: start/end, whitespace, . _ - ( ) [ ] ,
    private const string Before = @"(?<=^|[\s._\-(\[,])";
    private const string After = @"(?=$|[\s._\-)\],])";

    /// <summary>Tokens that never appear in real titles.</summary>
    [GeneratedRegex(Before + @"(?:\d{3,4}[pi]|4k|uhd|hdr(?:10)?|blu-?ray|bdrip|brrip|bdremux|remux|web-?dl|web-?rip|hdtv|hdrip|dvdrip|dvdscr|dvd[59]|x26[45]|h[ .]?26[45]|hevc|xvid|divx|10bit|8bit|aac(?:\d(?:[ .]\d)?)?|e?ac3|ddp?(?:\d(?:[ .]\d)?)?|dd\+|dts(?:-hd)?|truehd|atmos|repack|proper|rerip|unrated|amzn|atvp|dsnp|hmax|yify|rarbg)" + After,
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReleaseTokenRegex();

    /// <summary>Tokens that are junk inside brackets but can be real words in a title ("Charlotte's Web").</summary>
    [GeneratedRegex(Before + @"(?:web|dvd|nf|yts(?:\.mx)?|tgx)" + After, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AmbiguousTokenRegex();

    [GeneratedRegex(@"(?<open>[\(\[])(?<inner>[^\(\)\[\]]*)(?<close>[\)\]])")]
    private static partial Regex BracketGroupRegex();

    [GeneratedRegex(@"\s*[\(\[](?<y>(?:19|20)\d{2})[\)\]]")]
    private static partial Regex ParenYearRegex();

    [GeneratedRegex(@"(?<=[\s\-._,])(?:19|20)\d{2}(?=$|[\s\-._,)\]])")]
    private static partial Regex BareYearRegex();

    [GeneratedRegex(@"[\[\{](?<k>tmdbid|tmdb|imdbid|imdb|tvdbid|tvdb)[-=](?<v>tt\d+|\d+)[\]\}]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HintRegex();

    [GeneratedRegex(@"(?:_t\d{2,3}|\s+[Tt]\d{2,3})$")]
    private static partial Regex MakeMkvSuffixRegex();

    [GeneratedRegex(@"\s+(?:bonus\s+)?dis[ck](?:\s*\d+)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DiscSuffixRegex();

    [GeneratedRegex(@"\s*\[[^\[\]]*\]\s*$")]
    private static partial Regex TrailingBracketTagRegex();

    [GeneratedRegex(@"(?<=[a-z])(?:DVDRip|BDRip|BRRip|BluRay|WEBRip|HDTV|HDRip)$", RegexOptions.CultureInvariant)]
    private static partial Regex GluedReleaseSuffixRegex();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex MultiSpaceRegex();

    [GeneratedRegex(@"^(?:the|a|an)\s+")]
    private static partial Regex LeadingArticleRegex();

    [GeneratedRegex(@"^(?:de|het|een)\s+")]
    private static partial Regex LeadingDutchArticleRegex();

    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex NonWordRegex();

    [GeneratedRegex(@"\d+")]
    private static partial Regex DigitsRegex();
}
