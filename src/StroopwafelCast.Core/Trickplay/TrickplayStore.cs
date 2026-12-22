using System.Text.Json;
using System.Text.Json.Serialization;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Discs;
using StroopwafelCast.Core.IO;

namespace StroopwafelCast.Core.Trickplay;

/// <summary>
/// What's been made of a video's seek previews: <c>Count</c> thumbnails of <c>Total</c> (whole sheets; done when they're
/// equal), each <c>Width</c> × <c>Height</c>, one per <c>Interval</c> seconds, 10 × 10 to a sheet.
/// <c>Picture</c>: where the picture is inside black bars (<see cref="BlackBars"/>), null until it's measured.
/// </summary>
public sealed record TrickplayManifest(double Interval, int Width, int Height, int Columns, int Rows, int Count, int Total, PictureArea? Picture = null)
{
    [JsonIgnore]
    public bool Complete => Count >= Total;
}

/// <summary>
/// The seek previews' files: per video <c>data/cache/trickplay/{file}-{stamp}/</c> (the stamp is its size and time, so a
/// changed file gets a new folder) with <c>manifest.json</c>, the sheets <c>0.webp</c>, <c>1.webp</c>… (written once,
/// whole, then the manifest), and <c>failed</c> when a video couldn't be done. A disc's titles have those in a folder each
/// inside its own (<c>{vts}-{pgcn}/</c>). The second round's are the same files in <c>fine/</c> inside the video's (or the
/// title's) folder, beside the first round's. Media folders are never written to.
/// </summary>
public sealed class TrickplayStore(StroopwafelCastPaths paths)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>A video that failed is tried again after this long (or once it changes).</summary>
    public static readonly TimeSpan RetryFailedAfter = TimeSpan.FromDays(7);

    public string Root => Path.Combine(paths.CacheDir, "trickplay");

    public static string Stamp(long size, DateTime modified) => DvdCatalog.Stamp(size, modified);

    public string DirOf(Guid fileId, long size, DateTime modified) => Path.Combine(Root, $"{fileId:N}-{Stamp(size, modified)}");

    /// <summary>A video's folder, or a disc title's inside its disc's.</summary>
    public string DirOf(Guid fileId, long size, DateTime modified, DvdTitleRef? title) =>
        title is { } t ? Path.Combine(DirOf(fileId, size, modified), $"{t.Vts}-{t.Pgcn}") : DirOf(fileId, size, modified);

    /// <summary>The second round's folder inside a video's.</summary>
    public static string FineDirOf(string dir) => Path.Combine(dir, "fine");

    /// <summary>What the second round's sheet URLs carry: never the first round's stamp, since sheets are cached for good.</summary>
    public static string FineStamp(string stamp, TrickplayManifest fine) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{stamp}-{fine.Interval:0.###}");

    public static string SheetPath(string dir, int sheet) => Path.Combine(dir, $"{sheet}.webp");

    public TrickplayManifest? Read(string dir)
    {
        var path = Path.Combine(dir, "manifest.json");
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<TrickplayManifest>(File.ReadAllText(path), Json) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Write(string dir, TrickplayManifest manifest)
    {
        var path = Path.Combine(dir, "manifest.json");
        File.WriteAllText(path + ".part", JsonSerializer.Serialize(manifest, Json));
        SharedFile.Replace(path + ".part", path);
    }

    /// <summary>Writes a sheet whole: to a temporary name, then moved into place.</summary>
    public static void WriteSheet(string dir, int sheet, Action<Stream> write)
    {
        var path = SheetPath(dir, sheet);
        using (var output = File.Create(path + ".part"))
            write(output);
        SharedFile.Replace(path + ".part", path);
    }

    /// <summary>Whether the video failed lately (then the pass leaves it alone).</summary>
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

    /// <summary>Starts a video over: removes what was made with other settings (or before a failure).</summary>
    public static void Reset(string dir)
    {
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        Directory.CreateDirectory(dir);
    }

    /// <summary>Removes the previews of videos that are gone or changed (<paramref name="live"/>: folder names to keep).</summary>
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
