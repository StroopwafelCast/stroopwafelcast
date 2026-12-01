using StroopwafelCast.Core.Metadata.Tmdb;

namespace StroopwafelCast.Core.Metadata;

public enum MatchKind
{
    Movie,
    Series,
}

/// <summary>A TMDB id plus how it was found (for logs and the match report).</summary>
public sealed record MatchResult(int TmdbId, string? Title, int? Year, string How);

/// <summary>
/// Finds the TMDB entry for a movie or series without a TMDB id: through an IMDb id (<c>find</c>), else by running the
/// <see cref="TitleMatcher.Plan"/> searches in English (titles on disk are mostly English or original), then once more in
/// the library language. Stops at the first accepted candidate.
/// </summary>
public sealed class TmdbMatcher(TmdbClient tmdb)
{
    public const string SearchLanguage = "en-US";

    public async Task<MatchResult?> MatchAsync(MatchKind kind, MatchQuery query, string? imdbId, string libraryLanguage, CancellationToken ct)
    {
        if (imdbId is not null && await FindByImdbIdAsync(kind, imdbId, ct) is { } found)
            return found;

        foreach (var attempt in TitleMatcher.Plan(query, kind == MatchKind.Series))
        {
            var candidates = await SearchAsync(kind, attempt.Text, attempt.Year, SearchLanguage, ct);
            if (TitleMatcher.Pick(query, attempt, candidates) is { } hit)
                return new MatchResult(hit.Candidate.Id, hit.Candidate.Title, hit.Candidate.Year, Describe(attempt, SearchLanguage, hit.Score));
        }

        if (!IsEnglish(libraryLanguage))
        {
            foreach (var attempt in TitleMatcher.Plan(query, kind == MatchKind.Series).Where(a => a.Text == query.Title))
            {
                var candidates = await SearchAsync(kind, attempt.Text, attempt.Year, libraryLanguage, ct);
                if (TitleMatcher.Pick(query, attempt, candidates) is { } hit)
                    return new MatchResult(hit.Candidate.Id, hit.Candidate.Title, hit.Candidate.Year, Describe(attempt, libraryLanguage, hit.Score));
            }
        }
        return null;
    }

    public async Task<MatchResult?> FindByImdbIdAsync(MatchKind kind, string imdbId, CancellationToken ct)
    {
        var find = await tmdb.FindByImdbIdAsync(imdbId, SearchLanguage, ct);
        if (find is null) return null;
        return kind == MatchKind.Movie
            ? find.MovieResults.FirstOrDefault() is { } m ? new MatchResult(m.Id, m.Title, m.ReleaseDate?.Year, $"imdb {imdbId}") : null
            : find.TvResults.FirstOrDefault() is { } t ? new MatchResult(t.Id, t.Name, t.FirstAirDate?.Year, $"imdb {imdbId}") : null;
    }

    public async Task<IReadOnlyList<MatchCandidate>> SearchAsync(MatchKind kind, string text, int? year, string language, CancellationToken ct)
    {
        if (kind == MatchKind.Movie)
        {
            var movies = await tmdb.SearchMoviesAsync(text, year, language, ct);
            return movies.Select((m, i) => new MatchCandidate(m.Id, m.Title, m.OriginalTitle, m.ReleaseDate?.Year, m.Popularity, i)).ToList();
        }
        var shows = await tmdb.SearchTvAsync(text, year, language, ct);
        return shows.Select((s, i) => new MatchCandidate(s.Id, s.Name, s.OriginalName, s.FirstAirDate?.Year, s.Popularity, i)).ToList();
    }

    public static bool IsEnglish(string language) => language.StartsWith("en", StringComparison.OrdinalIgnoreCase);

    private static string Describe(SearchAttempt attempt, string language, double score) =>
        $"search \"{attempt.Text}\"{(attempt.Year is { } y ? $" {y}" : "")} ({language}, {score:0.00})";
}
