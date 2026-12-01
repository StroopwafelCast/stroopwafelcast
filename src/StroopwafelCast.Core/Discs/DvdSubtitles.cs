using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace StroopwafelCast.Core.Discs;

/// <summary>
/// One page of a title's subtitles for the player to draw: the units from byte <see cref="Next"/>'s predecessor on (ask
/// again from <see cref="Next"/>), in the order they were read, and whether every unit is there.
/// </summary>
public sealed record DvdSubtitlePage(bool Complete, long Next, IReadOnlyList<string> Palette, IReadOnlyList<DvdMenuOverlay> Units);

/// <summary>
/// A disc title's subtitles (its subpicture streams), read out of the title's VOBs for the browser to draw (the
/// iPhone has them drawn into the picture by the transcode instead). Reading needs the whole title (4–8 GB), so it's
/// done once, on first request, from where the player is to the end and then from the start, every stream at once, and
/// kept as JSON lines per stream in the disc's cache folder (swept with the disc's menus). What's read so far is served
/// while it runs. It runs at low priority, stops when nobody has asked for a minute, and a failure is remembered for
/// ten minutes.
/// </summary>
public sealed class DvdSubtitles(DvdMenuPreparer preparer, DvdCatalog catalog, TimeProvider time, ILogger<DvdSubtitles> logger) : IDisposable
{
    public static TimeSpan IdleCancel { get; set; } = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan FailureMemory = TimeSpan.FromMinutes(10);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Read past where the first part began, so a unit that straddles it comes out whole (duplicates are dropped).</summary>
    private const int Overrun = 256;

    private readonly Dictionary<string, Run> _runs = []; // guarded by lock (_runs)
    private readonly Dictionary<string, (DateTimeOffset At, string Message)> _failures = []; // guarded by lock (_runs)
    private readonly CancellationTokenSource _stopping = new();

    private sealed class Run
    {
        public DateTimeOffset LastAsked;
        public readonly CancellationTokenSource Cancel = new();
    }

    /// <summary>
    /// The units of logical subpicture stream <paramref name="logical"/> of a title from byte <paramref name="offset"/>
    /// of what's been read on; starts reading (from <paramref name="from"/> seconds in) when it hasn't been.
    /// </summary>
    public async Task<DvdSubtitlePage> PageAsync(Guid fileId, DvdTitleRef title, int angle, int logical, double from, long offset, CancellationToken ct)
    {
        var (fullPath, size, modified) = await preparer.DiscFileAsync(fileId, ct);
        var (source, disc) = await Task.Run(() => catalog.Get(fullPath, size, modified), ct);
        var vts = disc.TitleSet(title.Vts);
        if (title.Pgcn < 1 || title.Pgcn > vts.Pgcs.Count) throw new DvdException($"The disc has no title {title}.");
        var pgc = vts.Pgcs[title.Pgcn - 1];
        angle = Math.Clamp(angle, 1, DvdCellReader.AnglesOf(pgc));
        var physical = DvdColours.Physical(pgc, vts.Video, logical) ?? throw new DvdException("The title has no such subtitles.");
        var palette = pgc.Palette.Select(p => "#" + DvdColours.Rgb(p)).ToList();

        var dir = preparer.DirOf(fileId, size, modified);
        var prefix = Path.Combine(dir, $"subtitles-{title.Vts}-{title.Pgcn}-a{angle}");
        var done = File.Exists(prefix + ".done");
        if (!done) Start(prefix, source, vts, pgc, angle, from);

        var (units, next) = ReadLines($"{prefix}-s{physical}.jsonl", offset);
        var complete = done && next >= Length($"{prefix}-s{physical}.jsonl");
        return new DvdSubtitlePage(complete, next, palette, units);
    }

