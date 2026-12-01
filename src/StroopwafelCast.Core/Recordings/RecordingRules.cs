using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using StroopwafelCast.Core.Naming;

namespace StroopwafelCast.Core.Recordings;

/// <summary>An airing as the repeat rule sees it.</summary>
public sealed record AiringKey(string TitleKey, string? EpisodeKey, string? Description, DateTime StartUtc);

/// <summary>
/// The pure rules of recording: the keys that tell shows and episodes apart, whether an airing repeats one already
/// recorded, padding, and file names. Real guides rarely say what's new: the Dutch XMLTV has no new/repeat flags, few
/// episode numbers, and regional channels loop one episode every two hours or their news every half hour.
/// </summary>
public static partial class RecordingRules
{
    /// <summary>What compares titles: lower case, no diacritics or punctuation.</summary>
    public static string TitleKey(string title) => NameParser.SearchTitle(title);

    /// <summary>
    /// Which episode an airing is, when the guide says: <c>s1e2</c> (season and episode), <c>t:{subtitle}</c> (a real
    /// episode title), both strong; or <c>e2</c> (an episode number alone, or a placeholder subtitle like
    /// "Aflevering 2"), weak: next season's "Aflevering 2" is another episode. Null when nothing tells.
    /// </summary>
    public static string? EpisodeKey(int? season, int? episode, string? subTitle)
    {
        if (season is { } s && episode is { } e) return $"s{s}e{e}";
        if (!string.IsNullOrWhiteSpace(subTitle) && !EpisodeTitles.IsPlaceholder(subTitle))
        {
            var key = NameParser.SearchTitle(subTitle);
            if (key.Length > 0) return "t:" + key;
        }
        if (episode is { } n) return $"e{n}";
        if (!string.IsNullOrWhiteSpace(subTitle) && DigitsRegex().Match(subTitle) is { Success: true } digits) return $"e{int.Parse(digits.Value, CultureInfo.InvariantCulture)}";
        return null;
    }

    private static bool IsStrong(string? key) => key is not null && !key.StartsWith('e');

    /// <summary>
    /// The longest a show without episodes loops one edition: the regional news starts its edition at 17:00 and
    /// repeats it through the night until 08:00 (15 hours), the next one comes the next afternoon.
    /// </summary>
    public static readonly TimeSpan EditionLength = TimeSpan.FromHours(20);

    /// <summary>Between airings of one edition there's at most this long a break (a loop's longest is 1.5 hours; the day's programmes take 9).</summary>
    public static readonly TimeSpan EditionBreak = TimeSpan.FromHours(4);

    /// <summary>
    /// Whether <paramref name="airing"/> repeats <paramref name="earlier"/> (same show):
    /// <list type="bullet">
    /// <item>strong episode keys: the same key, whenever it aired;</item>
    /// <item>weak keys: the same key and the same description, whenever it aired;</item>
    /// <item>no key (or a weak one without descriptions), an edition: the same description within
    /// <see cref="EditionLength"/>, so a looped news show is recorded once per edition and a show with the same blurb
    /// every day still gets each day's episode. Airings the guide still lists are told apart better by
    /// <see cref="RecordingEditions"/>.</item>
    /// </list>
    /// An airing with a key and one without are different episodes.
    /// </summary>
    public static bool IsRepeat(AiringKey airing, AiringKey earlier)
    {
        if (airing.TitleKey != earlier.TitleKey) return false;
        if (IsStrong(airing.EpisodeKey) || IsStrong(earlier.EpisodeKey)) return airing.EpisodeKey == earlier.EpisodeKey;
        if (airing.EpisodeKey != earlier.EpisodeKey) return false;
        var description = Normalize(airing.Description);
        if (description != Normalize(earlier.Description)) return false;
        return airing.EpisodeKey is not null && description.Length > 0 || (airing.StartUtc - earlier.StartUtc).Duration() <= EditionLength;
    }

    /// <summary>A show without episodes as far as the guide tells (no key, or a placeholder number without a description): editions, not episodes.</summary>
    public static bool IsEdition(AiringKey key) => key.EpisodeKey is null || !IsStrong(key.EpisodeKey) && Normalize(key.Description).Length == 0;

