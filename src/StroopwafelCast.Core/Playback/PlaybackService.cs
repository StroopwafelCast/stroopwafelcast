using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Discs;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Probing;
using StroopwafelCast.Core.Trickplay;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using StroopwafelCast.Core.IO;

namespace StroopwafelCast.Core.Playback;

public enum SourceProblem
{
    NotFound,
    Missing,
    Offline,
    Unreadable,
}

public sealed class PlaybackException(SourceProblem problem, string message) : Exception(message)
{
    public SourceProblem Problem { get; } = problem;
}

/// <summary>A file ready to play. Times are file-relative: ffprobe's absolute times minus <see cref="StartTime"/>.</summary>
public sealed record PlaybackSource(MediaFile File, string FullPath, IReadOnlyList<ProbeStream> Streams, DiscTitle? Disc = null,
    BlurayDisc? Bluray = null)
{
    public double StartTime => Disc is null ? (File.StartTimeTicks ?? 0) / (double)TimeSpan.TicksPerSecond : 0;
    public double Duration => Disc?.Duration ?? (File.DurationTicks ?? 0) / (double)TimeSpan.TicksPerSecond;

    /// <summary>
    /// The source isn't a file ffmpeg can open: it's read by our own disc readers and fed to ffmpeg's stdin (<see cref="OpenPipe"/>).
    /// A Blu-ray is otherwise played like any file (its picture copied or converted); a DVD has titles, angles and menus.
    /// </summary>
    public bool Piped => Disc is not null || Bluray is not null;

    /// <summary>The title of a Blu-ray's video besides the film ("0:121"); <see cref="File"/> then describes that video.</summary>
    public DvdTitleRef? BlurayExtra => Bluray is { IsMain: false } bluray ? DvdTitleRef.OfPlaylist(bluray.Playlist) : null;

    /// <summary>What ffmpeg reads from its stdin for <paramref name="request"/>, and the time in the film it starts at.</summary>
    public (Stream Stream, double StartTime) OpenPipe(RemuxRequest request)
    {
        if (Bluray is { } bluray)
        {
            var audio = request.Whole is { } whole ? whole.Tracks.Select(t => t.Audio.Index).ToList() : [request.Audio.Index];
            var subtitle = request.Transcode?.Burn?.StreamIndex;
            if (request.Whole is null) bluray.Watching = request.Start;
            var film = new BlurayStream(bluray,
                bluray.Tracks.Where(t => t.Type == "video" || t.Type == "audio" && audio.Contains(t.Index) || t.Index == subtitle).ToList(), request.Start);
            return (film, film.StartTime);
        }
        var disc = Disc ?? throw new InvalidOperationException("The source is a file.");
        var title = request.Whole is not null
            ? disc.OpenAll(request.Start)
            : disc.Open(request.Start, request.Audio.Index, request.Transcode?.Burn?.DiscSubpicture);
        return (title, title.StartTime);
    }

    /// <summary>The chapters to show: the disc title's, else the file's.</summary>
    public IReadOnlyList<Chapter> Chapters => Disc?.Chapters ?? ProbeResults.Chapters(File);
    public ProbeStream? Video => Streams.FirstOrDefault(s => s.Type == "video");
    public IEnumerable<ProbeStream> Audio => Streams.Where(s => s.Type == "audio");

    /// <summary>The track a browser plays by default: the default-flagged one, else the first.</summary>
    public ProbeStream? DefaultAudio => Audio.FirstOrDefault(s => s.Default) ?? Audio.FirstOrDefault();
}

