using System.Text.RegularExpressions;
using StroopwafelCast.Core.Entities;

namespace StroopwafelCast.Core.Naming;

/// <summary>
/// The normalised text search matches against (<see cref="MediaItem.SearchTitle"/>, <see cref="Person.SearchName"/>)
/// and the normalised query. Both go through <see cref="Normalize"/>, so "Léon", "charlotte's" and "Spider-Man" are
/// found as "leon", "charlottes" and "spiderman".
/// </summary>
public static partial class SearchText
{
    /// <summary>
    /// Movies and series are found by their title, original title and the title from their folder or NFO (a
    /// Dutch-titled film by its English name and the other way round). Episodes and extras by their title only: their
    /// local title is "Episode 3" or a file name.
    /// </summary>
    public static string ForItem(ItemKind kind, string title, string? originalTitle, string? localTitle)
    {
        if (kind is not (ItemKind.Movie or ItemKind.Series)) return Normalize(title);
        var parts = new List<string>(3);
        foreach (var text in new[] { title, originalTitle, localTitle })
        {
            if (string.IsNullOrWhiteSpace(text)) continue;
            var normalized = Normalize(text);
            if (normalized.Length > 0 && !parts.Contains(normalized)) parts.Add(normalized);
        }
        return string.Join(' ', parts);
    }

    /// <summary>
    /// Lower case without diacritics or punctuation. Apostrophes are dropped without splitting the word, and every
    /// hyphenated word is added once more joined up.
    /// </summary>
    public static string Normalize(string text)
    {
        var cleaned = ApostropheRegex().Replace(text, "");
        var s = NameParser.SearchTitle(cleaned);
        var joined = HyphenatedRegex().Matches(HyphenRegex().Replace(cleaned, "-"))
            .Select(m => NameParser.SearchTitle(m.Value.Replace("-", "", StringComparison.Ordinal)))
            .Where(j => j.Length > 0)
            .ToList();
        return joined.Count == 0 ? s : s + " " + string.Join(' ', joined);
    }

    /// <summary>The query as one phrase for ranking: <see cref="Normalize"/> without the joined-up hyphen words.</summary>
    public static string Phrase(string text) => NameParser.SearchTitle(ApostropheRegex().Replace(text, ""));

    [GeneratedRegex(@"['’ʼ`´]")]
    private static partial Regex ApostropheRegex();

    [GeneratedRegex(@"[‐‑–]")]
    private static partial Regex HyphenRegex();

    [GeneratedRegex(@"[\p{L}\p{N}]+(?:-[\p{L}\p{N}]+)+")]
    private static partial Regex HyphenatedRegex();
}
