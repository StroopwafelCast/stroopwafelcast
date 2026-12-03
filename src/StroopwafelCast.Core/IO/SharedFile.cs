namespace StroopwafelCast.Core.IO;

/// <summary>
/// Files that something else replaces or deletes while they're read: ffmpeg's live HLS (it renames each new playlist
/// over the old one and deletes old segments) and our caches (written beside, then moved over the old copy). Linux
/// lets that happen to an open file; Windows refuses unless every reader allowed it, so read them through here
/// (docs/windows.md).
/// </summary>
public static class SharedFile
{
    /// <summary>Opens for reading, letting others write, rename over and delete the file meanwhile.</summary>
    public static FileStream OpenRead(string path, bool async = false) => new(path, new FileStreamOptions
    {
        Mode = FileMode.Open,
        Access = FileAccess.Read,
        Share = FileShare.ReadWrite | FileShare.Delete,
        Options = async ? FileOptions.Asynchronous | FileOptions.SequentialScan : FileOptions.SequentialScan,
    });

    public static string ReadAllText(string path)
    {
        using var reader = new StreamReader(OpenRead(path));
        return reader.ReadToEnd();
    }

    public static async Task<string> ReadAllTextAsync(string path, CancellationToken ct)
    {
        using var reader = new StreamReader(OpenRead(path, async: true));
        return await reader.ReadToEndAsync(ct);
    }

    public static async Task<byte[]> ReadAllBytesAsync(string path, CancellationToken ct)
    {
        await using var stream = OpenRead(path, async: true);
        using var bytes = new MemoryStream(stream.Length is > 0 and < int.MaxValue ? (int)stream.Length : 0);
        await stream.CopyToAsync(bytes, ct);
        return bytes.ToArray();
    }

    /// <summary>
    /// Moves <paramref name="temp"/> over <paramref name="target"/>. On Windows a reader that didn't allow it (a virus
    /// scanner looking at the new file, an older version of us) makes that fail for a moment: tried a few times.
    /// </summary>
    public static void Replace(string temp, string target)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(temp, target, overwrite: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && OperatingSystem.IsWindows() && attempt < 5
                                       && File.Exists(temp))
            {
                Thread.Sleep(50 * attempt);
            }
        }
    }
}
