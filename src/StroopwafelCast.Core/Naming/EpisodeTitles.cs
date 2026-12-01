using System.Text.RegularExpressions;

namespace StroopwafelCast.Core.Naming;

public static partial class EpisodeTitles
{
    /// <summary>
    /// "Aflevering 15", "Episode 3": what NFOs and TMDB (for a language without a translation) use when there's no real
    /// title. A real title from elsewhere is better.
    /// </summary>
    public static bool IsPlaceholder(string? title) => string.IsNullOrWhiteSpace(title) || PlaceholderRegex().IsMatch(title.Trim());

    [GeneratedRegex(@"^(?:episode|aflevering|afl\.?|ep\.?|folge|épisode|episodio|capítulo|odcinek|avsnitt|jakso|epizod)\s*\d+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PlaceholderRegex();
}
