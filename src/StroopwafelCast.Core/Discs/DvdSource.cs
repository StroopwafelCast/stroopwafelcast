namespace StroopwafelCast.Core.Discs;

/// <summary>A DVD's media couldn't be read as DVD-Video.</summary>
public sealed class DvdException(string message) : Exception(message);

/// <summary>A run of sectors of one file: the file's own sectors <c>[Start, Start + Count)</c>.</summary>
internal readonly record struct SectorRun(string Path, long Start, long Count);

/// <summary>
/// The VIDEO_TS files of an unencrypted DVD, from an ISO image (read through its UDF file system) or a VIDEO_TS
/// folder. Only ever reads: media folders are read-only. Files are opened per read, so a source holds no handles.
/// </summary>
public sealed class DvdSource
{
    public const int SectorSize = 2048;

    private readonly Dictionary<string, SectorRun[]> _files;

    private DvdSource(string path, bool image, Dictionary<string, SectorRun[]> files)
    {
        Path = path;
        IsImage = image;
        _files = files;
    }

    /// <summary>The ISO image, or the VIDEO_TS.IFO file a folder was opened by.</summary>
    public string Path { get; }

    public bool IsImage { get; }

    /// <summary>The VIDEO_TS file names (upper case), e.g. "VTS_01_1.VOB".</summary>
    public IEnumerable<string> Names => _files.Keys;

    /// <summary>Opens <paramref name="path"/>: an ISO image, or a VIDEO_TS.IFO whose folder holds the rest.</summary>
    public static DvdSource Open(string path)
    {
        if (System.IO.Path.GetFileName(path).Equals("VIDEO_TS.IFO", StringComparison.OrdinalIgnoreCase))
            return OpenFolder(path);
        return OpenImage(path);
    }

    private static DvdSource OpenFolder(string ifo)
    {
        var dir = System.IO.Path.GetDirectoryName(ifo)!;
        var files = new Dictionary<string, SectorRun[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in new DirectoryInfo(dir).EnumerateFiles())
        {
            var name = file.Name.ToUpperInvariant();
            if (!IsDvdFile(name)) continue;
            files[name] = [new SectorRun(file.FullName, 0, file.Length / SectorSize)];
        }
        return new DvdSource(ifo, image: false, files);
    }

    private static DvdSource OpenImage(string iso)
    {
        using var stream = OpenRead(iso);
        var udf = UdfReader.Read(stream);
        var videoTs = udf.Root.FirstOrDefault(e => e.IsDirectory && e.Name.Equals("VIDEO_TS", StringComparison.OrdinalIgnoreCase));
        if (videoTs is null)
        {
            if (udf.Root.Any(e => e.IsDirectory && e.Name.Equals("BDMV", StringComparison.OrdinalIgnoreCase)))
                throw new DvdException("Blu-ray discs aren't supported.");
            throw new DvdException("Not a DVD-Video disc: there's no VIDEO_TS folder.");
        }
        var files = new Dictionary<string, SectorRun[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in udf.List(stream, videoTs))
        {
            var name = entry.Name.ToUpperInvariant();
            if (entry.IsDirectory || !IsDvdFile(name)) continue;
            files[name] = entry.Extents.Select(x => new SectorRun(iso, x.Sector, x.Length / SectorSize)).ToArray();
        }
        return new DvdSource(iso, image: true, files);
    }

    private static bool IsDvdFile(string name) =>
        name is "VIDEO_TS.IFO" or "VIDEO_TS.BUP" or "VIDEO_TS.VOB" ||
        (name.StartsWith("VTS_", StringComparison.Ordinal) && name.Length == 12 &&
         (name.EndsWith(".IFO", StringComparison.Ordinal) || name.EndsWith(".BUP", StringComparison.Ordinal) || name.EndsWith(".VOB", StringComparison.Ordinal)));

