using System.Diagnostics;
using System.Text.Json;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Images;
using StroopwafelCast.Core.Naming;
using StroopwafelCast.Core.Probing;
using StroopwafelCast.Core.Scanning;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using StroopwafelCast.Core.IO;

namespace StroopwafelCast.Core.Recordings;

/// <summary>How a recording went, as its session saw it.</summary>
public sealed record RecordingOutcome(DateTime? FirstUtc, DateTime CursorUtc, TimeSpan Missed, bool StoppedEarly, bool Resumed, IReadOnlyList<string> Problems);

/// <summary>
/// Turns a written recording into something to watch: probes the file, makes its item (<see cref="ItemKind.Recording"/>
/// in the Recordings library) with the file, the programme's text and its pictures, and marks the recording done
/// (complete or not), or failed when nothing usable came (the file is deleted then). An encoded recording becomes an
/// MP4 first (<see cref="ToMp4Async"/>).
/// </summary>
public sealed class RecordingFinisher(
    IDbContextFactory<StroopwafelCastDbContext> dbFactory,
    FfprobeService ffprobe,
    FfmpegLocator locator,
    ImageStore images,
    RecordingImages recordingImages,
    IFreeSpace freeSpace,
    TimeProvider time,
    ILogger<RecordingFinisher> logger,
    Trickplay.TrickplayService? trickplay = null)
{
    /// <summary>Late or early by up to this much still counts as the whole programme (guides are rarely exact).</summary>
    private static readonly TimeSpan Slack = TimeSpan.FromMinutes(1);

    /// <summary>Gaps up to this much in all still count as the whole programme.</summary>
    private static readonly TimeSpan MaxMissed = TimeSpan.FromMinutes(2);

    /// <summary>Room to keep beyond the MP4's size while both files exist.</summary>
    private const long Mp4Margin = 256L << 20;

    public async Task FinishAsync(Guid id, RecordingOutcome outcome, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var recording = await db.Recordings.FirstOrDefaultAsync(r => r.Id == id, ct);
        if (recording is null) return;
        var now = time.GetUtcNow().UtcDateTime;
        var folder = recording.LibraryFolderId is { } folderId
            ? await db.LibraryFolders.AsNoTracking().FirstOrDefaultAsync(f => f.Id == folderId, ct)
            : null;
        var path = folder is not null && recording.RelativePath is not null ? Path.Combine(folder.Path, recording.RelativePath) : null;
        var problems = outcome.Problems.ToList();

        ProbeResult? probe = null;
        if (path is not null && File.Exists(path) && new FileInfo(path).Length > 0)
        {
            try
            {
                probe = await ffprobe.ProbeAsync(path, ct);
            }
            catch (ProbeException ex)
            {
                logger.LogWarning("Recording {Title}: the file couldn't be read: {Message}", recording.Title, ex.Message);
            }
        }
        if (probe?.Video is null || path is null)
        {
            recording.Status = RecordingStatus.Failed;
            recording.EndedAt = now;
            recording.Problem = Join(problems.Count > 0 ? problems : ["Nothing was recorded."]);
            recording.Bytes = 0;
            if (path is not null) TryDelete(path);
            recording.RelativePath = null;
            await db.SaveChangesAsync(ct);
            logger.LogWarning("Recording {Title} failed: {Problem}", recording.Title, recording.Problem);
            return;
        }

        string? leftover = null;
        if (await ToMp4Async(recording, path, probe, ct) is { } mp4)
        {
            leftover = path;
            (path, probe) = mp4;
            recording.RelativePath = Path.ChangeExtension(recording.RelativePath, ".mp4");
        }

        var library = await db.Libraries.AsNoTracking().Where(l => l.Type == LibraryType.Recordings).Select(l => l.Id).FirstAsync(ct);
        var info = new FileInfo(path);
        var item = new MediaItem
        {
            Kind = ItemKind.Recording,
            LibraryId = library,
            LibraryFolderId = recording.LibraryFolderId,
            RelativePath = recording.RelativePath,
            Title = recording.Title,
            LocalTitle = recording.Title,
            SortTitle = NameParser.SortTitle(recording.Title),
            SearchTitle = "",
            Overview = recording.Description,
            Year = recording.Year,
            PremiereDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(recording.ProgrammeStartUtc, TimeZoneInfo.Local)),
            SeasonNumber = recording.Season,
            EpisodeNumber = recording.Episode,
            Genres = Categories(recording.CategoriesJson),
            RuntimeTicks = probe.DurationTicks,
            ResolvedBy = "recording",
            MatchAttemptedAt = now,
            DateAdded = now,
            UpdatedAt = now,
        };
        var file = new MediaFile
        {
            ItemId = item.Id,
            LibraryFolderId = recording.LibraryFolderId!.Value,
            RelativePath = recording.RelativePath!,
            Size = info.Length,
            ModifiedAt = info.LastWriteTimeUtc,
            LastProbedAt = now,
        };
        ProbeResults.Apply(file, info.Name, probe);
        item.Files.Add(file);
        db.Items.Add(item);

        await AddPicturesAsync(db, item, recording, path, probe, ct);

        var started = outcome.FirstUtc;
        if (outcome.Resumed && probe.DurationTicks is { } ticks)
        {
            // After a restart the session saw only the last part: the file's length says where it began (later by the
            // restart's gap), unless the first session started before that.
            var fromFile = outcome.CursorUtc - TimeSpan.FromTicks(ticks);
            started = recording.StartedAt is { } at && at < fromFile ? at : fromFile;
        }
        var complete = !outcome.Resumed && !outcome.StoppedEarly && started is { } first
                       && first <= recording.ProgrammeStartUtc + Slack
                       && outcome.CursorUtc >= recording.ProgrammeEndUtc - Slack
                       && outcome.Missed <= MaxMissed;
        if (started is { } late && late > recording.ProgrammeStartUtc + Slack)
            problems.Insert(0, $"Started {Minutes(late - recording.ProgrammeStartUtc)} late.");
        if (outcome.Missed > TimeSpan.FromSeconds(30)) problems.Add($"{Minutes(outcome.Missed)} missing.");
        recording.Status = RecordingStatus.Done;
        recording.Complete = complete;
        recording.EndedAt = now;
        recording.Bytes = info.Length;
        recording.ItemId = item.Id;
        recording.Problem = Join(problems);
        await db.SaveChangesAsync(ct);
        // Only once the row names the MP4: an app stopped before this finishes again from the .ts.
        if (leftover is not null) TryDelete(leftover);
        logger.LogInformation("Recorded {Title} ({Size:0.0} GB{Complete})", recording.Title, info.Length / 1e9, complete ? "" : ", incomplete");
        trickplay?.Request(); // its seek previews, in the background
        if (recording.RuleId is { } ruleId) await KeepLastAsync(db, ruleId, now, ct);
    }

    /// <summary>
    /// An encoded recording (H.264 and AAC) is written as MPEG-TS, which has no index: a recording cut off by a crash still
    /// plays, and one interrupted by a restart is continued in the same file. Once it's done it's copied (no re-encoding,
    /// at disk speed) into an MP4 with its index in front, which every browser and the iPhone play as it is, with its
    /// length and seeking. As broadcast stays MPEG-TS (MP4 can't hold teletext or DVB subtitles). Null keeps the .ts:
    /// not encoded, no ffmpeg, too little room for both files, or a copy that failed or came out short.
    /// </summary>
    private async Task<(string Path, ProbeResult Probe)?> ToMp4Async(Recording recording, string path, ProbeResult probe, CancellationToken ct)
    {
        if (recording.Format != RecordingFormat.Converted || locator.FfmpegPath is not { } ffmpeg) return null;
        if (probe.Video?.Codec != "h264" || probe.Streams.Any(s => s.Type == "audio" && s.Codec != "aac")) return null;
        var folder = Path.GetDirectoryName(path)!;
        var mp4 = Path.ChangeExtension(path, ".mp4");
        foreach (var stale in Directory.EnumerateFiles(folder, $".{Path.GetFileName(mp4)}.*.tmp")) TryDelete(stale);
        var size = new FileInfo(path).Length;
        if (freeSpace.AvailableBytes(folder) is { } free && free < size + Mp4Margin)
        {
            logger.LogWarning("Recording {Title} stays MPEG-TS: no room for an MP4 copy", recording.Title);
            return null;
        }

        var temp = Path.Combine(folder, $".{Path.GetFileName(mp4)}.{Guid.NewGuid():N}.tmp");
        var clock = Stopwatch.StartNew();
        try
        {
            if (await CopyAsync(ffmpeg, path, temp, ct) is { } error)
            {
                logger.LogWarning("Recording {Title} stays MPEG-TS: the MP4 copy failed: {Error}", recording.Title, error);
                TryDelete(temp);
                return null;
            }
            var copied = await ffprobe.ProbeAsync(temp, ct);
            var expected = probe.DurationTicks ?? 0;
            var tolerance = Math.Max(TimeSpan.FromSeconds(2).Ticks, expected / 100);
            if (copied.Video is null || copied.DurationTicks is not { } got || Math.Abs(got - expected) > tolerance)
            {
                logger.LogWarning("Recording {Title} stays MPEG-TS: the MP4 copy came out {Got} long, not {Expected}", recording.Title,
                    TimeSpan.FromTicks(copied.DurationTicks ?? 0), TimeSpan.FromTicks(expected));
                TryDelete(temp);
                return null;
            }
            SharedFile.Replace(temp, mp4); // its name is this recording's (Recorder.Unique): an earlier try's
            logger.LogInformation("Recording {Title}: copied into MP4 in {Seconds:0.0} s", recording.Title, clock.Elapsed.TotalSeconds);
            return (mp4, copied);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ProbeException or InvalidOperationException)
        {
            logger.LogWarning("Recording {Title} stays MPEG-TS: {Message}", recording.Title, ex.Message);
            TryDelete(temp);
            return null;
        }
    }

    /// <summary>ffmpeg copying the picture and every sound into an MP4 with its index in front; null when it went well, else why not.</summary>
    private static async Task<string?> CopyAsync(string ffmpeg, string input, string output, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(ffmpeg) { RedirectStandardError = true, UseShellExecute = false };
        foreach (var arg in new[]
                 {
                     "-hide_banner", "-nostdin", "-loglevel", "error", "-i", input, "-map", "0:v:0", "-map", "0:a?", "-c", "copy",
                     "-movflags", "+faststart", "-f", "mp4", "-y", output,
                 })
            psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi.Utf8()) ?? throw new InvalidOperationException("ffmpeg didn't start.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(30));
        try
        {
            var stderr = await process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            return process.ExitCode == 0 ? null : stderr.Trim() is { Length: > 0 } text ? text[..Math.Min(text.Length, 300)] : $"exit code {process.ExitCode}";
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(true); } catch (InvalidOperationException) { }
            if (ct.IsCancellationRequested) throw;
            return "it took over 30 minutes";
        }
    }

    /// <summary>A series that keeps the last N: the older recordings of it are deleted (files and items; the rows stay as history).</summary>
    private async Task KeepLastAsync(StroopwafelCastDbContext db, Guid ruleId, DateTime now, CancellationToken ct)
    {
        var keep = await db.RecordingRules.AsNoTracking().Where(r => r.Id == ruleId).Select(r => r.KeepLast).FirstOrDefaultAsync(ct);
        if (keep is not > 0) return;
        var older = await db.Recordings.Where(r => r.RuleId == ruleId && r.Status == RecordingStatus.Done && r.DeletedAt == null)
            .OrderByDescending(r => r.ProgrammeStartUtc).Skip(keep.Value).ToListAsync(ct);
        foreach (var old in older)
        {
            if (await RecordingLibrary.DeleteAsync(db, old, now, ct) is { } error)
                logger.LogWarning("Could not delete the older recording {Title}: {Error}", old.Title, error);
            else
                logger.LogInformation("Deleted the older recording {Title} of {Start:u} (the series keeps {Keep})", old.Title, old.ProgrammeStartUtc, keep);
        }
    }

    /// <summary>The guide's picture (Primary) and a frame a tenth of the way in (Backdrop; also the Primary when the guide has none).</summary>
    private async Task AddPicturesAsync(StroopwafelCastDbContext db, MediaItem item, Recording recording, string path, ProbeResult probe, CancellationToken ct)
    {
        RecordingImages.Saved? primary = null, frame = null;
        try
        {
            if (recording.ImageUrl is { } url && await images.RemoteBytesAsync(url, ct) is { } bytes) primary = recordingImages.Save(bytes);
            if (locator.FfmpegPath is { } ffmpeg)
            {
                var seconds = probe.DurationTicks is { } d ? d / (double)TimeSpan.TicksPerSecond : 0;
                var at = (probe.StartTime ?? 0) + Math.Min(seconds * 0.1, 600);
                if (await RecordingImages.FrameAsync(ffmpeg, path, at, ct) is { } jpeg) frame = recordingImages.Save(jpeg);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or HttpRequestException)
        {
            logger.LogDebug(ex, "Recording {Title}: no picture", recording.Title);
        }
        if ((primary ?? frame) is { } p) (item.PrimaryImageId, item.PrimaryImageHash) = Add(db, item, ArtKind.Primary, p);
        if (frame is { } b) (item.BackdropImageId, item.BackdropImageHash) = Add(db, item, ArtKind.Backdrop, b);
    }

    private (Guid, string) Add(StroopwafelCastDbContext db, MediaItem item, ArtKind kind, RecordingImages.Saved saved)
    {
        var art = new Artwork
        {
            ItemId = item.Id, Kind = kind, Source = ArtworkSource.Stored, RelativePath = saved.RelativePath, Hash = saved.Hash,
            Width = saved.Width, Height = saved.Height, ModifiedAt = time.GetUtcNow().UtcDateTime,
        };
        db.Artwork.Add(art);
        return (art.Id, art.Hash);
    }

    private static List<string> Categories(string? json)
    {
        if (string.IsNullOrEmpty(json)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<string>>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public static string Minutes(TimeSpan span) =>
        span < TimeSpan.FromMinutes(1) ? $"{Math.Max(1, (int)Math.Round(span.TotalSeconds))} s" : $"{(int)Math.Round(span.TotalMinutes)} min";

    private static string? Join(IReadOnlyCollection<string> problems)
    {
        if (problems.Count == 0) return null;
        var text = string.Join(" ", problems.Distinct());
        return text.Length > 1024 ? text[..1021] + "…" : text;
    }

    private void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Could not delete {Path}: {Message}", path, ex.Message);
        }
    }
}