    private void Start(string prefix, DvdSource source, DvdTitleSet vts, DvdPgc pgc, int angle, double from)
    {
        lock (_runs)
        {
            if (_runs.TryGetValue(prefix, out var running))
            {
                running.LastAsked = time.GetUtcNow();
                return;
            }
            if (_failures.TryGetValue(prefix, out var failed))
            {
                if (time.GetUtcNow() - failed.At < FailureMemory) throw new DvdException(failed.Message);
                _failures.Remove(prefix);
            }
            var run = new Run { LastAsked = time.GetUtcNow() };
            _runs[prefix] = run;
            var thread = new Thread(() => Extract(prefix, source, vts, pgc, angle, from, run))
            {
                IsBackground = true,
                Priority = ThreadPriority.BelowNormal,
                Name = "dvd-subtitles",
            };
            thread.Start();
        }
    }

    private void Extract(string prefix, DvdSource source, DvdTitleSet vts, DvdPgc pgc, int angle, double from, Run run)
    {
        var writers = new Dictionary<int, StreamWriter>();
        var seen = new HashSet<(int Stream, double Start)>();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(prefix)!);
            foreach (var old in Directory.EnumerateFiles(Path.GetDirectoryName(prefix)!, Path.GetFileName(prefix) + "-s*.jsonl"))
                File.Delete(old); // an earlier run that stopped part way
            var vobs = source.Vobs(vts.Number, menu: false);
            var cells = DvdCellReader.CellsOf(pgc, angle);
            var started = time.GetUtcNow();

            // From the player's position to the end, then the start up to there (plus a little, for a unit that straddles).
            var first = new DvdCellReader(vobs, cells);
            var cell = first.CellAt(from);
            var nav = from > 1 ? first.Locate(cell, from) : null;
            var stop = nav is null ? null : ((int Cell, long Sector)?)(cell, nav.Sector);
            if (stop is { } at) first.Seek(at.Cell, at.Sector);
            Scan(first, null, vobs, writers, seen, prefix, run);
            if (stop is not null) Scan(new DvdCellReader(vobs, cells), stop, vobs, writers, seen, prefix, run);

