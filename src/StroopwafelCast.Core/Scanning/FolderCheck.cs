namespace StroopwafelCast.Core.Scanning;

/// <summary>Whether a library folder is there: it exists and has something in it (an empty folder is an unmounted share).</summary>
public static class FolderCheck
{
    public static (bool Online, string? Reason) Check(string path)
    {
        try
        {
            if (!Directory.Exists(path)) return (false, "the folder doesn't exist or isn't mounted.");
            return Directory.EnumerateFileSystemEntries(path).Any() ? (true, null) : (false, "the folder is empty (not mounted?).");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (false, $"the folder can't be read ({ex.Message}).");
        }
    }
}
