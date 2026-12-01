using System.Text.RegularExpressions;
using StroopwafelCast.Core.Naming;

namespace StroopwafelCast.Core.Music;

/// <summary>
/// The string rules of music naming (pure): keys that merge spellings, sort names, what a file name says, title cleanup
/// and splitting artist lists. <see cref="MusicResolver"/> applies them to a library.
/// </summary>
public static partial class MusicNaming
{
    public const string VariousArtists = "Various Artists";
    public const string UnknownArtist = "Unknown Artist";

    /// <summary>
    /// The identity of a name: case, accents, spaces and punctuation don't count, so "Kings of Gunter" is "Kings of
    /// Günter", "Mr.President" is "Mr. President" and "Poar Neemn" is "Poar Neem'n". A name of only punctuation keys on itself.
    /// </summary>
    public static string Key(string name)
    {
        var folded = NameParser.RemoveDiacritics(name).ToLowerInvariant();
        var key = NonWordRegex().Replace(folded, "");
        return key.Length > 0 ? key : folded.Trim();
    }

    /// <summary>
    /// What a name sorts by: the sort tag when there is one, else the name without a leading "The" and without leading
    /// punctuation ("Weird Al" under W). Other articles stay: "De Alpenzusjes" sorts under D (Platenkast's rule).
    /// </summary>
    public static string SortName(string name, string? sortTag = null)
    {
        var s = NameParser.RemoveDiacritics(string.IsNullOrWhiteSpace(sortTag) ? name : sortTag).ToLowerInvariant().Trim();
        var start = 0;
        while (start < s.Length && !char.IsLetterOrDigit(s[start])) start++;
        if (start < s.Length) s = s[start..];
        if (s.StartsWith("the ", StringComparison.Ordinal) && s.Length > 4) s = s[4..];
        s = NonWordSpaceRegex().Replace(s, " ").Trim();
        // Numbers in order: "Disc 2" before "Disc 10".
        return DigitsRegex().Replace(s, m => m.Value.PadLeft(8, '0'));
    }

    /// <summary>What a file name says: "01 - Artist - Title" → track 1, Artist, Title.</summary>
    public readonly record struct FileName(int? Track, string? Artist, string Title);

    /// <summary>
    /// Reads a file name (without extension). A leading track number goes when it's followed by a dash or dot ("07 - ",
    /// "01. "), or by a space when it's zero-padded ("01 ") or <paramref name="numberedFolder"/> (most of the folder's
    /// files start with one), so "500 Miles" and "99 Luftballons" keep their numbers. The artist is the part before the first " - ".
    /// </summary>
    public static FileName ParseFileName(string baseName, bool numberedFolder)
    {
        var name = baseName.Trim();
        int? track = null;
        var m = DiscTrackPrefixRegex().Match(name);
        if (!m.Success) m = DashedTrackPrefixRegex().Match(name);
        if (!m.Success && (numberedFolder || name.StartsWith('0'))) m = SpacedTrackPrefixRegex().Match(name);
        if (m.Success && m.Length < name.Length)
        {
            track = int.Parse(m.Groups["track"].Value);
            name = name[m.Length..].Trim();
        }
        var split = ArtistTitleRegex().Match(name);
        return split.Success
            ? new FileName(track, split.Groups["artist"].Value.Trim(), split.Groups["title"].Value.Trim())
            : new FileName(track, null, name);
    }

    /// <summary>Whether a file name starts with a track number (for <see cref="ParseFileName"/>'s numbered folder).</summary>
    public static bool StartsWithNumber(string baseName) => LeadingNumberRegex().IsMatch(baseName);

    /// <summary>"X - Y" as two parts, for a title tag that's really "Artist - Title" (an upload's name).</summary>
    public static (string Artist, string Title)? SplitArtistTitle(string title)
    {
        var m = ArtistTitleRegex().Match(title);
        return m.Success ? (m.Groups["artist"].Value.Trim(), m.Groups["title"].Value.Trim()) : null;
    }

    /// <summary>
    /// A title without what video uploads add: "(Official Video)", "(Officiële Videoclip)", "(Lyric Video)", "[REUPLOAD]"
    /// and the like. A title that would end up empty stays as it was.
    /// </summary>
    public static string CleanTitle(string title)
    {
        var cleaned = title;
        for (var i = 0; i < 4; i++)
        {
            var next = VideoSuffixRegex().Replace(cleaned, " ");
            next = MultiSpaceRegex().Replace(next, " ").Trim();
            if (next == cleaned) break;
            cleaned = next;
        }
        return cleaned.Length > 0 ? cleaned : title.Trim();
    }

    /// <summary>The guests a title names: "Pickup Man (feat. Post Malone)" → "Post Malone".</summary>
    public static string? FeaturedInTitle(string title)
    {
        var m = TitleFeatRegex().Match(title);
        return m.Success ? m.Groups["who"].Value.Trim() : null;
    }

    /// <summary>
    /// The artists one artist string names, in order. Always split: several values, ";", "feat."/"ft."/"featuring". Split
    /// only where it's known to be a list: on commas (and "/"), when a part is an artist this library knows, then each part
    /// on "&amp;", " x " and "and", when one of those parts is. A name the library knows as a whole is never split, so
    /// "Simon &amp; Garfunkel" and "Suzan &amp; Freek" stay, and "Kings of Günter, Immer Hansi" becomes two.
    /// </summary>
    public static List<string> SplitArtists(IEnumerable<string> values, Func<string, bool> isKnown)
    {
        var result = new List<string>();
        foreach (var value in values)
        {
            foreach (var piece in value.Split(';'))
            {
                foreach (var part in FeatRegex().Split(piece))
                {
                    var name = TrimName(part);
                    if (name.Length == 0) continue;
                    foreach (var artist in SplitList(name, isKnown))
                        if (!result.Any(r => Key(r) == Key(artist))) result.Add(artist);
                }
            }
        }
        return result;
    }

