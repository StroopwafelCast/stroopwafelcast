using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Discs;
using StroopwafelCast.Core.Naming;
using StroopwafelCast.Core.Probing;
using Microsoft.Extensions.Logging;
using StroopwafelCast.Core.IO;

namespace StroopwafelCast.Core.Playback;

/// <param name="DiscStream">A DVD title's logical subpicture stream (0–31): drawn by the player, or into the picture.</param>
public sealed record SubtitleTrack(
    string Key, bool IsText, bool External, Language? Language, string Label, bool Forced, bool IsDefault, int? StreamIndex, Sidecar? Sidecar,
    int? DiscStream = null);

public enum SubtitleState
{
    Ready,
    Extracting,
    Failed,
}

public sealed record SubtitleStatus(SubtitleState State, string? Message = null);

/// <summary>
/// The subtitles of a file and their WebVTT. Sidecar SRT is converted on every request (small, and a replaced file shows
/// at once); other sidecars go through ffmpeg and are cached by their own size and date. Embedded text tracks need
/// the whole file read, so they're extracted on first use: one ffmpeg pass writes all of a file's text tracks to
/// <c>cache/subtitles</c>, flushing as it goes, so the player can show what's there while it runs. The same pass copies
/// the picture tracks the player draws (PGS to <c>.sup</c>, DVD to an MPEG program stream), which are decoded page by
/// page when asked for (<see cref="PicturesAsync"/>). One extraction at a time; it's stopped when nobody has asked for a
/// minute, and a failure is remembered for ten minutes.
/// </summary>
public sealed class SubtitleService(StroopwafelCastPaths paths, FfmpegLocator locator, TimeProvider time, ILogger<SubtitleService> logger) : IAsyncDisposable
{
    public static TimeSpan IdleCancel { get; set; } = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan FailureMemory = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan ListTimeout = TimeSpan.FromSeconds(5);
    private static readonly HashSet<string> TextCodecs = ["subrip", "ass", "ssa", "mov_text", "webvtt", "text"];

    /// <summary>Picture subtitles the player draws (the rest, DVB and XSUB, are drawn into the video by a transcode).</summary>
    public static readonly IReadOnlySet<string> DrawnCodecs = new HashSet<string> { "hdmv_pgs_subtitle", "dvd_subtitle" };

    /// <summary>
    /// Seconds added to a copied picture track's times: ffmpeg's program stream muxer moves the first packets of a track
    /// starting near 0 (by half a second), but leaves times past its preload alone.
    /// </summary>
    private const double PictureShift = 10;

    /// <summary>How much of a picture track one page decodes (more when a page holds no place to stop).</summary>
    private const int PageBytes = 1024 * 1024;

    private readonly Dictionary<string, Extraction> _extractions = new(StringComparer.Ordinal); // guarded by lock (_extractions)
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _stopping = new();

    private string Root => Path.Combine(paths.CacheDir, "subtitles");

    // ---- Listing ---------------------------------------------------------------------------------

