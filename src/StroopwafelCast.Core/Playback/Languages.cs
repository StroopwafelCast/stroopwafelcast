using System.Globalization;
using System.Text;

namespace StroopwafelCast.Core.Playback;

/// <summary>A language as StroopwafelCast shows it: ISO 639-2/T code ("nld") and English name ("Dutch").</summary>
public sealed record Language(string Code, string Name);

/// <summary>
/// Reads languages from MKV tags ("dut", "ger", "eng") and subtitle file names ("Dut", "Deutsch", "en", "English").
/// ISO 639-2 has two code sets: MKV and release subtitles use the bibliographic one (dut, ger, fre, chi), .NET the terminology one
/// (nld, deu, fra, zho), so B codes are mapped first. Names come from .NET's cultures (ICU).
/// </summary>
public static class Languages
{
    private static readonly Dictionary<string, string> BibliographicToTerminology = new(StringComparer.OrdinalIgnoreCase)
    {
        ["alb"] = "sqi", ["arm"] = "hye", ["baq"] = "eus", ["bur"] = "mya", ["chi"] = "zho", ["cze"] = "ces",
        ["dut"] = "nld", ["fre"] = "fra", ["geo"] = "kat", ["ger"] = "deu", ["gre"] = "ell", ["ice"] = "isl",
        ["mac"] = "mkd", ["mao"] = "mri", ["may"] = "msa", ["per"] = "fas", ["rum"] = "ron", ["slo"] = "slk",
        ["tib"] = "bod", ["wel"] = "cym",
    };

    // Codes that aren't languages, and three-letter tokens in file names that would read as one by accident.
    private static readonly HashSet<string> NotLanguages = new(StringComparer.OrdinalIgnoreCase)
    {
        "und", "mul", "zxx", "mis", "qaa",
    };

    private static readonly Lazy<Dictionary<string, Language>> ByCode = new(BuildByCode);
    private static readonly Lazy<Dictionary<string, Language>> ByName = new(BuildByName);

    /// <summary>A two- or three-letter code (either ISO 639-2 set), or null.</summary>
    public static Language? FromCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Length is not (2 or 3) || NotLanguages.Contains(code)) return null;
        var key = BibliographicToTerminology.GetValueOrDefault(code, code).ToLowerInvariant();
        return ByCode.Value.GetValueOrDefault(key);
    }

    /// <summary>An English or native language name ("Dutch", "Nederlands", "Deutsch", "Español"), or null.</summary>
    public static Language? FromName(string? name) =>
        string.IsNullOrWhiteSpace(name) ? null : ByName.Value.GetValueOrDefault(Fold(name));

    private static Dictionary<string, Language> BuildByCode()
    {
        var map = new Dictionary<string, Language>(StringComparer.OrdinalIgnoreCase);
        foreach (var culture in CultureInfo.GetCultures(CultureTypes.NeutralCultures))
        {
            if (culture.ThreeLetterISOLanguageName is not { Length: 3 } three || culture.Name.Length == 0) continue;
            var language = new Language(three, SimpleName(culture.EnglishName));
            map.TryAdd(three, language);
            if (culture.TwoLetterISOLanguageName is { Length: 2 } two) map.TryAdd(two, language);
        }
        return map;
    }

    private static Dictionary<string, Language> BuildByName()
    {
        var map = new Dictionary<string, Language>(StringComparer.Ordinal);
        foreach (var culture in CultureInfo.GetCultures(CultureTypes.NeutralCultures))
        {
            if (culture.ThreeLetterISOLanguageName is not { Length: 3 } three || culture.Name.Length == 0) continue;
            var language = new Language(three, SimpleName(culture.EnglishName));
            map.TryAdd(Fold(language.Name), language);
            map.TryAdd(Fold(SimpleName(culture.NativeName)), language);
        }
        return map;
    }

    /// <summary>"Norwegian Bokmål (Norway)" → "Norwegian Bokmål"; neutral cultures rarely have the brackets.</summary>
    private static string SimpleName(string name)
    {
        var bracket = name.IndexOf(" (", StringComparison.Ordinal);
        return bracket > 0 ? name[..bracket] : name;
    }

    /// <summary>Lower case without diacritics, for matching names typed in file names.</summary>
    private static string Fold(string text)
    {
        var normalized = text.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(normalized.Length);
        foreach (var c in normalized)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
        return sb.ToString();
    }
}
