namespace StroopwafelCast.Core.Libraries;

public sealed record PathValidationResult(bool IsValid, string? Error, int? EntryCount);

public static class PathValidator
{
    /// <summary>Checks that a library root exists and can be listed. Never writes anything.</summary>
    public static PathValidationResult Validate(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return new(false, "Enter a folder path.", null);
        if (!Path.IsPathFullyQualified(path))
            return new(false, "Use an absolute path.", null);
        if (!Directory.Exists(path))
            return new(false, "Folder not found or not reachable.", null);

        try
        {
            var count = Directory.EnumerateFileSystemEntries(path).Take(10_000).Count();
            return count == 0
                ? new(false, "Folder is empty.", 0)
                : new(true, null, count);
        }
        catch (UnauthorizedAccessException)
        {
            return new(false, "No permission to read this folder.", null);
        }
        catch (IOException ex)
        {
            return new(false, $"Could not read folder: {ex.Message}", null);
        }
    }
}