    /// <summary>Embedded tracks (from the probe) and sidecar files next to the video (read from disk now).</summary>
    public async Task<IReadOnlyList<SubtitleTrack>> ListAsync(PlaybackSource source, CancellationToken ct)
    {
        var tracks = new List<SubtitleTrack>();
        if (source.Disc is { } disc) return DiscTracks(disc);
        foreach (var s in source.Streams.Where(s => s.Type == "subtitle"))
        {
            var language = Languages.FromCode(s.Language);
            var label = LabelOf(language, s.Title, s.Forced);
            tracks.Add(new SubtitleTrack($"e{s.Index}", s.Codec is not null && TextCodecs.Contains(s.Codec), false, language, label, s.Forced, s.Default, s.Index, null));
        }
        if (source.BlurayExtra is not null) return tracks; // the files next to the disc are the film's
        try
        {
            var sidecars = await Task.Run(() => FindSidecars(source.FullPath), ct).WaitAsync(ListTimeout, ct);
            tracks.AddRange(sidecars.Select(sc => new SubtitleTrack(sc.Key, sc.Format != SidecarFormat.Image, true, sc.Language, sc.Label, sc.Forced, false, null, sc)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException)
        {
            logger.LogWarning("Listing subtitles next to {Path} failed: {Error}", source.File.RelativePath, ex.Message);
        }
        return tracks;
    }

    /// <summary>A picture track the player can draw (<see cref="PicturesAsync"/>): PGS or DVD, embedded or a sidecar.</summary>
    public static bool Drawable(PlaybackSource source, SubtitleTrack track) =>
        !track.IsText && track.DiscStream is null && (track.Sidecar is { Format: SidecarFormat.Image }
            || track.StreamIndex is { } index && source.Streams.FirstOrDefault(s => s.Index == index)?.Codec is { } codec && DrawnCodecs.Contains(codec));

    /// <summary>
    /// A DVD title's subpicture streams the PGC offers (keys <c>dvd:{logical}</c>), named by the title set's attributes.
    /// </summary>
    public static List<SubtitleTrack> DiscTracks(DiscTitle disc)
    {
        var vts = disc.Disc.TitleSet(disc.Title.Vts);
        var tracks = new List<SubtitleTrack>();
        for (var i = 0; i < disc.Pgc.SubpictureStreams.Count; i++)
        {
            if (DvdColours.Physical(disc.Pgc, vts.Video, i) is null) continue;
            var attributes = i < vts.Subpictures.Count ? vts.Subpictures[i] : null;
            var language = Languages.FromCode(attributes?.Language);
            var kind = attributes?.Extension switch
            {
                2 => "Large",
                3 => "Children",
                5 or 6 or 7 => "Captions",
                13 or 14 or 15 => "Commentary",
                _ => null,
            };
            var forced = attributes?.Extension == 9;
            tracks.Add(new SubtitleTrack($"dvd:{i}", false, false, language, LabelOf(language, kind, forced), forced, false, null, null, i));
        }
        return tracks;
    }

    private static string LabelOf(Language? language, string? title, bool forced)
    {
        var name = language?.Name ?? "Unknown";
        var label = title is { Length: > 0 } t && !t.Equals(name, StringComparison.OrdinalIgnoreCase) ? $"{name} · {t}" : name;
        return forced && !label.Contains("forced", StringComparison.OrdinalIgnoreCase) ? label + " (Forced)" : label;
    }

    private static IReadOnlyList<Sidecar> FindSidecars(string videoPath)
    {
        var dir = Path.GetDirectoryName(videoPath)!;
        var files = Directory.EnumerateFiles(dir).Select(Path.GetFileName).OfType<string>().ToList();
        var below = new List<string>();
        foreach (var sub in Directory.EnumerateDirectories(dir))
        {
            var name = Path.GetFileName(sub);
            if (!name.Equals("subs", StringComparison.OrdinalIgnoreCase) && !name.Equals("subtitles", StringComparison.OrdinalIgnoreCase)) continue;
            below.AddRange(Directory.EnumerateFiles(sub).Select(f => $"{name}/{Path.GetFileName(f)}"));
            foreach (var inner in Directory.EnumerateDirectories(sub))
                below.AddRange(Directory.EnumerateFiles(inner).Select(f => $"{name}/{Path.GetFileName(inner)}/{Path.GetFileName(f)}"));
        }
        if (!files.Concat(below).Any(SidecarMatcher.IsSubtitle)) return [];
        var videos = files.Count(f => NamingRules.IsVideo(f) && NamingRules.ExtraSuffixType(Path.GetFileNameWithoutExtension(f)) is null);
        return SidecarMatcher.Match(Path.GetFileName(videoPath), files, below, videos, relative => ReadHead(Path.Combine(dir, relative)));
    }

    private static string? ReadHead(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var buffer = new byte[64];
            var read = stream.Read(buffer, 0, buffer.Length);
            return Encoding.Latin1.GetString(buffer, 0, read);
        }
        catch (IOException)
        {
            return null;
        }
    }

    // ---- WebVTT ----------------------------------------------------------------------------------

    /// <summary>Whether a track's WebVTT can be fetched; for an embedded track, asking starts (or keeps alive) its extraction.</summary>
    public SubtitleStatus Status(PlaybackSource source, SubtitleTrack track)
    {
        if (!track.IsText) return new SubtitleStatus(SubtitleState.Failed, "Picture subtitles are drawn into the video while it plays.");
        if (track.External) return new SubtitleStatus(SubtitleState.Ready);
        var dir = ExtractionDir(source);
        if (File.Exists(Path.Combine(dir, ".done"))) return new SubtitleStatus(SubtitleState.Ready);
        var extraction = Ensure(source, dir);
        return extraction.Failure is { } failure
            ? new SubtitleStatus(SubtitleState.Failed, failure)
            : new SubtitleStatus(SubtitleState.Extracting);
    }

    /// <summary>The track's WebVTT, and whether it's complete (an extraction in progress gives what's there so far).</summary>
    public async Task<(string Vtt, bool Complete)> VttAsync(PlaybackSource source, SubtitleTrack track, CancellationToken ct)
    {
        if (!track.IsText) throw new InvalidOperationException("Picture subtitles have no text.");
        if (track.Sidecar is { } sidecar) return (await SidecarVttAsync(source, sidecar, ct), true);

        var dir = ExtractionDir(source);
        var done = Path.Combine(dir, $"e{track.StreamIndex}.vtt");
        if (File.Exists(Path.Combine(dir, ".done")) && File.Exists(done)) return (await File.ReadAllTextAsync(done, ct), true);
        var extraction = Ensure(source, dir);
        try
        {
            return (await ReadSharedAsync(done + ".part", ct), extraction.Failure is not null);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // Not written yet, or finished between the checks above and the open: the .part was just renamed.
            if (File.Exists(done)) return (await File.ReadAllTextAsync(done, ct), File.Exists(Path.Combine(dir, ".done")));
            return ("WEBVTT\n\n", extraction.Failure is not null);
        }
    }

    // ---- Pictures --------------------------------------------------------------------------------

    /// <summary>
    /// A page of a picture track's subtitles, decoded from byte <paramref name="offset"/> of the track (an embedded
    /// one as extracted so far, which asking keeps going; a sidecar as it is). Ask again from <c>Next</c> until
    /// <c>Complete</c>.
    /// </summary>
    public async Task<PictureSubtitlePage> PicturesAsync(PlaybackSource source, SubtitleTrack track, long offset, CancellationToken ct)
    {
        if (!Drawable(source, track)) throw new InvalidOperationException("The player can't draw these subtitles.");
        if (track.Sidecar is { } sidecar)
        {
            var path = Path.Combine(Path.GetDirectoryName(source.FullPath)!, sidecar.RelativePath);
            if (path.EndsWith(".sup", StringComparison.OrdinalIgnoreCase))
                return await Task.Run(() => Page(path, null, final: true, shift: 0, offset), ct);
            var idx = Directory.EnumerateFiles(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + ".*")
                .FirstOrDefault(f => f.EndsWith(".idx", StringComparison.OrdinalIgnoreCase))
                ?? throw new FileNotFoundException("The subtitles' .idx file is gone.", sidecar.RelativePath);
            var index = VobSubIndex.Parse(await File.ReadAllTextAsync(idx, Encoding.Latin1, ct));
            return await Task.Run(() => Page(path, index, final: true, shift: 0, offset), ct);
        }

        var stream = source.Streams.First(s => s.Index == track.StreamIndex);
        var dir = ExtractionDir(source);
        var name = Path.Combine(dir, TrackName(stream.Index, stream.Codec));
        var finished = File.Exists(Path.Combine(dir, ".pictures"));
        if (!finished && Ensure(source, dir).Failure is { } failure) throw new IOException(failure);
        VobSubIndex? header = null;
        if (stream.Codec == "dvd_subtitle")
        {
            var idx = Path.Combine(dir, $"e{stream.Index}.idx");
            var text = File.Exists(idx) ? await File.ReadAllTextAsync(idx, Encoding.Latin1, ct) : "";
            if (!text.Contains("size:", StringComparison.Ordinal) && stream.Width is { } w && stream.Height is { } h) text = $"size: {w}x{h}\n" + text;
            header = VobSubIndex.Parse(text);
        }
        try
        {
            // The finished file once it's there (renamed at the end of the pass), else what's written so far.
            return await Task.Run(() => File.Exists(name)
                ? Page(name, header, finished, PictureShift, offset)
                : Page(name + ".part", header, final: false, PictureShift, offset), ct);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // Not written yet (from its start, whatever an earlier pass had), or renamed between the check and the open.
            return new PictureSubtitlePage(false, 0, header?.Width ?? 1920, header?.Height ?? 1080, []);
        }
    }

    /// <summary>
    /// Decodes a page from <paramref name="path"/> (PGS, or DVD with <paramref name="vobSub"/>): about a megabyte, more
    /// when that holds no place to stop.
    /// </summary>
    private static PictureSubtitlePage Page(string path, VobSubIndex? vobSub, bool final, double shift, long offset)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var length = file.Length;
        if (offset > length || offset < 0) offset = 0; // a pass that started over
        int width, height;
        if (vobSub is null)
        {
            var head = new byte[64];
            file.Position = 0;
            var read = file.Read(head);
            (width, height) = TranscodePlan.PgsCanvas(head.AsSpan(0, read)) ?? (1920, 1080);
        }
        else (width, height) = (vobSub.Width, vobSub.Height);

        var size = (int)Math.Min(length - offset, PageBytes);
        while (true)
        {
            var bytes = new byte[size];
            file.Position = offset;
            file.ReadExactly(bytes);
            var last = final && offset + size >= length;
            List<PictureSubtitle> subtitles;
            int next;
            if (vobSub is null)
            {
                var result = PgsDecoder.Decode(bytes, last, shift);
                (subtitles, next) = (result.Subtitles, result.Next);
            }
            else
            {
                var times = vobSub.Entries.Count > 0 ? vobSub.Entries.ToDictionary(e => e.FilePos, e => e.Time) : null;
                var start = offset;
                var result = DvdPictureDecoder.Decode(bytes, vobSub.Substream, vobSub.Palette, last, shift,
                    times is null ? null : at => times.TryGetValue(start + at, out var t) ? t : null);
                (subtitles, next) = (result.Subtitles, result.Next);
            }
            if (next == 0 && !last && offset + size < length && size < int.MaxValue / 2)
            {
                size = (int)Math.Min(length - offset, (long)size * 2); // no place to stop in this much: read more
                continue;
            }
            return new PictureSubtitlePage(last, offset + next, width, height, subtitles.Select(s => s.ToUnit()).ToList());
        }
    }