/// <summary>
/// A title of a DVD to play: its program chain, fed to ffmpeg's stdin by <see cref="DvdTitleStream"/> (from the VOBU
/// at or before the start, so a stream starts there and ffmpeg trims to the exact start). <see cref="Angle"/>: the angle
/// played in its angle blocks (1 to <see cref="Angles"/>).
/// </summary>
public sealed record DiscTitle(
    DvdSource Source, DvdDisc Disc, DvdTitleRef Title, bool IsMain, double Duration, IReadOnlyList<Chapter> Chapters, int Angle = 1, int Angles = 1)
{
    public DvdPgc Pgc => Disc.TitleSet(Title.Vts).Pgcs[Title.Pgcn - 1];

    /// <param name="audioIndex">The audio stream's index as <see cref="DvdProbe.ForTitle"/> numbers it.</param>
    /// <param name="subpicture">A physical subpicture stream to keep too (drawn in by the transcode).</param>
    public DvdTitleStream Open(double start, int audioIndex, int? subpicture = null) =>
        new(Source, Disc.TitleSet(Title.Vts), Title.Pgcn, DvdProbe.AudioStreamOf(audioIndex), start, Angle, subpicture);

    /// <summary>The title with every audio stream it has (a download's), from <paramref name="start"/>.</summary>
    public DvdTitleStream OpenAll(double start) =>
        new(Source, Disc.TitleSet(Title.Vts), Title.Pgcn, AudioStreams, start, Angle);

    /// <summary>The title's logical audio streams (0–7), as <see cref="DvdProbe.ForTitle"/> lists them.</summary>
    public IReadOnlyList<int> AudioStreams =>
        [.. Enumerable.Range(0, 8).Where(i => Pgc.AudioStreams[i] is not null && i < Disc.TitleSet(Title.Vts).Audio.Count)];

    /// <summary>The id ffmpeg's demuxer gives the audio stream behind a <see cref="DvdProbe.ForTitle"/> stream index.</summary>
    public int FfmpegAudioId(int audioIndex) => DvdTitleStream.FfmpegId(Disc.TitleSet(Title.Vts), Pgc, DvdProbe.AudioStreamOf(audioIndex));
}

