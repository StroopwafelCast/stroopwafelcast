namespace StroopwafelCast.Core.Libraries;

public static class LibraryPaths
{
    /// <summary>Trimmed, without a trailing separator ("/media/films/" → "/media/films"; "/" stays "/").</summary>
    public static string Normalize(string path)
    {
        var trimmed = path.Trim();
        var normalized = Path.TrimEndingDirectorySeparator(trimmed);
        return normalized.Length == 0 ? trimmed : normalized;
    }

    /// <summary>True when the folders are the same or one contains the other.</summary>
    public static bool Overlap(string a, string b)
    {
        if (a == b) return true;
        static string WithSlash(string p) => p.EndsWith('/') ? p : p + "/";
        return a.StartsWith(WithSlash(b), StringComparison.Ordinal) || b.StartsWith(WithSlash(a), StringComparison.Ordinal);
    }
}