    private async Task<string> SidecarVttAsync(PlaybackSource source, Sidecar sidecar, CancellationToken ct)
    {
        var path = Path.Combine(Path.GetDirectoryName(source.FullPath)!, sidecar.RelativePath);
        var info = new FileInfo(path);
        if (!info.Exists) throw new FileNotFoundException("The subtitle file is gone.", sidecar.RelativePath);
        if (info.Length > 20 * 1024 * 1024) throw new IOException("The subtitle file is too large.");
        var bytes = await File.ReadAllBytesAsync(path, ct);
        if (sidecar.Format == SidecarFormat.Srt) return SubtitleText.SrtToVtt(SubtitleText.Decode(bytes, sidecar.Language?.Code));

        // MicroDVD, ASS/SSA and WebVTT: ffmpeg, cached under the sidecar's own size and date.
        var key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{path}|{info.Length}|{info.LastWriteTimeUtc.Ticks}")))[..16];
        var cached = Path.Combine(Root, "sidecars", key + ".vtt");
        if (File.Exists(cached)) return await File.ReadAllTextAsync(cached, ct);
        var args = new List<string> { "-nostdin", "-v", "error" };
        if (!IsUtf8(bytes)) args.AddRange(["-sub_charenc", $"CP{SubtitleText.CodePageFor(sidecar.Language?.Code)}"]);
        if (sidecar.Format == SidecarFormat.MicroDvd)
            args.AddRange(["-subfps", (source.Video?.FrameRate ?? 23.976).ToString("0.###", CultureInfo.InvariantCulture)]);
        args.AddRange(["-i", "file:" + path, "-map", "0:s:0", "-c:s", "webvtt", "-f", "webvtt", "pipe:1"]);
        var (exit, output, error) = await RunAsync(args, ct);
        if (exit != 0 || !output.StartsWith("WEBVTT", StringComparison.Ordinal)) throw new IOException($"ffmpeg couldn't convert the subtitles: {error}");
        Directory.CreateDirectory(Path.GetDirectoryName(cached)!);
        var temp = cached + $".{Guid.NewGuid():N}.tmp";
        await File.WriteAllTextAsync(temp, output, ct);
        SharedFile.Replace(temp, cached);
        return output;
    }