    internal static string Normalize(string? text) => string.IsNullOrWhiteSpace(text) ? "" : NameParser.SearchTitle(text);

    /// <summary>When a recording starts and stops: the programme with its padding.</summary>
    public static (DateTime Start, DateTime End) Padded(DateTime startUtc, DateTime endUtc, int beforeMinutes, int afterMinutes) =>
        (startUtc - TimeSpan.FromMinutes(Math.Max(0, beforeMinutes)), endUtc + TimeSpan.FromMinutes(Math.Max(0, afterMinutes)));

    /// <summary>
    /// The recording's path in the recordings folder: <c>{Title}/{Title} 2026-11-14 20.30.ts</c> (local time), with
    /// characters no filesystem takes replaced and the length kept sane.
    /// </summary>
    public static string RelativePath(string title, DateTime startUtc, TimeZoneInfo zone)
    {
        var name = SafeName(title);
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(startUtc, DateTimeKind.Utc), zone);
        return Path.Combine(name, $"{name} {local.ToString("yyyy-MM-dd HH.mm", CultureInfo.InvariantCulture)}.ts");
    }

    /// <summary>A file or folder name from a title: no separators, control or reserved characters, no leading dots, at most 100 characters.</summary>
    public static string SafeName(string title)
    {
        var sb = new StringBuilder(title.Length);
        foreach (var c in title.Trim())
            sb.Append(char.IsControl(c) || "/\\:*?\"<>|".Contains(c) ? ' ' : c);
        var name = SpacesRegex().Replace(sb.ToString(), " ").Trim().TrimStart('.').Trim();
        if (name.Length > 100) name = name[..100].Trim();
        return name.Length == 0 ? "Recording" : name;
    }

    [GeneratedRegex(@"\d+")]
    private static partial Regex DigitsRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpacesRegex();
}

/// <summary>
/// Editions of shows without episodes among airings the guide lists (<see cref="RecordingRules.IsEdition"/>): airings
/// of a show with the same description, each starting at most <see cref="RecordingRules.EditionBreak"/> after the one
/// before ends, are one edition. The regional news loops tonight's edition until the morning, so tomorrow's first
/// airing at 17:00 is a new one, and the 00:00 airing isn't (a day boundary got both wrong).
/// </summary>
public sealed class RecordingEditions
{
    private readonly Dictionary<(string Title, string? Episode, string Text, DateTime Start), int> _edition = [];

    public RecordingEditions(IEnumerable<(AiringKey Key, DateTime End)> airings)
    {
        var n = 0;
        foreach (var show in airings.Where(a => RecordingRules.IsEdition(a.Key))
                     .GroupBy(a => (a.Key.TitleKey, a.Key.EpisodeKey, Text: RecordingRules.Normalize(a.Key.Description))))
        {
            DateTime? until = null;
            foreach (var (key, end) in show.OrderBy(a => a.Key.StartUtc))
            {
                if (until is not { } u || key.StartUtc - u > RecordingRules.EditionBreak) n++;
                _edition[(show.Key.TitleKey, show.Key.EpisodeKey, show.Key.Text, key.StartUtc)] = n;
                until = until is { } v && v > end ? v : end;
            }
        }
    }

    /// <summary><see cref="RecordingRules.IsRepeat"/>, except that two editions the guide lists are the same only within one run of airings.</summary>
    public bool IsRepeat(AiringKey airing, AiringKey earlier)
    {
        if (!RecordingRules.IsEdition(airing) || !RecordingRules.IsEdition(earlier)) return RecordingRules.IsRepeat(airing, earlier);
        if (airing.TitleKey != earlier.TitleKey || airing.EpisodeKey != earlier.EpisodeKey) return false;
        var text = RecordingRules.Normalize(airing.Description);
        if (text != RecordingRules.Normalize(earlier.Description)) return false;
        return _edition.TryGetValue((airing.TitleKey, airing.EpisodeKey, text, airing.StartUtc), out var a)
               && _edition.TryGetValue((earlier.TitleKey, earlier.EpisodeKey, text, earlier.StartUtc), out var e)
            ? a == e
            : RecordingRules.IsRepeat(airing, earlier);
    }
}