    internal static FileStream OpenRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.None);

    public bool Exists(string name) => _files.ContainsKey(name);

    /// <summary>A whole small file (an IFO or BUP).</summary>
    public byte[] ReadFile(string name)
    {
        var runs = _files.TryGetValue(name, out var r) ? r : throw new DvdException($"{name} is missing.");
        var sectors = runs.Sum(x => x.Count);
        if (sectors > 16 * 1024) throw new DvdException($"{name} is too large.");
        var data = new byte[sectors * SectorSize];
        new SectorReader(runs).Read(0, data);
        return data;
    }

    /// <summary>The info file of title set <paramref name="vts"/> (0 = the VMG), falling back to its backup.</summary>
    public byte[] ReadIfo(int vts)
    {
        var name = vts == 0 ? "VIDEO_TS.IFO" : $"VTS_{vts:00}_0.IFO";
        var backup = name[..^3] + "BUP";
        try
        {
            return ReadFile(name);
        }
        catch (Exception ex) when ((ex is DvdException or IOException) && Exists(backup))
        {
            return ReadFile(backup);
        }
    }

    /// <summary>
    /// The sectors of a VOB set: the menus of the VMG (<paramref name="vts"/> 0) or of a title set, or a title set's
    /// titles (VTS_nn_1.VOB to VTS_nn_9.VOB, one address space as on the disc).
    /// </summary>
    public SectorReader Vobs(int vts, bool menu)
    {
        if (vts == 0) return new SectorReader(_files.GetValueOrDefault("VIDEO_TS.VOB") ?? []);
        if (menu) return new SectorReader(_files.GetValueOrDefault($"VTS_{vts:00}_0.VOB") ?? []);
        var runs = new List<SectorRun>();
        for (var i = 1; i <= 9; i++)
            if (_files.TryGetValue($"VTS_{vts:00}_{i}.VOB", out var part)) runs.AddRange(part);
        return new SectorReader(runs.ToArray());
    }
}

/// <summary>Reads whole sectors from a sequence of file runs as one address space.</summary>
public sealed class SectorReader
{
    private readonly SectorRun[] _runs;

    internal SectorReader(SectorRun[] runs)
    {
        _runs = runs;
        Sectors = runs.Sum(r => r.Count);
    }

    public long Sectors { get; }

    /// <summary>One file as the whole address space (a VOB on its own; tests).</summary>
    public static SectorReader ForFile(string path) => new([new SectorRun(path, 0, new FileInfo(path).Length / DvdSource.SectorSize)]);

    /// <summary>Reads <c>buffer.Length / 2048</c> sectors from <paramref name="sector"/>; returns how many were read.</summary>
    public int Read(long sector, Span<byte> buffer)
    {
        var wanted = buffer.Length / DvdSource.SectorSize;
        var done = 0;
        long runStart = 0;
        FileStream? stream = null;
        string? openPath = null;
        try
        {
            foreach (var run in _runs)
            {
                if (done == wanted) break;
                var at = sector + done;
                if (at >= runStart + run.Count)
                {
                    runStart += run.Count;
                    continue;
                }
                var offset = at - runStart;
                var count = (int)Math.Min(run.Count - offset, wanted - done);
                if (openPath != run.Path)
                {
                    stream?.Dispose();
                    stream = DvdSource.OpenRead(run.Path);
                    openPath = run.Path;
                }
                stream!.Position = (run.Start + offset) * DvdSource.SectorSize;
                var target = buffer.Slice(done * DvdSource.SectorSize, count * DvdSource.SectorSize);
                var read = 0;
                while (read < target.Length)
                {
                    var n = stream.Read(target[read..]);
                    if (n == 0) break;
                    read += n;
                }
                done += read / DvdSource.SectorSize;
                if (read < target.Length) break; // a short file: stop at what's there
                runStart += run.Count;
            }
        }
        finally
        {
            stream?.Dispose();
        }
        return done;
    }

    /// <summary>
    /// Reads sectors in chunks, from <paramref name="first"/> up to and including <paramref name="last"/>. Each chunk
    /// reuses one buffer: use it before asking for the next.
    /// </summary>
    public IEnumerable<ReadOnlyMemory<byte>> ReadRange(long first, long last, int chunkSectors = 256)
    {
        var buffer = new byte[chunkSectors * DvdSource.SectorSize];
        for (var at = first; at <= last;)
        {
            var count = (int)Math.Min(chunkSectors, last - at + 1);
            var read = Read(at, buffer.AsSpan(0, count * DvdSource.SectorSize));
            if (read == 0) yield break;
            yield return buffer.AsMemory(0, read * DvdSource.SectorSize);
            at += read;
            if (read < count) yield break;
        }
    }
}