    private static bool IsUtf8(byte[] bytes)
    {
        if (bytes.Length >= 2 && (bytes[0] == 0xFF || bytes[0] == 0xFE)) return false; // UTF-16: let ffmpeg see its BOM
        try
        {
            _ = new UTF8Encoding(false, true).GetString(bytes);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    private static async Task<string> ReadSharedAsync(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return await reader.ReadToEndAsync(ct);
    }

    // ---- Extraction ------------------------------------------------------------------------------

    /// <summary>
    /// <c>cache/subtitles/{file}-{stamp}</c>: a new stamp when the video changes (size or date). Another video on a
    /// Blu-ray has a folder inside it (<c>0-121</c>).
    /// </summary>
    private string ExtractionDir(PlaybackSource source)
    {
        var dir = Path.Combine(Root, DirName(source.File.Id, source.File.Size, source.File.ModifiedAt));
        return source.BlurayExtra is { } extra ? Path.Combine(dir, $"{extra.Vts}-{extra.Pgcn}") : dir;
    }

    public static string DirName(Guid fileId, long size, DateTime modifiedAt) =>
        $"{fileId:N}-{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{size}|{modifiedAt.Ticks}")))[..8]}";

    /// <summary>The running (or recently failed) extraction for the file, started if there's none.</summary>
    private Extraction Ensure(PlaybackSource source, string dir)
    {
        var now = time.GetUtcNow().UtcDateTime;
        lock (_extractions)
        {
            if (!_extractions.TryGetValue(dir, out var extraction)
                || (extraction.Failure is not null && now - extraction.FinishedAt > FailureMemory))
            {
                // What a stopped pass left: this one starts over, so nobody may read that file while it's emptied, or go on in it.
                if (Directory.Exists(dir))
                    foreach (var part in Directory.EnumerateFiles(dir, "*.part")) File.Delete(part);
                extraction = new Extraction(dir) { LastAsked = now };
                _extractions[dir] = extraction;
                var started = extraction;
                extraction.Task = Task.Run(() => ExtractAsync(source, started));
            }
            extraction.LastAsked = now;
            return extraction;
        }
    }

    private void Forget(Extraction extraction)
    {
        lock (_extractions)
        {
            if (_extractions.TryGetValue(extraction.Dir, out var current) && ReferenceEquals(current, extraction)) _extractions.Remove(extraction.Dir);
        }
    }

    /// <summary>
    /// Copies the file's subtitle tracks into the cache in one pass: text as WebVTT (unless an earlier pass did,
    /// <c>.done</c>), pictures as they are (<c>.pictures</c>; passes before the player drew them left them out).
    /// </summary>
    private async Task ExtractAsync(PlaybackSource source, Extraction extraction)
    {
        var textDone = File.Exists(Path.Combine(extraction.Dir, ".done"));
        var streams = source.Streams.Where(s => s.Type == "subtitle" && s.Codec is not null
            && (!textDone && TextCodecs.Contains(s.Codec) || DrawnCodecs.Contains(s.Codec))).ToList();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token);
        try
        {
            // One full-speed pass at a time. A Blu-ray's is slow on purpose, so it may not hold up the others.
            var queued = source.Bluray is null;
            if (queued) await _gate.WaitAsync(cancel.Token);
            try
            {
                if (locator.FfmpegPath is null) throw new IOException("ffmpeg isn't available.");
                Directory.CreateDirectory(extraction.Dir);
                if (streams.Count == 0)
                {
                    await MarkDoneAsync(extraction.Dir);
                    Forget(extraction);
                    return;
                }
                var run = source.Bluray is { } bluray
                    ? Task.Run(() =>
                    {
                        BluraySubtitles.Write(bluray, streams.ToDictionary(s => s.Index, s => Path.Combine(extraction.Dir, PartName(s))), PictureShift, cancel.Token);
                        return (0, "", "");
                    }, cancel.Token)
                    : CopyTracksAsync(source, streams, extraction.Dir, cancel.Token);
                // Stop when nobody has asked for a while (the player went away).
                while (!run.IsCompleted)
                {
                    await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(5), cancel.Token));
                    if (time.GetUtcNow().UtcDateTime - extraction.LastAsked > IdleCancel)
                    {
                        logger.LogInformation("Stopped extracting subtitles from {Path}: nobody is watching", source.File.RelativePath);
                        await cancel.CancelAsync();
                        break;
                    }
                }
                var (exit, _, error) = await run;
                if (exit != 0) throw new IOException(error.Length > 0 ? error : $"ffmpeg exited with code {exit}.");
                foreach (var s in streams)
                {
                    var part = Path.Combine(extraction.Dir, PartName(s));
                    if (File.Exists(part)) SharedFile.Replace(part, part[..^5]);
                }
                await MarkDoneAsync(extraction.Dir);
                Forget(extraction);
            }
            finally
            {
                if (queued) _gate.Release();
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped (idle or shutting down): forget it, so the next request starts again.
            Forget(extraction);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            logger.LogWarning("Extracting subtitles from {Path} failed: {Error}", source.File.RelativePath, ex.Message);
            extraction.Failure = $"The subtitles couldn't be read: {ex.Message}";
            extraction.FinishedAt = time.GetUtcNow().UtcDateTime;
        }
    }

    /// <summary>One ffmpeg pass over a file, each track into its own <see cref="PartName"/>.</summary>
    private async Task<(int Exit, string Output, string Error)> CopyTracksAsync(PlaybackSource source, List<ProbeStream> streams, string dir, CancellationToken ct)
    {
        await WriteDvdHeadersAsync(source, streams.Where(s => s.Codec == "dvd_subtitle").ToList(), dir, ct);
        var args = new List<string> { "-nostdin", "-v", "error", "-i", "file:" + source.FullPath };
        foreach (var s in streams)
        {
            var name = Path.Combine(dir, PartName(s));
            args.AddRange(s.Codec switch
            {
                "hdmv_pgs_subtitle" => ["-map", $"0:{s.Index}", "-c:s", "copy", "-output_ts_offset", "10", "-flush_packets", "1", "-f", "sup", name],
                "dvd_subtitle" => ["-map", $"0:{s.Index}", "-c:s", "copy", "-output_ts_offset", "10", "-flush_packets", "1", "-f", "vob", name],
                _ => ["-map", $"0:{s.Index}", "-c:s", "webvtt", "-flush_packets", "1", "-f", "webvtt", name],
            });
        }
        return await RunAsync(args, ct);
    }

    /// <summary>A track's file while it's written: <c>e{index}.vtt</c>, <c>.sup</c> (PGS) or <c>.sub</c> (DVD), and <c>.part</c>.</summary>
    private static string PartName(ProbeStream s) => $"{TrackName(s.Index, s.Codec)}.part";

    private static string TrackName(int index, string? codec) => codec switch
    {
        "hdmv_pgs_subtitle" => $"e{index}.sup",
        "dvd_subtitle" => $"e{index}.sub",
        _ => $"e{index}.vtt",
    };

    private static async Task MarkDoneAsync(string dir)
    {
        await File.WriteAllTextAsync(Path.Combine(dir, ".done"), "", CancellationToken.None);
        await File.WriteAllTextAsync(Path.Combine(dir, ".pictures"), "", CancellationToken.None);
    }

    /// <summary>
    /// A DVD track's palette and frame size, from the idx-like header Matroska keeps (ffprobe's extradata), as
    /// <c>e{index}.idx</c>; empty when there's none (ffmpeg's palette is used then).
    /// </summary>
    private async Task WriteDvdHeadersAsync(PlaybackSource source, List<ProbeStream> streams, string dir, CancellationToken ct)
    {
        if (streams.Count == 0) return;
        var headers = streams.ToDictionary(s => s.Index, _ => "");
        if (locator.FfprobePath is not null)
        {
            var (exit, output, _) = await RunAsync(["-v", "error", "-show_entries", "stream=index,extradata", "-show_data", "-of", "json", "file:" + source.FullPath],
                ct, locator.FfprobePath);
            try
            {
                if (exit == 0 && JsonDocument.Parse(output).RootElement.TryGetProperty("streams", out var list))
                {
                    foreach (var entry in list.EnumerateArray())
                    {
                        if (entry.TryGetProperty("index", out var index) && headers.ContainsKey(index.GetInt32())
                            && entry.TryGetProperty("extradata", out var extradata) && extradata.GetString() is { } dump)
                            headers[index.GetInt32()] = Encoding.UTF8.GetString(PlaybackService.HexDump(dump));
                    }
                }
            }
            catch (JsonException)
            {
            }
        }
        foreach (var (index, header) in headers)
            await File.WriteAllTextAsync(Path.Combine(dir, $"e{index}.idx"), header, CancellationToken.None);
    }

    private async Task<(int Exit, string Output, string Error)> RunAsync(List<string> args, CancellationToken ct, string? exe = null)
    {
        var psi = new ProcessStartInfo(exe ?? locator.FfmpegPath ?? throw new IOException("ffmpeg isn't available."))
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
        };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi.Utf8()) ?? throw new IOException("Could not start ffmpeg.");
        try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        try
        {
            var stdout = process.StandardOutput.ReadToEndAsync(ct);
            var stderr = process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);
            return (process.ExitCode, await stdout, (await stderr).Trim());
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                await process.WaitForExitAsync(CancellationToken.None);
            }
        }
    }

    // ---- Sweep -----------------------------------------------------------------------------------

    /// <summary>Removes extraction folders of files that are gone or changed (keeping running ones) and old sidecar conversions.</summary>
    public void Sweep(IReadOnlySet<string> liveDirNames)
    {
        if (!Directory.Exists(Root)) return;
        HashSet<string> running;
        lock (_extractions) running = _extractions.Values.Select(e => Path.GetRelativePath(Root, e.Dir).Split(Path.DirectorySeparatorChar)[0]).ToHashSet();
        foreach (var dir in Directory.EnumerateDirectories(Root))
        {
            var name = Path.GetFileName(dir);
            if (name == "sidecars" || liveDirNames.Contains(name) || running.Contains(name)) continue;
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        }
        var sidecars = Path.Combine(Root, "sidecars");
        if (!Directory.Exists(sidecars)) return;
        var cutoff = time.GetUtcNow().UtcDateTime.AddDays(-90);
        foreach (var file in Directory.EnumerateFiles(sidecars).Where(f => File.GetLastWriteTimeUtc(f) < cutoff))
        {
            try { File.Delete(file); } catch (IOException) { }
        }
    }

    /// <summary>
    /// Removes every extracted and converted subtitle but those being extracted now (Administration → System → Status);
    /// they're made again when next asked for. Returns the bytes freed.
    /// </summary>
    public long Clear()
    {
        var before = CacheFiles.Size(Root).Bytes;
        Sweep(new HashSet<string>());
        CacheFiles.Delete(Path.Combine(Root, "sidecars"), f => !f.EndsWith(".tmp", StringComparison.Ordinal));
        return Math.Max(0, before - CacheFiles.Size(Root).Bytes);
    }

    public async ValueTask DisposeAsync()
    {
        await _stopping.CancelAsync();
        _stopping.Dispose();
    }

    private sealed class Extraction(string dir)
    {
        public string Dir { get; } = dir;
        public Task Task { get; set; } = Task.CompletedTask;
        public DateTime LastAsked { get; set; }
        public string? Failure { get; set; }
        public DateTime FinishedAt { get; set; }
    }
}