            foreach (var writer in writers.Values) writer.Dispose();
            writers.Clear();
            File.WriteAllText(prefix + ".done", "");
            logger.LogInformation("Read the subtitles of {Title} in {Seconds:0.0} s", Path.GetFileName(prefix), (time.GetUtcNow() - started).TotalSeconds);
        }
        catch (OperationCanceledException)
        {
            logger.LogInformation("Stopped reading the subtitles of {Title}: nobody's watching", Path.GetFileName(prefix));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DvdException)
        {
            logger.LogWarning("Reading the subtitles of {Title} failed: {Error}", Path.GetFileName(prefix), ex.Message);
            lock (_runs) _failures[prefix] = (time.GetUtcNow(), $"The subtitles couldn't be read: {ex.Message}");
        }
        finally
        {
            foreach (var writer in writers.Values) writer.Dispose();
            lock (_runs) _runs.Remove(prefix);
        }
    }

    /// <summary>Reads the reader's sectors, decoding every subpicture stream's units onto the title's timeline.</summary>
    private void Scan(DvdCellReader reader, (int Cell, long Sector)? stop, SectorReader vobs, Dictionary<int, StreamWriter> writers,
        HashSet<(int, double)> seen, string prefix, Run run)
    {
        var buffer = new byte[64 * DvdSource.SectorSize];
        var assemblers = new Dictionary<int, SpuDecoder.Assembler>();
        var firstPtm = new Dictionary<int, uint?>();
        var left = -1; // sectors still to read past the stop
        int read;
        while ((read = reader.Read(buffer, out var cell)) > 0)
        {
            if (_stopping.IsCancellationRequested || time.GetUtcNow() - run.LastAsked > IdleCancel)
                throw new OperationCanceledException();
            if (!firstPtm.TryGetValue(cell, out var basePtm))
                firstPtm[cell] = basePtm = FirstPtm(vobs, reader.Cells[cell].Cell);
            if (basePtm is null) continue;
            var cellStart = reader.Cells[cell].Start;
            for (var i = 0; i < read; i++)
            {
                var sector = buffer.AsSpan(i * DvdSource.SectorSize, DvdSource.SectorSize);
                if (stop is { } s && left < 0 && cell == s.Cell && reader.LastRead + i == s.Sector) left = Overrun;
                foreach (var p in ProgramStream.Packets(sector))
                {
                    if (!p.IsPrivate1 || p.SubstreamId is < 0x20 or > 0x3F) continue;
                    long? pts = p.PtsAt > 0 ? ProgramStream.ReadTimestamp(sector[p.PtsAt..]) : null;
                    if (!assemblers.TryGetValue(p.SubstreamId, out var assembler))
                        assemblers[p.SubstreamId] = assembler = new SpuDecoder.Assembler();
                    if (assembler.Idle && pts is null) continue; // the rest of a unit begun before this run's start
                    if (assembler.Add(sector[(p.PayloadAt + 1)..p.End], pts) is not { } unit) continue;
                    if (SpuDecoder.Decode(unit.Unit, unit.Pts) is not { } spu) continue;
                    var stream = p.SubstreamId - 0x20;
                    var at = Math.Round(cellStart + Ticks(unit.Pts, basePtm.Value) / 90000.0 + spu.Start, 3);
                    if (!seen.Add((stream, at))) continue;
                    var overlay = new DvdMenuOverlay(stream, at, spu.End is { } end ? Math.Round(at - spu.Start + end, 3) : null, spu.Forced,
                        spu.X, spu.Y, spu.Width, spu.Height, spu.Colours, spu.Contrasts, Convert.ToBase64String(DvdMenuPreparer.RunLength(spu.Pixels)));
                    if (!writers.TryGetValue(stream, out var writer))
                    {
                        writers[stream] = writer = new StreamWriter(
                            new FileStream($"{prefix}-s{stream}.jsonl", FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete),
                            new UTF8Encoding(false)) { AutoFlush = true };
                    }
                    writer.WriteLine(JsonSerializer.Serialize(overlay, Json));
                }
                if (left >= 0 && left-- == 0) return;
            }
        }
    }

    /// <summary>The clock of a cell's first VOBU, which the title's timeline counts the cell from (as the title stream does).</summary>
    private static uint? FirstPtm(SectorReader vobs, DvdCell cell)
    {
        var buffer = new byte[DvdSource.SectorSize];
        return vobs.Read(cell.FirstSector, buffer) > 0 && NavPack.Is(buffer) ? NavPack.Parse(buffer, cell.FirstSector).VobuStartPtm : null;
    }

    private static long Ticks(long pts, uint basePtm) => ((pts - basePtm) % (1L << 33) + (1L << 33)) % (1L << 33);

    /// <summary>Whole lines from <paramref name="offset"/> on (a line being written stays for the next ask).</summary>
    private static (List<DvdMenuOverlay> Units, long Next) ReadLines(string path, long offset)
    {
        var units = new List<DvdMenuOverlay>();
        if (!File.Exists(path)) return (units, offset);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (offset > stream.Length) offset = 0; // a run that started over
        stream.Position = offset;
        var bytes = new byte[stream.Length - offset];
        stream.ReadExactly(bytes);
        var end = Array.LastIndexOf(bytes, (byte)'\n');
        if (end < 0) return (units, offset);
        foreach (var line in Encoding.UTF8.GetString(bytes, 0, end).Split('\n'))
        {
            if (line.Length == 0) continue;
            if (JsonSerializer.Deserialize<DvdMenuOverlay>(line, Json) is { } unit) units.Add(unit);
        }
        return (units, offset + end + 1);
    }

    private static long Length(string path) => File.Exists(path) ? new FileInfo(path).Length : 0;

    public void Dispose()
    {
        _stopping.Cancel();
        _stopping.Dispose();
    }
}
