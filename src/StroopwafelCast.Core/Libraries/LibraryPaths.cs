namespace StroopwafelCast.Core.Libraries;

/// <summary>
/// Comparing and containing folders the way the server's filesystem does: case-sensitive with <c>/</c> on Linux,
/// case-insensitive with <c>\</c> (and <c>/</c>) on Windows. Every "is this inside that folder" check goes through here
/// (docs/windows.md), never through a hand-written <c>StartsWith(folder + "/")</c>.
/// </summary>
public static class LibraryPaths
{
    /// <summary>How two paths on this server compare: Windows' filesystems ignore case.</summary>
    public static StringComparison Comparison { get; } = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <inheritdoc cref="Comparison"/>
    public static StringComparer Comparer { get; } = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>
    /// Trimmed, without a trailing separator ("/media/films/" → "/media/films"; "/" stays "/"). On Windows also with
    /// <c>\</c> throughout ("D:/Films" → "D:\Films") and a drive alone as its root ("D:" → "D:\").
    /// </summary>
    public static string Normalize(string path)
    {
        var trimmed = path.Trim();
        if (OperatingSystem.IsWindows())
        {
            trimmed = trimmed.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
            if (trimmed is [_, ':'] && char.IsAsciiLetter(trimmed[0])) return trimmed + Path.DirectorySeparatorChar;
        }
        var normalized = Path.TrimEndingDirectorySeparator(trimmed);
        return normalized.Length == 0 ? trimmed : normalized;
    }

    /// <summary>The same folder (as written: neither is resolved on disk).</summary>
    public static bool Same(string a, string b) => string.Equals(Normalize(a), Normalize(b), Comparison);

    /// <summary>True when <paramref name="path"/> is <paramref name="folder"/> or inside it (both full paths).</summary>
    public static bool IsWithin(string path, string folder)
    {
        path = Normalize(path);
        folder = Normalize(folder);
        if (string.Equals(path, folder, Comparison)) return true;
        var prefix = Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar; // "/" and "C:\" end in one
        return path.StartsWith(prefix, Comparison);
    }

    /// <summary>True when the folders are the same or one contains the other.</summary>
    public static bool Overlap(string a, string b) => IsWithin(a, b) || IsWithin(b, a);
}
