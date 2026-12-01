using System.Globalization;
using System.Text;

namespace StroopwafelCast.Core.Metadata;

/// <summary>A search result to score: TMDB's id, titles, year and its position in TMDB's ranking (0 = first).</summary>
public sealed record MatchCandidate(int Id, string? Title, string? OriginalTitle, int? Year, double Popularity, int Rank);

/// <summary>
/// What we know locally about a movie or series. <see cref="FileTitle"/> is the title in the video's file name when it
/// differs from the folder's ("Inside (2021)/Bo.Burnham.Inside.2021…").
/// </summary>
public sealed record MatchQuery(string Title, string? OriginalTitle, int? Year, int? AltYear, string? FileTitle = null)
{
    public IEnumerable<int> KnownYears => new[] { Year, AltYear }.OfType<int>().Distinct();

    /// <summary>Every local title, normalised and distinct: candidates are scored against the best of them.</summary>
    public IReadOnlyList<string> Titles =>
        new[] { Title, OriginalTitle, FileTitle }.Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => TitleMatcher.Normalize(s!)).Where(s => s.Length > 0).Distinct().ToList();
}

/// <summary>One search to run: the query text and the year to filter on (null = no filter).</summary>
public sealed record SearchAttempt(string Text, int? Year, bool ExactYearOnly);

/// <summary>
/// Pure title matching for TMDB search results. Titles are normalised (case, diacritics, punctuation, "&amp;", apostrophes)
/// and compared by exact match, token containment (`john wick 2` ⊂ `john wick chapter 2`) and edit distance. A
/// candidate is only accepted with a matching year when the year is known, so a similar title of another film can't win.
/// </summary>
public static class TitleMatcher
{
    /// <summary>Accept at or above this similarity (with the year check).</summary>
    public const double AcceptScore = 0.85;

    private static readonly HashSet<string> Stopwords = new(StringComparer.Ordinal)
    {
        "the", "a", "an", "de", "het", "een", "le", "la", "les", "der", "die", "das", "el", "il",
    };

    /// <summary>
    /// The searches for a query, in order: the title, ` - ` as `: `, the original title, the file's title, then the part
    /// before ` - ` (only an exact title counts; for movies also only with an exact year, because "Star Wars - Return of
    /// the Jedi" must not become "Star Wars"). Each with the year, the alternative year, then without a year.
    /// </summary>
    public static IReadOnlyList<SearchAttempt> Plan(MatchQuery query, bool series = false)
    {
        var years = query.KnownYears.Cast<int?>().Append(null).Distinct().ToList();
        var variants = new List<(string Text, bool ShortTitle)> { (query.Title, false) };
        if (query.Title.Contains(" - ", StringComparison.Ordinal))
            variants.Add((query.Title.Replace(" - ", ": ", StringComparison.Ordinal), false));
        if (!string.IsNullOrWhiteSpace(query.OriginalTitle))
            variants.Add((query.OriginalTitle, false));
        if (!string.IsNullOrWhiteSpace(query.FileTitle))
            variants.Add((query.FileTitle, false));
        var dash = query.Title.IndexOf(" - ", StringComparison.Ordinal);
        if (dash > 0 && (series || query.KnownYears.Any()))
            variants.Add((query.Title[..dash], true));

        var plan = new List<SearchAttempt>();
        foreach (var (text, shortTitle) in variants.DistinctBy(v => Normalize(v.Text)))
        {
            foreach (var year in years)
            {
                if (shortTitle && !series && year is null) continue;
                plan.Add(new SearchAttempt(text, year, shortTitle));
            }
        }
        return plan.DistinctBy(a => (Normalize(a.Text), a.Year)).ToList();
    }