    /// <summary>Every name a string could hold, split everywhere: only for telling whether a folder is an artist's.</summary>
    public static IEnumerable<string> AllNames(string value) =>
        value.Split(';').SelectMany(p => FeatRegex().Split(p)).SelectMany(p => CommaRegex().Split(p)).SelectMany(p => AmpersandRegex().Split(p))
            .Select(TrimName).Where(n => n.Length > 0);

    /// <summary>Whether a string is one name with no list separators in it (what makes a name "known").</summary>
    public static bool IsSingleName(string value) =>
        !value.Contains(';') && !FeatRegex().IsMatch(value) && !CommaRegex().IsMatch(value) && !AmpersandRegex().IsMatch(value);

    /// <summary>How many names an album artist tag lists, counted on commas and "&amp;": three or more is Various Artists.</summary>
    public static int CountNames(string value) =>
        value.Split(';').SelectMany(p => CommaRegex().Split(p)).SelectMany(p => AmpersandRegex().Split(p)).Count(p => TrimName(p).Length > 0);

    private static IEnumerable<string> SplitList(string name, Func<string, bool> isKnown)
    {
        if (isKnown(name)) return [name];
        var commaParts = CommaRegex().Split(name).Select(TrimName).Where(p => p.Length > 0).ToList();
        if (commaParts.Count > 1 && commaParts.Any(p => isKnown(p) || AmpersandParts(p).Any(isKnown)))
            return commaParts.SelectMany(p => SplitAmpersand(p, isKnown));
        return SplitAmpersand(name, isKnown);
    }

    private static IEnumerable<string> SplitAmpersand(string name, Func<string, bool> isKnown)
    {
        if (isKnown(name)) return [name];
        var parts = AmpersandParts(name).ToList();
        return parts.Count > 1 && parts.Any(isKnown) ? parts : [name];
    }

    private static IEnumerable<string> AmpersandParts(string name) => AmpersandRegex().Split(name).Select(TrimName).Where(p => p.Length > 0);

    /// <summary>Trims a name, and a bracket a split left without its partner ("(feat. X)" → "X)"): "Olly Alexander (Years &amp; Years)" keeps its.</summary>
    private static string TrimName(string name)
    {
        var s = name.Trim();
        while (s.Length > 0)
        {
            var opens = s.Count(c => c is '(' or '[');
            var closes = s.Count(c => c is ')' or ']');
            if (s[^1] is ')' or ']' && closes > opens) s = s[..^1].TrimEnd();
            else if (s[0] is '(' or '[' && opens > closes) s = s[1..].TrimStart();
            else break;
        }
        return s;
    }

    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex NonWordRegex();

    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex NonWordSpaceRegex();

    [GeneratedRegex(@"\d+")]
    private static partial Regex DigitsRegex();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex MultiSpaceRegex();

    /// <summary>"1-01 Title", "2.03 - Title": disc and track.</summary>
    [GeneratedRegex(@"^\d{1,2}[-.](?<track>\d{2,3})(?:\s*[-._]\s*|\s+)")]
    private static partial Regex DiscTrackPrefixRegex();

    /// <summary>"07 - Title", "01. Title", "3_Title".</summary>
    [GeneratedRegex(@"^(?<track>\d{1,3})\s*[-._]\s*(?=\D)")]
    private static partial Regex DashedTrackPrefixRegex();

    /// <summary>"01 Title" (only in a numbered folder).</summary>
    [GeneratedRegex(@"^(?<track>\d{1,3})\s+(?=\D)")]
    private static partial Regex SpacedTrackPrefixRegex();

    [GeneratedRegex(@"^\d{1,3}(?:[-.]\d{2,3})?[\s\-._]")]
    private static partial Regex LeadingNumberRegex();

    /// <summary>"Artist - Title" (also en and em dashes), split at the first.</summary>
    [GeneratedRegex(@"^(?<artist>.+?)\s+[-–—]\s+(?<title>.+)$")]
    private static partial Regex ArtistTitleRegex();

    [GeneratedRegex(@"\s*[\(\[](?:official\s+)?(?:(?:music|lyrics?|hd|hq|4k)\s+)?(?:video(?:\s*clip)?|videoclip|audio|visuali[sz]er|lyrics?)(?:\s+video)?[\)\]]|\s*\((?:officiële|officiele)\s+(?:video\s*clip|videoclip|video|audio)\)|\s*\[(?:re-?upload|hd|hq|4k)\]",
        RegexOptions.IgnoreCase)]
    private static partial Regex VideoSuffixRegex();

    /// <summary>"A feat. B", "A ft. B", "A featuring B", "A (feat. B)": always two artists.</summary>
    [GeneratedRegex(@"\s*[\(\[]?\s*\b(?:feat\.?|ft\.|ft(?=\s)|featuring)\s+", RegexOptions.IgnoreCase)]
    private static partial Regex FeatRegex();

    [GeneratedRegex(@"[\(\[]\s*(?:feat\.?|ft\.?|featuring)\s+(?<who>[^\)\]]+)[\)\]]", RegexOptions.IgnoreCase)]
    private static partial Regex TitleFeatRegex();

    [GeneratedRegex(@"\s*,\s*|\s*/\s*")]
    private static partial Regex CommaRegex();

    [GeneratedRegex(@"\s+(?:&|\+|x|X|and|en|und)\s+")]
    private static partial Regex AmpersandRegex();
}
