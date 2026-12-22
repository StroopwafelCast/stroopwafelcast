using System.Globalization;
using System.Text.RegularExpressions;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Core.Metadata;

/// <summary>
/// The minimum age a rating stands for ("PG-13" → 13, "FSK 16" → 16, "U" → 0), for people with an age limit
/// (<see cref="User.MaxAge"/>). The same letters mean other things in other countries, so a library's own country comes
/// first (its metadata language's), then the United States (where TMDB's rating comes from when the country has none).
/// A rating nobody here knows gives null: a title without a rating.
/// </summary>
public static partial class AgeRatings
{
    public const int Highest = 18;

    private static readonly Dictionary<string, Dictionary<string, int>> Countries = new(StringComparer.OrdinalIgnoreCase)
    {
        ["US"] = Table("G 0|TV-Y 0|TV-G 0|TV-Y7 7|TV-Y7-FV 7|PG 10|TV-PG 10|PG-13 13|TV-14 14|R 17|TV-MA 17|NC-17 18|X 18"),
        ["NL"] = Table("AL 0"),
        ["BE"] = Table("AL 0|KT 0|KNT 16"),
        ["DE"] = Table("KJ 18"),
        ["GB"] = Table("U 0|UC 0|PG 8|R18 18"),
        ["IE"] = Table("G 0|PG 8"),
        ["FR"] = Table("U 0|TP 0|TOUS PUBLICS 0"),
        ["ES"] = Table("A 0|AI 0|APTA 0|TP 0|X 18"),
        ["IT"] = Table("T 0"),
        ["AU"] = Table("P 0|C 0|G 0|PG 10|M 15|MA 15|AV 15|R 18|X 18|RC 18"),
        ["NZ"] = Table("G 0|PG 10|M 16|R 18"),
        ["CA"] = Table("C 0|G 0|C8 8|PG 10|R 18|A 18|E 0"),
        ["DK"] = Table("A 0"),
        ["NO"] = Table("A 0"),
        ["SE"] = Table("BTL 0"),
        ["FI"] = Table("S 0|T 0"),
        ["BR"] = Table("L 0|AL 0"),
        ["IN"] = Table("U 0|UA 12|U/A 12|A 18|S 18"),
        ["JP"] = Table("G 0"),
        ["KR"] = Table("ALL 0"),
        ["HK"] = Table("I 0|IIA 12|IIB 15|III 18"),
    };

    private static Dictionary<string, int> Table(string text) => text.Split('|')
        .Select(e => e.Split(' ')).ToDictionary(e => string.Join(' ', e[..^1]), e => int.Parse(e[^1], CultureInfo.InvariantCulture), StringComparer.OrdinalIgnoreCase);

    /// <param name="country">The library's country ("NL"), or null.</param>
    public static int? MinAge(string? rating, string? country)
    {
        if (string.IsNullOrWhiteSpace(rating)) return null;
        // An NFO can list several countries' ("US:PG-13 / DE:FSK 12"): the library's own, else the first known.
        var parts = rating.Split(" / ", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(p => CountryPrefix().Match(p) is { Success: true } m ? (Country: m.Groups[1].Value, Text: m.Groups[2].Value) : (Country: country, Text: p))
            .OrderByDescending(p => string.Equals(p.Country, country, StringComparison.OrdinalIgnoreCase));
        return parts.Select(p => One(p.Text, p.Country)).FirstOrDefault(age => age is not null);
    }

    /// <summary>A rating as people see it: without the country in front ("NL:12" → "12").</summary>
    public static string? Display(string? rating) =>
        rating is not null && !rating.Contains(" / ") && CountryPrefix().Match(rating) is { Success: true } m ? m.Groups[2].Value.Trim() : rating;

    private static int? One(string text, string? country)
    {
        // "Rated PG-13 for some made-up reason".
        if (text.StartsWith("Rated ", StringComparison.OrdinalIgnoreCase)) text = text[6..].Split(" for ", 2)[0];
        text = text.Trim();
        if (country is not null && Countries.TryGetValue(country, out var own) && own.TryGetValue(text, out var age)) return age;
        if (Countries["US"].TryGetValue(text, out age)) return age;
        // Most countries' is the age itself, with something around it: 12, 12A, 16+, FSK 16, M/12, K-7, VM14, R18+.
        return AgeInText().Match(text) is { Success: true } m && int.Parse(m.Value, CultureInfo.InvariantCulture) is var n and <= 21
            ? Math.Min(n, Highest)
            : null;
    }

    [GeneratedRegex("^([A-Za-z]{2}):(.+)$")]
    private static partial Regex CountryPrefix();

    [GeneratedRegex("(?<![0-9])[0-9]{1,2}(?![0-9])")]
    private static partial Regex AgeInText();

    /// <summary>
    /// Brings <see cref="MediaItem.MinAge"/> in line: a film's or show's from the age an admin chose, else its rating; its
    /// seasons, episodes and extras get the same. After every write of a rating or a new episode, in the same
    /// transaction. <paramref name="root"/>: one film or show; null: all of them (at startup, which also brings an
    /// existing library and changed rules in line). Only writes what differs.
    /// </summary>
    public static async Task SyncAsync(StroopwafelCastDbContext db, Guid? root, CancellationToken ct)
    {
        // One transaction: an existing library's first time writes nearly every row.
        await using var own = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        var rows = await db.Items.AsNoTracking()
            .Where(i => (i.Kind == ItemKind.Movie || i.Kind == ItemKind.Series) && (root == null || i.Id == root))
            .Join(db.Libraries, i => i.LibraryId, l => l.Id, (i, l) => new { i.Id, i.OfficialRating, i.ChosenAge, i.MinAge, l.MetadataLanguage })
            .ToListAsync(ct);
        foreach (var row in rows)
        {
            var country = row.MetadataLanguage.Split('-') is [_, var region] ? region : null;
            var age = row.ChosenAge ?? MinAge(row.OfficialRating, country);
            if (age != row.MinAge)
                await db.Items.Where(i => i.Id == row.Id).ExecuteUpdateAsync(s => s.SetProperty(i => i.MinAge, age), ct);
        }
        await db.Database.ExecuteSqlAsync($"""
            UPDATE Items SET MinAge = r.MinAge
            FROM Items r
            WHERE r.Id = coalesce(Items.SeriesId, Items.ParentId) AND r.Kind IN ('Movie', 'Series')
              AND Items.Kind IN ('Season', 'Episode', 'Extra') AND Items.MinAge IS NOT r.MinAge
              AND ({root} IS NULL OR Items.SeriesId = {root} OR Items.ParentId = {root})
            """, ct);
        if (own is not null) await own.CommitAsync(ct);
    }
}
