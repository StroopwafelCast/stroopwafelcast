using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Threading.Channels;
using StroopwafelCast.Core.Activity;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.IO;
using StroopwafelCast.Core.Playback;
using StroopwafelCast.Core.Probing;
using StroopwafelCast.Core.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace StroopwafelCast.Core.Music;

/// <summary>
/// Songs' loudness, so players can play every song about as loud (ReplayGain 2: the gain to −18 LUFS). Scan fast,
/// prepare later: a music scan only asks (<see cref="Request"/>). The pass takes a song's ReplayGain tags where it has
/// them (read by the scan, nothing opened), measures the rest with ffmpeg's EBU R128 filter (one song at a time, an
/// album per turn at the <see cref="MediaWorkGate"/>, slowing down while someone watches), then works out each album's
/// gain from its songs once all of them are known. A file is looked at again only when it changes.
/// </summary>
public sealed class LoudnessService(
    IDbContextFactory<StroopwafelCastDbContext> dbFactory,
    FfmpegLocator locator,
    MediaWorkGate gate, ActivityTracker activity,
    TranscodeSlots slots,
    IOptions<StroopwafelCastOptions> options,
    ILogger<LoudnessService> logger,
    TaskBoard? board = null)
{
    /// <summary>Raise when the measurement changes: every song without tags is measured again.</summary>
    public const int Version = 1;

    /// <summary>ReplayGain 2's reference loudness in LUFS.</summary>
    public const double Reference = -18;

    /// <summary>The <see cref="TaskBoard"/>'s name for it.</summary>
    public const string TaskKey = "loudness";

    private const int FailuresBeforeStopping = 5;
    private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(30);

    /// <summary>One ffmpeg run's limit: decoding an hour-long mix takes ~15 s here.</summary>
    private static readonly TimeSpan RunTimeout = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Longer than this (an hour-long mix, a radio station's recording) only <see cref="SampleSeconds"/> are measured: a
    /// mix's loudness hardly changes, and reading all of it over a share took ~30 s per station.
    /// </summary>
    public const double LongSeconds = 20 * 60;

    /// <summary>How much of a long one is measured: its start.</summary>
    public const double SampleSeconds = 10 * 60;

    /// <summary>Quieter than this is silence (ffmpeg says −70 for none): no gain.</summary>
    private const double SilentLufs = -69;

    private static readonly JsonSerializerOptions TagsJsonOptions = new();

    /// <summary>The pause before each ffmpeg run while someone watches (tests shorten it).</summary>
    public static TimeSpan GiveWayDelay { get; set; } = TimeSpan.FromSeconds(1);

    private readonly Channel<bool> _requests = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    private volatile bool _busy;

    /// <summary>Songs are measured at all (per library behind <see cref="Library.MeasureLoudness"/>); off, only tags count.</summary>
    public bool Measures => options.Value.Loudness.Enabled;

    /// <summary>Whether a pass runs or is asked for.</summary>
    public bool Busy => _busy || _requests.Reader.Count > 0;

    /// <summary>When it tries again after failures ended the last pass; null when it waits to be asked.</summary>
    public DateTime? RetryAt { get; private set; }

    /// <summary>What <see cref="MediaFile.LoudnessKey"/> says once a file was looked at as it is now.</summary>
    public static string KeyOf(long size, DateTime modified) => $"{Version}:{size}-{modified.Ticks}";

    /// <summary>Asks for a pass over every music library; returns at once.</summary>
    public void Request() => _requests.Writer.TryWrite(true);

    /// <summary>Runs passes as they're asked for until <paramref name="stoppingToken"/> fires.</summary>
    public async Task RunAsync(CancellationToken stoppingToken)
    {
        var retry = false;
        try
        {
            while (true)
            {
                using (var wait = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken))
                {
                    if (retry) wait.CancelAfter(RetryAfter);
                    try
                    {
                        await _requests.Reader.WaitToReadAsync(wait.Token);
                    }
                    catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
                    {
                        // Time to try again after the failures that ended the last pass.
                    }
                }
                _busy = true; // before the request leaves the channel, so WaitForIdleAsync never sees neither
                _requests.Reader.TryRead(out _);
                try
                {
                    retry = await PassAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Measuring loudness failed");
                    board?.Fail(TaskKey, ex.Message);
                    retry = true;
                }
                finally
                {
                    _busy = false;
                }
                RetryAt = retry ? DateTime.UtcNow + RetryAfter : null;
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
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

    private sealed record Song(Guid Id, Guid? AlbumId, string FullPath, long Size, DateTime Modified, bool Measure, DateTime DateAdded, double Seconds);

    /// <summary>Takes tags, measures what's left, works out albums; true when failures ended the pass (so it tries again later).</summary>
    private async Task<bool> PassAsync(CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        var pending = await PendingAsync(ct);
        var tagged = await TakeTagsAsync(pending, ct);
        var measure = pending.Where(s => s.Measure && !tagged.Contains(s.Id)).ToList();
        if (measure.Count > 0 && locator.FfmpegPath is null)
        {
            logger.LogWarning("No loudness measured: ffmpeg isn't available");
            measure.Clear();
        }

        var (measured, failed, stopped) = (0, 0, false);
        if (measure.Count > 0)
        {
            using var run = board?.Begin(TaskKey);
            var failedInRow = 0;
            var done = 0;
            // Album by album, newest first: a new album is even before the rest of an old library is done.
            foreach (var album in measure.GroupBy(s => s.AlbumId).OrderByDescending(g => g.Max(s => s.DateAdded)))
            {
                ct.ThrowIfCancellationRequested();
                using var turn = await gate.EnterAsync(() => false, () => run?.Wait(), ct);
                foreach (var song in album)
                {
                    run?.Report(done++, measure.Count);
                    await GiveWayAsync(ct);
                    var (result, error) = await MeasureAsync(song.FullPath, song.Seconds, ct);
                    if (result is { } r)
                    {
                        await WriteAsync(song, r.Gain, r.Peak, ct);
                        measured++;
                        failedInRow = 0;
                        continue;
                    }
                    failed++;
                    logger.LogWarning("No loudness for {Path}: {Error}", song.FullPath, error);
                    if (File.Exists(song.FullPath))
                    {
                        // The file is there but ffmpeg can't read it: not tried again until it changes.
                        await WriteAsync(song, null, null, ct);
                        failedInRow = 0;
                    }
                    else if (++failedInRow >= FailuresBeforeStopping)
                    {
                        stopped = true; // a share that went away: try again later
                        break;
                    }
                }
                if (stopped) break;
            }
            var summary = (measured > 0 ? $"{measured} songs measured" : "Nothing new to measure") +
                          (failed > 0 ? $"; {failed} couldn't be read" : "") + (stopped ? "; stopped after failures in a row" : "");
            run?.Finish(stopped ? TaskResult.Failed : failed > 0 ? TaskResult.Partial : TaskResult.Ok, summary);
        }

        var albums = await AlbumsAsync(ct);
        if (tagged.Count + measured + failed + albums > 0)
            logger.LogInformation("Loudness: {Tagged} songs from tags, {Measured} measured, {Failed} unreadable, {Albums} albums worked out in {Seconds:0.0} s",
                tagged.Count, measured, failed, albums, Stopwatch.GetElapsedTime(started).TotalSeconds);
        return stopped;
    }

    /// <summary>Songs not looked at as they are now, on disks that are there.</summary>
    private async Task<List<Song>> PendingAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var rows = await (
                from f in db.MediaFiles.AsNoTracking()
                join folder in db.LibraryFolders on f.LibraryFolderId equals folder.Id
                join library in db.Libraries on folder.LibraryId equals library.Id
                where library.Type == LibraryType.Music && f.Item.Kind == ItemKind.Track && f.MissingSince == null && !folder.IsOffline
                select new
                {
                    f.Id, f.Item.ParentId, Folder = folder.Path, f.RelativePath, f.Size, f.ModifiedAt, f.LoudnessKey, library.MeasureLoudness, f.Item.DateAdded,
                    Ticks = f.Item.RuntimeTicks ?? f.DurationTicks,
                })
            .ToListAsync(ct);
        var measures = Measures;
        return rows.Where(r => r.LoudnessKey != KeyOf(r.Size, r.ModifiedAt))
            .Select(r => new Song(r.Id, r.ParentId, Path.Combine(r.Folder, r.RelativePath), r.Size, r.ModifiedAt, measures && r.MeasureLoudness, r.DateAdded,
                (r.Ticks ?? 0) / (double)TimeSpan.TicksPerSecond))
            .ToList();
    }

    /// <summary>Writes the gain of the pending songs whose tags have one; returns their ids.</summary>
    private async Task<HashSet<Guid>> TakeTagsAsync(List<Song> pending, CancellationToken ct)
    {
        var taken = new HashSet<Guid>();
        foreach (var chunk in pending.Chunk(500))
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var ids = chunk.Select(s => s.Id).ToList();
            var tags = await db.MediaFiles.AsNoTracking().Where(f => ids.Contains(f.Id)).Select(f => new { f.Id, f.TagsJson }).ToListAsync(ct);
            foreach (var row in tags)
            {
                if (Tags(row.TagsJson) is not { TrackGain: { } gain } read) continue;
                await WriteAsync(chunk.First(s => s.Id == row.Id), gain, read.TrackPeak, ct);
                taken.Add(row.Id);
            }
        }
        return taken;
    }

    private static AudioTags? Tags(string? json)
    {
        if (json is not { Length: > 0 }) return null;
        try
        {
            return JsonSerializer.Deserialize<AudioTags>(json, TagsJsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>A song's gain and peak (null: none, as for silence or a file that can't be read), unless the file changed meanwhile.</summary>
    private async Task WriteAsync(Song song, double? gain, double? peak, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var key = KeyOf(song.Size, song.Modified);
        await db.MediaFiles.Where(f => f.Id == song.Id && f.Size == song.Size && f.ModifiedAt == song.Modified)
            .ExecuteUpdateAsync(s => s.SetProperty(f => f.TrackGain, gain).SetProperty(f => f.TrackPeak, peak).SetProperty(f => f.LoudnessKey, key), ct);
    }

    /// <summary>
    /// Every album's gain from its songs: once every song there is was looked at, the loudness of them all together
    /// (their loudness averaged as energy, weighted by length) and the highest peak. Returns how many albums changed.
    /// </summary>
    private async Task<int> AlbumsAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var rows = await (
                from f in db.MediaFiles.AsNoTracking()
                join folder in db.LibraryFolders on f.LibraryFolderId equals folder.Id
                join library in db.Libraries on folder.LibraryId equals library.Id
                where library.Type == LibraryType.Music && f.Item.Kind == ItemKind.Track && f.Item.ParentId != null && f.MissingSince == null
                select new
                {
                    f.Id, AlbumId = f.Item.ParentId!.Value, f.Size, f.ModifiedAt, f.LoudnessKey, f.TrackGain, f.TrackPeak, f.AlbumGain, f.AlbumPeak,
                    Ticks = f.Item.RuntimeTicks ?? f.DurationTicks,
                })
            .ToListAsync(ct);
        var changed = 0;
        foreach (var album in rows.GroupBy(r => r.AlbumId))
        {
            double? gain = null, peak = null;
            if (album.All(r => r.LoudnessKey == KeyOf(r.Size, r.ModifiedAt)))
                (gain, peak) = AlbumOf(album.Select(r => new SongLoudness(r.TrackGain, r.TrackPeak, (r.Ticks ?? 0) / (double)TimeSpan.TicksPerSecond)));
            if (album.All(r => r.AlbumGain == gain && r.AlbumPeak == peak)) continue;
            var ids = album.Select(r => r.Id).ToList();
            await db.MediaFiles.Where(f => ids.Contains(f.Id))
                .ExecuteUpdateAsync(s => s.SetProperty(f => f.AlbumGain, gain).SetProperty(f => f.AlbumPeak, peak), ct);
            changed++;
        }
        return changed;
    }

    /// <summary>A song's gain (null: unknown or silent), peak and length in seconds.</summary>
    public sealed record SongLoudness(double? Gain, double? Peak, double Seconds);

    /// <summary>
    /// An album's gain and peak from its songs': their loudness (<see cref="Reference"/> − gain) averaged as energy,
    /// weighted by length, and the highest peak. Songs without a gain (silent ones) don't count; none at all: null.
    /// </summary>
    public static (double? Gain, double? Peak) AlbumOf(IEnumerable<SongLoudness> songs)
    {
        double energy = 0, seconds = 0;
        double? peak = null;
        foreach (var s in songs)
        {
            if (s.Peak is { } p) peak = Math.Max(peak ?? 0, p);
            if (s.Gain is not { } g) continue;
            var weight = Math.Max(1, s.Seconds);
            energy += weight * Math.Pow(10, (Reference - g) / 10);
            seconds += weight;
        }
        if (seconds == 0) return (null, null);
        var loudness = 10 * Math.Log10(energy / seconds);
        return (Math.Round(Reference - loudness, 2), peak);
    }

    // ---- ffmpeg --------------------------------------------------------------------------------

    /// <summary>
    /// The arguments that decode a file's first audio stream through the EBU R128 meter, its summary only; of a song longer
    /// than <see cref="LongSeconds"/> only the first <see cref="SampleSeconds"/> (an input limit: the rest isn't read).
    /// </summary>
    public static List<string> Arguments(string path, double seconds)
    {
        List<string> args = ["-hide_banner", "-nostats", "-nostdin"];
        if (seconds > LongSeconds) args.AddRange(["-t", SampleSeconds.ToString(CultureInfo.InvariantCulture)]);
        args.AddRange(["-i", path, "-map", "0:a:0", "-af", "ebur128=peak=sample:framelog=quiet", "-f", "null", "-"]);
        return args;
    }

    /// <summary>The gain and peak from the meter's summary (null gain: silent); null when it has none.</summary>
    public static (double? Gain, double? Peak)? Parse(string log)
    {
        var summary = log.LastIndexOf("Summary:", StringComparison.Ordinal);
        if (summary < 0) return null;
        double? lufs = null, peakDb = null;
        foreach (var raw in log[summary..].Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("I:", StringComparison.Ordinal)) lufs = Value(line[2..]);
            else if (line.StartsWith("Peak:", StringComparison.Ordinal)) peakDb = Value(line[5..]);
        }
        if (lufs is null) return null;
        double? gain = lufs > SilentLufs ? Math.Round(Reference - lufs.Value, 2) : null;
        double? peak = peakDb is { } db ? Math.Round(Math.Pow(10, db / 20), 6) : null;
        return (gain, peak);

        static double? Value(string text)
        {
            var number = text.Trim().Split(' ', 2)[0];
            if (number is "-inf" or "inf") return number == "-inf" ? double.NegativeInfinity : null;
            return double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : null;
        }
    }

    private async Task<((double? Gain, double? Peak)? Result, string Error)> MeasureAsync(string path, double seconds, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(locator.FfmpegPath!) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var arg in Arguments(path, seconds)) psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi.Utf8()) ?? throw new InvalidOperationException("Could not start ffmpeg.");
        try { process.PriorityClass = ProcessPriorityClass.BelowNormal; }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        var log = process.StandardError.ReadToEndAsync(CancellationToken.None);
        var output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(RunTimeout);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            await output;
            var text = await log;
            if (process.ExitCode == 0 && Parse(text) is { } result) return (result, "");
            var lines = text.Trim().Split('\n');
            return (null, lines.Length > 0 && lines[^1].Length > 0 ? lines[^1].Trim() : $"ffmpeg exited with {process.ExitCode}.");
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            ct.ThrowIfCancellationRequested();
            return (null, "ffmpeg took too long.");
        }
    }

    /// <summary>While someone watches a video or TV, or anything is being converted, a pause before each ffmpeg run.</summary>
    private async Task GiveWayAsync(CancellationToken ct)
    {
        if (GiveWay.Needed(activity, slots)) await Task.Delay(GiveWayDelay, ct);
    }
}
