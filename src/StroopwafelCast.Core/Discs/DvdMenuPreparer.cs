using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Probing;
using StroopwafelCast.Core.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StroopwafelCast.Core.IO;

namespace StroopwafelCast.Core.Discs;

/// <summary>
/// Prepares DVD menus for the browser, once per disc copy, into <c>data/cache/discs/{file}-{stamp}/</c>: per menu cell
/// a manifest (<see cref="DvdMenuCell"/>: buttons over time, overlay bitmaps), its picture (the last frame of a still
/// as JPEG, a motion menu as H.264/AAC MP4, both at the display shape) and the music of a still (AAC).
/// <para>
/// Scan fast, prepare later: a scan only asks (<see cref="Request"/>); the pass runs in the background, one cell at a
/// time, and a menu someone opens before it got there is prepared at once (<see cref="CellAsync"/>, ~1 s per still).
/// </para>
/// </summary>
public sealed class DvdMenuPreparer(
    IDbContextFactory<StroopwafelCastDbContext> dbFactory,
    DvdCatalog catalog,
    FfmpegLocator locator,
    StroopwafelCastPaths paths,
    IOptions<StroopwafelCastOptions> options,
    ILogger<DvdMenuPreparer> logger,
    TaskBoard? board = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan FfmpegTimeout = TimeSpan.FromMinutes(2);

    private readonly Channel<bool> _requests = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    private readonly ConcurrentDictionary<string, Lazy<Task<DvdMenuCell>>> _running = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile bool _busy;

    public bool Enabled => options.Value.Discs.Prepare;

    /// <summary>The <see cref="TaskBoard"/>'s name for it.</summary>
    public const string TaskKey = "disc-menus";

    /// <summary>Whether a pass runs or is asked for.</summary>
    public bool Busy => _busy || _requests.Reader.Count > 0;

    private string Root => Path.Combine(paths.CacheDir, "discs");

    /// <summary>The folder of one disc copy's prepared menus.</summary>
    public string DirOf(Guid fileId, long size, DateTime modified) =>
        Path.Combine(Root, $"{fileId:N}-{DvdCatalog.Stamp(size, modified)}");

    /// <summary>A menu cell's key: its domain (the VMG's menus, or title set n's) and sectors in that menu VOB.</summary>
    public static string MenuKey(int vts, DvdCell cell) =>
        vts == 0 ? $"vmgm-{cell.FirstSector}-{cell.LastSector}" : $"vtsm{vts}-{cell.FirstSector}-{cell.LastSector}";

    /// <summary>Every menu cell of a disc (each once), with its domain.</summary>
    public static IEnumerable<(int Vts, DvdCell Cell, string Key)> MenuCells(DvdDisc disc)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (vts, menus) in new[] { (0, disc.Vmg.Menus) }.Concat(disc.TitleSets.Select(s => (s.Number, s.Menus))))
        foreach (var language in menus)
        foreach (var menu in language.Pgcs)
        foreach (var cell in menu.Pgc.Cells)
        {
            var key = MenuKey(vts, cell);
            if (seen.Add(key)) yield return (vts, cell, key);
        }
    }

    // ---- On demand -----------------------------------------------------------------------------

    /// <summary>A disc file's path and stamp; throws <see cref="DvdException"/> when it isn't a readable disc.</summary>
    public async Task<(string FullPath, long Size, DateTime Modified)> DiscFileAsync(Guid fileId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var file = await db.MediaFiles.AsNoTracking().Where(f => f.Id == fileId)
            .Select(f => new { f.RelativePath, f.Size, f.ModifiedAt, f.Container, f.LibraryFolderId, f.MissingSince })
            .FirstOrDefaultAsync(ct) ?? throw new DvdException("No such disc.");
        if (!DvdProbe.IsDisc(file.RelativePath)) throw new DvdException("This file isn't a disc.");
        if (file.MissingSince is not null) throw new DvdException("The disc is missing from its library folder.");
        var folder = await db.LibraryFolders.AsNoTracking().Where(f => f.Id == file.LibraryFolderId).Select(f => new { f.Path, f.IsOffline })
            .FirstOrDefaultAsync(ct) ?? throw new DvdException("No such disc.");
        if (folder.IsOffline) throw new DvdException($"The library folder {folder.Path} is offline.");
        return (Path.Combine(folder.Path, file.RelativePath), file.Size, file.ModifiedAt);
    }

    /// <summary>A prepared menu cell, preparing it now when the background pass hasn't yet.</summary>
    public async Task<DvdMenuCell> CellAsync(Guid fileId, string key, CancellationToken ct)
    {
        var (fullPath, size, modified) = await DiscFileAsync(fileId, ct);
        var dir = DirOf(fileId, size, modified);
        var manifest = Path.Combine(dir, $"cell-{key}.json");
        if (Read(manifest) is { } done) return done;

        var (source, disc) = await Task.Run(() => catalog.Get(fullPath, size, modified), ct);
        var found = MenuCells(disc).FirstOrDefault(c => c.Key == key);
        if (found.Key is null) throw new DvdException("The disc has no such menu.");
        var task = _running.GetOrAdd(manifest, _ => new Lazy<Task<DvdMenuCell>>(() => PrepareGatedAsync(source, disc, found, dir)));
        try
        {
            return await task.Value.WaitAsync(ct);
        }
        finally
        {
            if (task.Value.IsCompleted) _running.TryRemove(manifest, out _);
        }
    }

    /// <summary>A prepared file (picture or music) of a disc, or null.</summary>
    public async Task<string?> AssetAsync(Guid fileId, string name, CancellationToken ct)
    {
        if (!IsAssetName(name)) return null;
        var (_, size, modified) = await DiscFileAsync(fileId, ct);
        var path = Path.Combine(DirOf(fileId, size, modified), name);
        return File.Exists(path) ? path : null;
    }

    private static bool IsAssetName(string name) =>
        name.StartsWith("cell-", StringComparison.Ordinal) && name.Length < 80 &&
        name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.') && !name.Contains("..", StringComparison.Ordinal) &&
        Path.GetExtension(name) is ".jpg" or ".m4a" or ".mp4";

    private static DvdMenuCell? Read(string manifest)
    {
        try
        {
            return File.Exists(manifest) ? JsonSerializer.Deserialize<DvdMenuCell>(File.ReadAllText(manifest), Json) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            return null;
        }
    }

    private async Task<DvdMenuCell> PrepareGatedAsync(DvdSource source, DvdDisc disc, (int Vts, DvdCell Cell, string Key) cell, string dir)
    {
        await _gate.WaitAsync();
        try
        {
            var manifest = Path.Combine(dir, $"cell-{cell.Key}.json");
            return Read(manifest) ?? await Task.Run(() => PrepareAsync(source, disc, cell, dir));
        }
        finally
        {
            _gate.Release();
        }
    }

    // ---- Preparing one cell --------------------------------------------------------------------

    private async Task<DvdMenuCell> PrepareAsync(DvdSource source, DvdDisc disc, (int Vts, DvdCell Cell, string Key) entry, string dir)
    {
        var (vts, cell, key) = entry;
        Directory.CreateDirectory(dir);
        var video = vts == 0 ? disc.Vmg.MenuVideo : disc.TitleSet(vts).MenuVideo;
        var (width, height) = DisplaySize(video);
        var read = ReadCell(source.Vobs(vts, menu: true), cell, Path.Combine(dir, $"cell-{key}.mpg.part"));

        string? picture = null, audio = null;
        try
        {
            if (read.Frames > 0)
            {
                var ffmpeg = locator.FfmpegPath ?? throw new DvdException("ffmpeg isn't available.");
                var scale = $"bwdif=0:-1:1,scale={width}:{height},setsar=1";
                List<string> args = ["-nostdin", "-hide_banner", "-v", "error", "-y", "-f", "mpeg", "-i", read.Path];
                if (read.Frames <= 25)
                {
                    // A still: the last frame is what a player holds. Its music, if any, separately.
                    picture = $"cell-{key}.jpg";
                    args.AddRange(["-map", "0:v:0", "-vf", scale, "-update", "1", "-q:v", "2", Path.Combine(dir, picture)]);
                    if (read.HasAudio)
                    {
                        audio = $"cell-{key}.m4a";
                        args.AddRange(["-map", "0:a:0", "-vn", "-c:a", "aac", "-b:a", "192k", "-ac", "2", "-movflags", "+faststart", Path.Combine(dir, audio)]);
                    }
                }
                else
                {
                    picture = $"cell-{key}.mp4";
                    args.AddRange(["-map", "0:v:0", "-map", "0:a:0?", "-vf", scale, "-c:v", "libx264", "-preset", "veryfast", "-crf", "20",
                        "-pix_fmt", "yuv420p", "-g", "25", "-c:a", "aac", "-b:a", "192k", "-ac", "2", "-movflags", "+faststart"]);
                    // The sound as long as the picture (padded or cut), so a menu that loops doesn't drift or leave a gap.
                    if (read.HasAudio) args.AddRange(["-af", "apad", "-shortest"]);
                    args.Add(Path.Combine(dir, picture));
                }
                await RunAsync(ffmpeg, args);
            }
        }
        finally
        {
            try { File.Delete(read.Path); } catch (IOException) { }
        }

        var prepared = new DvdMenuCell(key, cell.Duration, read.Frames <= 25, picture, audio, width, height, video.Width, video.Height,
            read.Highlights, read.Overlays);
        var manifest = Path.Combine(dir, $"cell-{key}.json");
        File.WriteAllText(manifest + ".part", JsonSerializer.Serialize(prepared, Json));
        SharedFile.Replace(manifest + ".part", manifest);
        return prepared;
    }

    private sealed record CellRead(string Path, int Frames, bool HasAudio, List<DvdMenuHighlight> Highlights, List<DvdMenuOverlay> Overlays);

    /// <summary>
    /// Reads a menu cell once: its buttons from the NAV packs, its overlays from the subpicture streams, and its video
    /// and first audio stream into a program stream file for ffmpeg.
    /// </summary>
    private static CellRead ReadCell(SectorReader vobs, DvdCell cell, string output)
    {
        var highlights = new List<DvdMenuHighlight>();
        var overlays = new List<DvdMenuOverlay>();
        var assemblers = new Dictionary<int, SpuDecoder.Assembler>();
        uint? basePtm = null;
        var frames = 0;
        (int Id, int Sub)? audio = null;
        string? lastHighlight = null;

        using var file = new FileStream(output, FileMode.Create, FileAccess.Write, FileShare.None);
        foreach (var chunk in vobs.ReadRange(cell.FirstSector, cell.LastSector, 64))
        {
            for (var at = 0; at < chunk.Length; at += DvdSource.SectorSize)
            {
                var sector = chunk.Span.Slice(at, DvdSource.SectorSize);
                if (NavPack.Is(sector))
                {
                    var nav = NavPack.Parse(sector, cell.FirstSector);
                    basePtm ??= nav.VobuStartPtm;
                    if (nav.Highlight is { } hl && nav.HighlightStatus is 1 or 3)
                    {
                        var highlight = ToHighlight(hl, basePtm.Value);
                        var signature = JsonSerializer.Serialize(highlight with { Start = 0, End = null, SelectEnd = null });
                        if (signature != lastHighlight) highlights.Add(highlight);
                        lastHighlight = signature;
                    }
                    continue;
                }
                var keep = false;
                foreach (var p in ProgramStream.Packets(sector))
                {
                    if (p.IsVideo)
                    {
                        keep = true;
                        frames += CountPictures(sector[p.PayloadAt..p.End]);
                    }
                    else if (p.IsPrivate1 && p.SubstreamId is >= 0x20 and <= 0x3F)
                    {
                        long? pts = p.PtsAt > 0 ? ProgramStream.ReadTimestamp(sector[p.PtsAt..]) : null;
                        if (!assemblers.TryGetValue(p.SubstreamId, out var assembler))
                            assemblers[p.SubstreamId] = assembler = new SpuDecoder.Assembler();
                        if (assembler.Add(sector[(p.PayloadAt + 1)..p.End], pts) is { } unit &&
                            SpuDecoder.Decode(unit.Unit, unit.Pts) is { } spu)
                            overlays.Add(ToOverlay(spu, p.SubstreamId - 0x20, basePtm ?? (uint)unit.Pts));
                    }
                    else if (IsAudio(p) is { } id && (audio is null || audio == id))
                    {
                        audio = id;
                        keep = true;
                    }
                }
                if (keep) file.Write(sector);
            }
        }
        return new CellRead(output, frames, audio is not null, highlights, overlays);
    }

    private static (int, int)? IsAudio(PesPacket p)
    {
        if (p.IsMpegAudio) return (p.StreamId, -1);
        if (p.IsPrivate1 && p.SubstreamId is >= 0x80 and <= 0x8F or >= 0xA0 and <= 0xA7) return (p.StreamId, p.SubstreamId);
        return null;
    }

    private static int CountPictures(ReadOnlySpan<byte> payload)
    {
        var count = 0;
        for (var i = 0; i + 3 < payload.Length; i++)
            if (payload[i] == 0 && payload[i + 1] == 0 && payload[i + 2] == 1 && payload[i + 3] == 0) count++;
        return count;
    }

    private static double Seconds(long ptm, uint basePtm) => Math.Round(((ptm - basePtm + (1L << 33)) % (1L << 33)) / 90000.0, 3);

    private static DvdMenuHighlight ToHighlight(NavHighlight hl, uint basePtm) => new(
        Seconds(hl.StartPtm, basePtm),
        hl.EndPtm == uint.MaxValue ? null : Seconds(hl.EndPtm, basePtm),
        hl.SelectEndPtm == uint.MaxValue ? null : Seconds(hl.SelectEndPtm, basePtm),
        hl.ForcedSelect, hl.ForcedActivate,
        hl.Colours.Select(c => new DvdMenuColours(c.Select, c.Action)).ToList(),
        hl.Groups.Select(g => new DvdMenuButtonGroup(g.DisplayType, g.Buttons.Select(b => new DvdMenuButton(
            b.Number, b.ColourTable, b.X1, b.Y1, b.X2, b.Y2, b.AutoAction, b.Up, b.Down, b.Left, b.Right,
            Convert.ToHexString(b.Command).ToLowerInvariant())).ToList())).ToList());

    private static DvdMenuOverlay ToOverlay(Subpicture spu, int stream, uint basePtm)
    {
        var start = Seconds(spu.Pts, basePtm);
        return new DvdMenuOverlay(stream, Math.Round(start + spu.Start, 3), spu.End is { } end ? Math.Round(start + end, 3) : null,
            spu.Forced, spu.X, spu.Y, spu.Width, spu.Height, spu.Colours, spu.Contrasts, Convert.ToBase64String(RunLength(spu.Pixels)));
    }

    /// <summary>(value, run − 1) byte pairs: a menu overlay is mostly empty, so ~400 KB of pixels becomes a few KB.</summary>
    internal static byte[] RunLength(byte[] pixels)
    {
        var output = new List<byte>(4096);
        for (var i = 0; i < pixels.Length;)
        {
            var value = pixels[i];
            var run = 1;
            while (run < 256 && i + run < pixels.Length && pixels[i + run] == value) run++;
            output.Add(value);
            output.Add((byte)(run - 1));
            i += run;
        }
        return [.. output];
    }

    /// <summary>The picture's display size in square pixels: 16:9 or 4:3 at the frame's height.</summary>
    internal static (int Width, int Height) DisplaySize(DvdVideoAttributes video)
    {
        var height = video.Pal ? 576 : 480;
        var width = video.Widescreen ? (int)Math.Round(height * 16 / 9.0 / 2) * 2 : height * 4 / 3;
        return (width, height);
    }

    private static async Task RunAsync(string ffmpeg, List<string> args)
    {
        var psi = new ProcessStartInfo(ffmpeg) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi.Utf8()) ?? throw new DvdException("Could not start ffmpeg.");
        try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        var errors = process.StandardError.ReadToEndAsync();
        _ = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
        using var timeout = new CancellationTokenSource(FfmpegTimeout);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw new DvdException("ffmpeg took too long preparing a menu.");
        }
        if (process.ExitCode != 0) throw new DvdException($"ffmpeg couldn't prepare a menu: {(await errors).Trim()}");
    }

    // ---- In the background ---------------------------------------------------------------------

    /// <summary>Asks for a pass over every disc; returns at once.</summary>
    public void Request()
    {
        if (Enabled) _requests.Writer.TryWrite(true);
    }

    /// <summary>Runs passes as they're asked for until <paramref name="stoppingToken"/> fires.</summary>
    public async Task RunAsync(CancellationToken stoppingToken)
    {
        if (!Enabled) return;
        try
        {
            while (await _requests.Reader.WaitToReadAsync(stoppingToken))
            {
                _requests.Reader.TryRead(out _);
                _busy = true;
                try
                {
                    await PassAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Preparing DVD menus failed");
                }
                finally
                {
                    _busy = false;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }

    /// <summary>For tests: waits until no pass is running or asked for.</summary>
    public async Task WaitForIdleAsync(TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        while ((_busy || _requests.Reader.Count > 0) && DateTime.UtcNow < until) await Task.Delay(50);
    }

    private async Task PassAsync(CancellationToken ct)
    {
        List<(Guid Id, string Title, string Path, long Size, DateTime Modified)> discs;
        HashSet<string> live;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            var files = await db.MediaFiles.AsNoTracking()
                    .Where(f => (f.Container == "dvd" || f.Container == "bluray") && f.MissingSince == null && f.ProbeError == null)
                    .Join(db.LibraryFolders.Where(l => !l.IsOffline), f => f.LibraryFolderId, l => l.Id,
                        (f, l) => new { f.Id, f.Container, Folder = l.Path, f.RelativePath, f.Size, f.ModifiedAt, f.Item.Title })
                    .ToListAsync(ct);
            // A Blu-ray has no menus to prepare, only the pictures of its extras (DiscExtras).
            live = files.Select(f => Path.GetFileName(DirOf(f.Id, f.Size, f.ModifiedAt))).ToHashSet(StringComparer.Ordinal);
            discs = files.Where(f => f.Container == "dvd").Select(f => (f.Id, f.Title, Path.Combine(f.Folder, f.RelativePath), f.Size, f.ModifiedAt)).ToList();
        }
        Sweep(live);

        using var run = board?.Begin(TaskKey);
        var pages = 0;
        var failed = 0;
        var done = 0;
        foreach (var (id, title, fullPath, size, modified) in discs)
        {
            ct.ThrowIfCancellationRequested();
            run?.Report(done++, discs.Count);
            var dir = DirOf(id, size, modified);
            try
            {
                var (source, disc) = catalog.Get(fullPath, size, modified);
                var prepared = 0;
                var cells = MenuCells(disc).ToList();
                for (var i = 0; i < cells.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    run?.Item(title, i, cells.Count);
                    var cell = cells[i];
                    if (File.Exists(Path.Combine(dir, $"cell-{cell.Key}.json"))) continue;
                    await PrepareGatedAsync(source, disc, cell, dir);
                    prepared++;
                }
                if (prepared > 0) logger.LogInformation("Prepared {Count} menu pages of {Path}", prepared, fullPath);
                pages += prepared;
            }
            catch (Exception ex) when (ex is DvdException or IOException or UnauthorizedAccessException)
            {
                logger.LogWarning("Couldn't prepare the menus of {Path}: {Error}", fullPath, ex.Message);
                failed++;
            }
        }
        run?.Finish(failed > 0 ? TaskResult.Partial : TaskResult.Ok,
            (pages > 0 ? $"{pages} menu pages prepared" : "Nothing new to prepare") + (failed > 0 ? $"; {failed} of {discs.Count} discs failed" : ""));
    }

    /// <summary>
    /// Removes every prepared menu (Administration → System → Status), waiting for a page being prepared, and asks for a
    /// pass that prepares them again. Returns the bytes freed.
    /// </summary>
    public async Task<long> ClearAsync()
    {
        var before = CacheFiles.Size(Root).Bytes;
        await _gate.WaitAsync();
        try
        {
            Sweep([]);
        }
        finally
        {
            _gate.Release();
        }
        Request();
        return Math.Max(0, before - CacheFiles.Size(Root).Bytes);
    }

    /// <summary>Removes the prepared menus of discs that are gone or changed.</summary>
    private void Sweep(HashSet<string> live)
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
