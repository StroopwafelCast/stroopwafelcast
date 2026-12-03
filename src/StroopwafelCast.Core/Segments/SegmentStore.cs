using System.Runtime.InteropServices;
using System.Text.Json;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Discs;
using StroopwafelCast.Core.IO;

namespace StroopwafelCast.Core.Segments;

/// <summary>
/// The intro and credits pass's files: per episode <c>data/cache/fingerprints/{file}-{stamp}/</c> (the stamp is its size
/// and time, so a changed file gets a new folder) with <c>head.fp</c> and <c>tail.fp</c> (Chromaprint points as ffmpeg
/// wrote them, ~30 KB together), <c>cuts.json</c> (scene cuts around what the sound found), <c>dark.json</c> (the
/// tail's keyframes, only for episodes the sound gave no credits) and <c>failed</c> when an episode couldn't be read. Kept, so a new episode is compared without reading the others again,
/// and a changed decision reads no media at all. Media folders are never written to.
/// </summary>
public sealed class SegmentStore(StroopwafelCastPaths paths)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>An episode that failed is tried again after this long (or once it changes).</summary>
    public static readonly TimeSpan RetryFailedAfter = TimeSpan.FromDays(7);

    public string Root => Path.Combine(paths.CacheDir, "fingerprints");

    public static string Stamp(long size, DateTime modified) => DvdCatalog.Stamp(size, modified);

    public string DirOf(Guid fileId, long size, DateTime modified) => Path.Combine(Root, $"{fileId:N}-{Stamp(size, modified)}");

    /// <summary>A fingerprint (<c>head</c> or <c>tail</c>), or null when it isn't made.</summary>
    public static uint[]? ReadPrint(string dir, string name)
    {
        var path = Path.Combine(dir, name + ".fp");
        try
        {
            return File.Exists(path) ? SegmentPlan.Points(File.ReadAllBytes(path)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static void WritePrint(string dir, string name, uint[] points)
    {
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name + ".fp");
        File.WriteAllBytes(path + ".part", MemoryMarshal.AsBytes(points.AsSpan()).ToArray());
        SharedFile.Replace(path + ".part", path);
    }

    public static List<DarkSample>? ReadDark(string dir)
    {
        var path = Path.Combine(dir, "dark.json");
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<List<DarkSample>>(File.ReadAllText(path), Json) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static void WriteDark(string dir, List<DarkSample> samples)
    {
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "dark.json");
        File.WriteAllText(path + ".part", JsonSerializer.Serialize(samples, Json));
        SharedFile.Replace(path + ".part", path);
    }

    /// <summary>The scene cuts read so far around the episode's intro and credits (<c>cuts.json</c>).</summary>
    public static SceneCuts? ReadCuts(string dir)
    {
        var path = Path.Combine(dir, "cuts.json");
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<SceneCuts>(File.ReadAllText(path), Json) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static void WriteCuts(string dir, SceneCuts cuts)
    {
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "cuts.json");
        File.WriteAllText(path + ".part", JsonSerializer.Serialize(cuts, Json));
        SharedFile.Replace(path + ".part", path);
    }

    /// <summary>Whether the episode failed lately (then the pass leaves it alone).</summary>
    public static bool FailedLately(string dir, DateTime now)
    {
        var path = Path.Combine(dir, "failed");
        return File.Exists(path) && now - File.GetLastWriteTimeUtc(path) < RetryFailedAfter;
    }

    public static void Fail(string dir, string reason)
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "failed"), reason);
    }

    /// <summary>Removes the folders of episodes that are gone or changed (<paramref name="live"/>: folder names to keep).</summary>
    public void Sweep(HashSet<string> live)
    {
        if (!Directory.Exists(Root)) return;
        foreach (var dir in Directory.EnumerateDirectories(Root))
        {
            if (live.Contains(Path.GetFileName(dir))) continue;
            try { Directory.Delete(dir, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
