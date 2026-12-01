namespace StroopwafelCast.Core.Configuration;

/// <summary>Sizes and clearing of folders in the data directory.</summary>
public static class CacheFiles
{
    /// <summary>The bytes and files under <paramref name="path"/> (a folder, every level, or a single file); 0 when it isn't there.</summary>
    public static (long Bytes, int Files) Size(string path)
    {
        if (File.Exists(path)) return (new FileInfo(path).Length, 1);
        if (!Directory.Exists(path)) return (0, 0);
        long bytes = 0;
        var files = 0;
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 };
        foreach (var file in new DirectoryInfo(path).EnumerateFiles("*", options))
        {
            try
            {
                bytes += file.Length;
                files++;
            }
            catch (IOException)
            {
                // Gone while counting.
            }
        }
        return (bytes, files);
    }

    /// <summary>
    /// Deletes the files under <paramref name="dir"/> (every level) that <paramref name="delete"/> picks, leaving the
    /// folders; a file that can't be deleted is skipped. Returns the bytes freed.
    /// </summary>
    public static long Delete(string dir, Func<string, bool> delete)
    {
        if (!Directory.Exists(dir)) return 0;
        long freed = 0;
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 };
        foreach (var file in new DirectoryInfo(dir).EnumerateFiles("*", options))
        {
            if (!delete(file.FullName)) continue;
            try
            {
                var length = file.Length;
                file.Delete();
                freed += length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // In use or gone: the next clear or sweep gets it.
            }
        }
        return freed;
    }
}