/// <summary>Finds the file to play for an item and the keyframe a converted stream starts from.</summary>
public sealed class PlaybackService(
    IDbContextFactory<StroopwafelCastDbContext> dbFactory, FfprobeService ffprobe, FfmpegLocator locator, DvdCatalog discs, BlurayCatalog blurays,
    ILogger<PlaybackService> logger)
{
    private static readonly TimeSpan KeyframeTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan CanvasTimeout = TimeSpan.FromSeconds(15);

    /// <summary>Picture subtitle codecs ffmpeg can draw into the video.</summary>
    public static readonly IReadOnlySet<string> BurnableCodecs = new HashSet<string> { "hdmv_pgs_subtitle", "dvd_subtitle", "dvb_subtitle", "xsub" };

    /// <summary>PGS presentation sizes by file, track and file date: finding the first packet takes ~0.2 s over the NAS.</summary>
    private readonly ConcurrentDictionary<(Guid, int, DateTime), (int Width, int Height)> _pgsCanvases = new();

    /// <summary>
    /// The item's file (the chosen one, else the largest that's there). Files probed before M4 are probed again first
    /// (0.1 s), so the level, frame rate and start time are known.
    /// </summary>
    public async Task<PlaybackSource> ForItemAsync(Guid itemId, Guid? fileId, CancellationToken ct, DvdTitleRef? title = null, int angle = 1)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var files = await db.MediaFiles.AsNoTracking().Where(f => f.ItemId == itemId)
            .OrderBy(f => f.MissingSince != null).ThenByDescending(f => f.Size)
            .Select(f => new { f.Id, f.Container }).ToListAsync(ct);
        if (files.Count == 0) throw new PlaybackException(SourceProblem.NotFound, "This item has no video file.");
        // A title is on the item's disc, which needn't be its largest file.
        var disc = title is { } t ? files.FirstOrDefault(f => f.Container == (t.Playlist is null ? "dvd" : "bluray")) : null;
        var chosen = fileId is { } id && files.Any(f => f.Id == id) ? id : (disc ?? files[0]).Id;
        return await ForFileAsync(chosen, ct, title, angle);
    }

    /// <param name="title">For a disc: the title to play (default: the main title, or a Blu-ray's film).</param>
    /// <param name="angle">For a DVD: the angle played in the title's angle blocks.</param>
    public async Task<PlaybackSource> ForFileAsync(Guid fileId, CancellationToken ct, DvdTitleRef? title = null, int angle = 1)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var file = await db.MediaFiles.Include(f => f.Item).FirstOrDefaultAsync(f => f.Id == fileId, ct)
            ?? throw new PlaybackException(SourceProblem.NotFound, "File not found.");
        var folder = await db.LibraryFolders.AsNoTracking().FirstOrDefaultAsync(f => f.Id == file.LibraryFolderId, ct)
            ?? throw new PlaybackException(SourceProblem.NotFound, "File not found.");
        if (folder.IsOffline)
            throw new PlaybackException(SourceProblem.Offline, $"The library folder {folder.Path} is offline.");
        if (file.MissingSince is not null)
            throw new PlaybackException(SourceProblem.Missing, "The file is missing from disk.");
        var fullPath = Path.Combine(folder.Path, file.RelativePath);
        if (DvdProbe.IsDisc(file.RelativePath)) return await ForDiscAsync(db, file, fullPath, title, angle, ct);

        // Read now what the scan hasn't read yet (a first scan probes after fetching metadata, so a new library's films
        // show before they're read: a minute or more over a NAS) or read with an older probe version (~0.15 s).
        if ((file.LastProbedAt is null || file.ProbeVersion < FfprobeService.CurrentVersion) && ffprobe.IsAvailable)
        {
            try
            {
                var result = await ffprobe.ProbeAsync(fullPath, ct);
                ProbeResults.Apply(file, Path.GetFileName(fullPath), result);
                // As the scan records it (LibraryScanner.SaveProbesAsync), so it doesn't read the file again.
                file.LastProbedAt = DateTime.UtcNow;
                file.ProbeError = null;
                if (file.Item.RuntimeTicks is null && result.DurationTicks is { } ticks)
                    file.Item.RuntimeTicks = ticks;
                await db.SaveChangesAsync(ct);
            }
            catch (Exception ex) when (ex is ProbeException or System.Text.Json.JsonException)
            {
                // Played as the last probe read it (a bad answer must not stop playback).
                logger.LogWarning("Re-probing {Path} failed: {Error}", file.RelativePath, ex.Message);
            }
        }
        if (file.StreamsJson is null || file.ProbeError is not null)
            throw new PlaybackException(SourceProblem.Unreadable, file.ProbeError is null ? "The file hasn't been read yet." : $"The file couldn't be read: {file.ProbeError}");
        return new PlaybackSource(file, fullPath, ProbeResults.Streams(file));
    }

    /// <summary>
    /// A DVD: read from its info files (when the scan hasn't, or read it with an older version), then the title asked for
    /// or the main title. A Blu-ray image: its main film, or the playlist asked for.
    /// </summary>
    private async Task<PlaybackSource> ForDiscAsync(StroopwafelCastDbContext db, MediaFile file, string fullPath, DvdTitleRef? title, int angle, CancellationToken ct)
    {
        if (file.LastProbedAt is null || file.ProbeVersion < FfprobeService.CurrentVersion)
        {
            try
            {
                var result = await Task.Run(() => ProbeDiscAsync(file, fullPath, ct), ct);
                ProbeResults.Apply(file, Path.GetFileName(fullPath), result);
                file.ProbeError = null;
                if (file.Item.RuntimeTicks is null && result.DurationTicks is { } ticks) file.Item.RuntimeTicks = ticks;
            }
            catch (Exception ex) when (ex is DvdException or ProbeException or IOException or UnauthorizedAccessException or JsonException)
            {
                file.ProbeError = ex.Message;
            }
            file.LastProbedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
        }
        if (file.ProbeError is not null)
            throw new PlaybackException(SourceProblem.Unreadable, $"The disc couldn't be read: {file.ProbeError}");
        try
        {
            if (file.Container == "bluray")
            {
                if (title is { Playlist: null }) throw new DvdException($"The disc has no title {title}.");
                var bluray = await Task.Run(() => blurays.Get(fullPath, file.Size, file.ModifiedAt, title?.Playlist), ct);
                if (bluray.IsMain) return new PlaybackSource(file, fullPath, ProbeResults.Streams(file), Bluray: bluray);
                // The row describes the film: the same file with this video's details (never saved).
                var details = await bluray.DetailsAsync(ffprobe, ct);
                var video = new MediaFile
                {
                    Id = file.Id, ItemId = file.ItemId, Item = file.Item, LibraryFolderId = file.LibraryFolderId,
                    RelativePath = file.RelativePath, Size = file.Size, ModifiedAt = file.ModifiedAt,
                };
                ProbeResults.Apply(video, Path.GetFileName(fullPath), details);
                return new PlaybackSource(video, fullPath, details.Streams, Bluray: bluray);
            }
            var (source, disc) = await Task.Run(() => discs.Get(fullPath, file.Size, file.ModifiedAt), ct);
            var main = DvdProbe.MainTitle(disc) ?? throw new DvdException("The disc has no titles to play.");
            var chosen = title ?? main;
            var probe = DvdProbe.ForTitle(disc, chosen);
            var duration = (probe.DurationTicks ?? 0) / (double)TimeSpan.TicksPerSecond;
            var angles = DvdCellReader.AnglesOf(disc.TitleSet(chosen.Vts).Pgcs[chosen.Pgcn - 1]);
            return new PlaybackSource(file, fullPath, probe.Streams,
                new DiscTitle(source, disc, chosen, chosen == main, duration, ProbeResults.Chapters(probe), Math.Clamp(angle, 1, angles), angles));
        }
        catch (Exception ex) when (ex is DvdException or ProbeException or IOException or UnauthorizedAccessException or JsonException)
        {
            throw new PlaybackException(SourceProblem.Unreadable, $"The disc couldn't be read: {ex.Message}");
        }
    }

    /// <summary>Reads a disc the way a probe reads a file: its main title or film as streams, duration and chapters.</summary>
    private async Task<ProbeResult> ProbeDiscAsync(MediaFile file, string fullPath, CancellationToken ct)
    {
        try
        {
            var (source, disc) = discs.Get(fullPath, file.Size, file.ModifiedAt);
            return DvdProbe.Probe(source, disc).Result;
        }
        catch (BlurayImageException)
        {
            return await blurays.Get(fullPath, file.Size, file.ModifiedAt).ProbeAsync(ffprobe, ct);
        }
    }

    /// <summary>
    /// The last video keyframe at or before <paramref name="t"/> (file-relative seconds): a converted stream with the
    /// video copied can only start there. MKV and MP4 answer from their index with one packet. Otherwise it reads the packets
    /// of a 6 s window, then of 30 s. It gives up after 8 s and returns <paramref name="t"/>.
    /// </summary>
    public async Task<double> KeyframeAsync(PlaybackSource source, double t, CancellationToken ct)
    {
        t = Math.Clamp(t, 0, Math.Max(0, source.Duration - 1));
        if (source.Disc is not null) return t; // discs are always transcoded, which starts anywhere
        if (source.Bluray is { } bluray) return bluray.KeyframeAt(t); // the disc's own seek table
        if (t < 0.5 || source.Video is not { } video || locator.FfprobePath is not { } ffprobePath) return t;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(KeyframeTimeout);
        var absolute = t + source.StartTime;
        try
        {
            // One packet: the container's index leads straight to the keyframe. Then every packet of a window.
            foreach (var window in new[] { 0.0, 6.0, 30.0 })
            {
                var indexed = window == 0;
                if (indexed && !TrickplayPlan.QuickOpen(source.File.Container)) continue;
                var output = await RunAsync(ffprobePath, KeyframeArguments(source.FullPath, video.Index, absolute, window), timeout.Token);
                if (LastKeyframe(output, absolute) is { } keyframe) return Math.Max(0, keyframe - source.StartTime);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogDebug("No keyframe found near {Time} in {Path} within {Timeout}", t, source.File.RelativePath, KeyframeTimeout);
        }
        return t;
    }

    /// <summary>
    /// ffprobe's arguments to list packets of a video stream: those of the <paramref name="window"/> seconds before
    /// <paramref name="at"/> (container time), or with no window only the packet that the container's index points to.
    /// </summary>
    public static string[] KeyframeArguments(string path, int stream, double at, double window)
    {
        var interval = window > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{Math.Max(0, at - window):0.###}%{at + 0.5:0.###}")
            : string.Create(CultureInfo.InvariantCulture, $"{at:0.###}%+#1");
        string[] open = window > 0 ? [] : ["-probesize", "32768", "-analyzeduration", "0"];
        return
        [
            "-v", "error", .. open, "-select_streams", stream.ToString(CultureInfo.InvariantCulture),
            "-show_entries", "packet=pts_time,flags", "-of", "csv=p=0", "-read_intervals", interval, "file:" + path,
        ];
    }

    /// <summary>The last keyframe at or before <paramref name="at"/> in ffprobe's list of packets, or null.</summary>
    public static double? LastKeyframe(string packets, double at)
    {
        double? best = null;
        foreach (var line in packets.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split(',');
            if (parts.Length < 2 || !parts[1].Contains('K', StringComparison.Ordinal)) continue;
            if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var pts) || pts > at + 0.001) continue;
            if (best is null || pts > best) best = pts;
        }
        return best;
    }

    /// <summary>Whether a subtitle track can be burned in: a picture track in a format ffmpeg draws.</summary>
    public static bool CanBurn(PlaybackSource source, SubtitleTrack track) =>
        !track.IsText && (track.Sidecar is { Format: SidecarFormat.Image }
            || track.StreamIndex is { } index && source.Streams.FirstOrDefault(s => s.Index == index)?.Codec is { } codec && BurnableCodecs.Contains(codec));

    /// <summary>
    /// What a picture subtitle needs to be drawn into the video where it was authored: its input (an embedded stream,
    /// or a <c>.sup</c> / VobSub <c>.idx</c> file next to the video) and its frame size (PGS: from the first
    /// presentation segment, defaulting to 1920×1080 like every Blu-ray; DVD: the probed canvas or the .idx size).
    /// </summary>
    public async Task<BurnIn?> BurnInAsync(PlaybackSource source, SubtitleTrack track, CancellationToken ct)
    {
        if (source.Disc is { } disc)
        {
            // A DVD title's subtitles: in the disc pipe, on the frame's storage size, coloured by the title's palette.
            var vts = disc.Disc.TitleSet(disc.Title.Vts);
            return track.DiscStream is { } logical && DvdColours.Physical(disc.Pgc, vts.Video, logical) is { } physical
                ? new BurnIn(null, null, vts.Video.Width, vts.Video.Height, DiscSubpicture: physical,
                    Palette: disc.Pgc.Palette.Select(DvdColours.Rgb).ToList())
                : null;
        }
        if (!CanBurn(source, track)) return null;
        if (track.StreamIndex is { } index)
        {
            var stream = source.Streams.First(s => s.Index == index);
            if (source.Bluray is not null) return new BurnIn(index, null, 1920, 1080); // in the pipe; every Blu-ray's frame
            if (stream.Codec == "hdmv_pgs_subtitle")
            {
                var (width, height) = await PgsCanvasAsync(source, index, ct) ?? (1920, 1080);
                return new BurnIn(index, null, width, height);
            }
            return new BurnIn(index, null, stream.Width ?? source.Video?.Width ?? 720, stream.Height ?? source.Video?.Height ?? 576);
        }

        var sidecar = track.Sidecar!;
        var path = Path.Combine(Path.GetDirectoryName(source.FullPath)!, sidecar.RelativePath);
        try
        {
            return await Task.Run(() =>
            {
                if (path.EndsWith(".sup", StringComparison.OrdinalIgnoreCase))
                {
                    var head = new byte[64];
                    using var file = File.OpenRead(path);
                    var read = file.Read(head);
                    var (w, h) = TranscodePlan.PgsCanvas(head.AsSpan(0, read)) ?? (1920, 1080);
                    return new BurnIn(null, path, w, h, TranscodePlan.SupStart(head.AsSpan(0, read)));
                }
                // VobSub: ffmpeg opens the .idx, which names the .sub.
                var idx = Directory.EnumerateFiles(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + ".*")
                    .FirstOrDefault(f => f.EndsWith(".idx", StringComparison.OrdinalIgnoreCase));
                if (idx is null) return null;
                using var reader = new StreamReader(idx);
                var text = new char[16 * 1024];
                var length = reader.Read(text);
                var content = new string(text, 0, length);
                var (cw, ch) = TranscodePlan.IdxCanvas(content) ?? (720, 576);
                return new BurnIn(null, idx, cw, ch, TranscodePlan.IdxStart(content));
            }, ct).WaitAsync(TimeSpan.FromSeconds(5), ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException)
        {
            logger.LogWarning("Reading the subtitle file {Path} failed: {Error}", sidecar.RelativePath, ex.Message);
            return null;
        }
    }

    /// <summary>The first PGS packet's presentation size (ffprobe skips the video data to it).</summary>
    private async Task<(int Width, int Height)?> PgsCanvasAsync(PlaybackSource source, int index, CancellationToken ct)
    {
        var key = (source.File.Id, index, source.File.ModifiedAt);
        if (_pgsCanvases.TryGetValue(key, out var known)) return known;
        if (locator.FfprobePath is not { } ffprobePath) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(CanvasTimeout);
        try
        {
            var json = await RunAsync(ffprobePath,
                ["-v", "error", "-select_streams", index.ToString(CultureInfo.InvariantCulture), "-show_entries", "packet=data", "-show_data",
                 "-read_intervals", "%+#1", "-of", "json", "file:" + source.FullPath], timeout.Token);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("packets", out var packets) || packets.GetArrayLength() == 0
                || !packets[0].TryGetProperty("data", out var data) || data.GetString() is not { } dump) return null;
            if (TranscodePlan.PgsCanvas(HexDump(dump)) is not { } canvas) return null;
            _pgsCanvases[key] = canvas;
            return canvas;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or System.ComponentModel.Win32Exception
            || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogDebug("No PGS size found for track {Index} of {Path}", index, source.File.RelativePath);
            return null;
        }
    }

    /// <summary>ffprobe's "00000000: 1600 1307 8004 3810 ...  ......" lines → bytes.</summary>
    internal static byte[] HexDump(string dump)
    {
        var bytes = new List<byte>();
        foreach (var raw in dump.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var colon = raw.IndexOf(':');
            if (colon < 0) continue;
            var rest = raw[(colon + 1)..];
            var text = rest.IndexOf("  ", 1, StringComparison.Ordinal) is var gap and > 0 ? rest[..gap] : rest;
            var hex = text.Replace(" ", "", StringComparison.Ordinal);
            for (var i = 0; i + 1 < hex.Length; i += 2)
                if (byte.TryParse(hex.AsSpan(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b)) bytes.Add(b);
        }
        return [.. bytes];
    }

    private static async Task<string> RunAsync(string exe, string[] args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi.Utf8()) ?? throw new InvalidOperationException($"Could not start {exe}.");
        try
        {
            var stdout = process.StandardOutput.ReadToEndAsync(ct);
            var stderr = process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);
            await stderr;
            return await stdout;
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            }
        }
    }
}