    /// <summary>
    /// The best acceptable candidate for this attempt, or null. Each candidate is scored against the attempt and every
    /// local title. Two exact titles that both fit (The Fast and the Furious 1954 and 2001, no year known) are only
    /// decided when one is clearly more popular; otherwise nothing is picked and the item waits for Identify.
    /// </summary>
    public static (MatchCandidate Candidate, double Score)? Pick(MatchQuery query, SearchAttempt attempt, IReadOnlyList<MatchCandidate> candidates)
    {
        var text = Normalize(attempt.Text);
        var titles = query.Titles.Append(text).Distinct().ToList();
        var years = query.KnownYears.ToList();
        var accepted = new List<(MatchCandidate Candidate, double Score)>();
        foreach (var c in candidates)
        {
            var names = new[] { Normalize(c.Title ?? ""), Normalize(c.OriginalTitle ?? "") };
            if (attempt.ExactYearOnly)
            {
                // The short title before " - " must be the whole title, and (for movies) the year must be exact.
                if (!names.Contains(text) || (years.Count > 0 && !(c.Year is { } cy && years.Contains(cy)))) continue;
                accepted.Add((c, 1));
                continue;
            }
            var score = titles.SelectMany(q => names, Similarity).Max();
            if (Accept(c, score, text, years)) accepted.Add((c, score));
        }
        if (accepted.Count == 0) return null;

        var exact = accepted.Where(a => a.Score >= 0.999).OrderByDescending(a => a.Candidate.Popularity).ToList();
        if (exact.Count >= 2)
            return exact[0].Candidate.Popularity >= 1.5 * exact[1].Candidate.Popularity ? exact[0] : null;
        return accepted.OrderByDescending(a => a.Score).ThenBy(a => a.Candidate.Rank).First();
    }

    private static bool Accept(MatchCandidate c, double score, string text, List<int> years)
    {
        var yearExact = c.Year is { } y && years.Contains(y);
        var yearDistance = c.Year is { } y2 && years.Count > 0 ? years.Min(k => Math.Abs(k - y2)) : (int?)null;

        if (score >= AcceptScore)
        {
            if (years.Count == 0) return true;
            if (yearDistance <= 1) return true;
            // An exact title may be off by two years (folder years are sometimes the recording or DVD year).
            if (score >= 0.999 && yearDistance <= 2) return true;
            return c.Year is null && score >= 0.999; // an undated exact title
        }

        // TMDB's own first result for the right year, sharing the first significant word ("Garfield 2" → Garfield: A
        // Tail of Two Kitties, 2006): TMDB matched it on an alternative title we don't see.
        return c.Rank == 0 && yearExact && FirstWord(text) is { } w && FirstWord(Normalize(c.Title ?? "")) == w;
    }

    private static string? FirstWord(string normalized) =>
        normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(t => !Stopwords.Contains(t));

    /// <summary>0..1 similarity of a normalised local title and a normalised candidate title.</summary>
    public static double Similarity(string query, string candidate)
    {
        if (query.Length == 0 || candidate.Length == 0) return 0;
        if (query == candidate) return 1;
        return Math.Max(Containment(query, candidate), Levenshtein(query, candidate));
    }

    /// <summary>
    /// One title's words all appear in the other's, in order: "john wick 2" in "john wick chapter 2", "star wars" in
    /// "star wars a new hope". Scored by how much of the longer title is covered; a shared start of 2+ words counts more.
    /// When the candidate (<paramref name="b"/>) is the longer one and starts differently, it's usually another work
    /// built on ours ("Cardboard Star Wars: A New Hope", "The Making of …"), so that scores lower.
    /// </summary>
    private static double Containment(string query, string candidate)
    {
        var tq = query.Split(' ');
        var tc = candidate.Split(' ');
        var (small, large) = tq.Length <= tc.Length ? (tq, tc) : (tc, tq);
        if (!IsSubsequence(small, large)) return 0;
        var coverage = small.Length / (double)large.Length;
        var score = 0.75 + 0.25 * coverage;
        if (small.Length >= 2 && large.Take(small.Length).SequenceEqual(small)) score += 0.1;
        if (tc.Length > tq.Length && tc[0] != tq[0]) score -= 0.15;
        return Math.Min(score, 0.99);
    }

    private static bool IsSubsequence(string[] small, string[] large)
    {
        var i = 0;
        foreach (var token in large)
        {
            if (i < small.Length && token == small[i]) i++;
        }
        return i == small.Length;
    }

    private static double Levenshtein(string a, string b)
    {
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) previous[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
            }
            (previous, current) = (current, previous);
        }
        return 1 - previous[b.Length] / (double)Math.Max(a.Length, b.Length);
    }

    /// <summary>Lower case, no diacritics, "&amp;" as "and", apostrophes dropped (Ocean's = Oceans), other punctuation as spaces.</summary>
    public static string Normalize(string text)
    {
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (category == UnicodeCategory.NonSpacingMark) continue;
            if (ch is '\'' or '’' or '`' or '´') continue;
            if (ch == '&')
            {
                sb.Append(" and ");
                continue;
            }
            sb.Append(char.IsLetterOrDigit(ch) ? char.ToLowerInvariant(ch) : ' ');
        }
        return string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}
