using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.IO;
using StroopwafelCast.Core.Probing;
using Microsoft.Extensions.Logging;

namespace StroopwafelCast.Core.Playback;

/// <summary>
/// What a download is made as: the video transcoded to fit a Quality size (<see cref="Height"/>: 1440, 1080, 720 or 480)
/// or copied (null), and the audio tracks the phone can't play (<see cref="AacTracks"/>, by stream index), converted to
/// AAC. Every other track is copied when an MP4 holds it, else converted too.
/// </summary>
public sealed record DownloadTarget(int? Height, IReadOnlyList<int> AacTracks)
{
    public static readonly int[] Heights = [1440, 1080, 720, 480];

    /// <summary>Audio an MP4 holds as it is (beyond what streams copy: Dolby Digital and Dolby Digital Plus).</summary>
    public static bool CanCopy(string? codec) => CodecStrings.CanCopyAudio(codec) || codec is "ac3" or "eac3";

    /// <summary>"720-a1.2", "copy": what a conversion's name says about its target.</summary>
    public string Key
    {
        get
        {
            var video = Height is { } h ? h.ToString(CultureInfo.InvariantCulture) : "copy";
            var aac = AacTracks.Distinct().Order().ToList();
            return aac.Count == 0 ? video : $"{video}-a{string.Join('.', aac)}";
        }
    }
}

public enum DownloadState
{
    Queued,
    Converting,
    Ready,
    Failed,
}

/// <param name="Progress">0 to 1 while converting; 1 when ready.</param>
/// <param name="Bytes">The file's size so far while converting; its size once ready.</param>
/// <param name="Attempt">
/// Which run of the conversion made the file (none while queued). A conversion that runs again (after a restart) writes
/// other bytes: the app drops what it has of an earlier attempt and starts over.
/// </param>
/// <param name="Version">The source file's version (<see cref="FileVersion"/>) the conversion was made from.</param>
public sealed record DownloadStatus(string Id, DownloadState State, double Progress, long? Bytes, string? Message, string? Attempt, string Version);

/// <summary>A conversion and the file to read it from: the ready file, the one ffmpeg is writing, or none yet (queued).</summary>
public sealed record DownloadFile(DownloadStatus Status, string? Path);

/// <summary>
/// A media file's version: its id, size and modification time, the identity every cache of the server uses for it
/// (<see cref="Music.AudioConversions.Stem"/>). A file replaced or changed on disk gets another version; nothing is hashed.
/// </summary>
public static class FileVersion
{
    public static string Of(Guid fileId, long size, DateTime modified) => Music.AudioConversions.Stem(fileId, size, modified);
}

/// <summary>
/// Files for the phone app to download (docs/downloads.md): a fragmented MP4 made once in data/cache/downloads and served
/// while ffmpeg writes it, so the app downloads it as it grows (and writes its seek index at the end). A conversion's
/// id is the file's state and its target, so asking again (after a restart too) finds the same one. One at a time, in
/// the order asked, at a lower priority; a transcode takes a slot only while another stays free for people watching.
/// </summary>
public sealed partial class DownloadConversions(
    FfmpegLocator locator, Func<CancellationToken, Task<TranscodeCapability>> capability, TranscodeSlots slots, StroopwafelCastPaths paths,
    ILogger<DownloadConversions> logger, DownloadSizes? sizes = null) : IAsyncDisposable
{
    /// <summary>Ready files the app hasn't fetched go after this.</summary>
    public static TimeSpan KeepReady { get; set; } = TimeSpan.FromDays(3);

    public static long MaxCacheBytes { get; set; } = 50L * 1024 * 1024 * 1024;

    /// <summary>ffmpeg that reports no progress for this long is stopped (a dead mount, a hung GPU).</summary>
    public static TimeSpan StallTimeout { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>How often a transcode waiting for a free slot looks again.</summary>
    public TimeSpan SlotPoll { get; init; } = TimeSpan.FromSeconds(5);

    private readonly string _dir = Path.Combine(paths.CacheDir, "downloads");
    private readonly ConcurrentDictionary<string, Job> _jobs = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _one = new(1, 1);
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _stopping = new();
    private int _cleaned;

    public bool CanTranscode => locator.FfmpegPath is not null;

    /// <summary>A conversion's id: the file's <see cref="FileVersion"/> and the target's key.</summary>
    public static string IdOf(MediaFileState file, DownloadTarget target) =>
        $"{FileVersion.Of(file.Id, file.Size, file.Modified)}-{target.Key}";

    /// <summary>The source file's version in a conversion's id (its first three parts).</summary>
    public static string VersionOf(string id) => string.Join('-', id.Split('-', 4).Take(3));

    /// <summary>Whether a string is shaped like an id (never a path).</summary>
    public static bool IsId(string id) => IdPattern().IsMatch(id);

    /// <summary>The media file a conversion is of, from its id; null for something that isn't an id.</summary>
    public static Guid? SourceFileOf(string id) => IsId(id) ? Guid.ParseExact(id.AsSpan(0, 32), "N") : null;

    [GeneratedRegex("^[0-9a-f]{32}-[0-9a-f]{1,16}-[0-9a-f]{1,16}-(copy|[0-9]{3,4})(-a[0-9]{1,3}(\\.[0-9]{1,3})*)?$")]
    private static partial Regex IdPattern();

    [GeneratedRegex("^[0-9a-f]{12}$")]
    private static partial Regex AttemptPattern();

    /// <summary>The ready file of a conversion ("{id}.{attempt}.mp4"), or null.</summary>
    public string? ReadyPath(string id)
    {
        if (!Directory.Exists(_dir)) return null;
        return new DirectoryInfo(_dir).EnumerateFiles(id + ".*.mp4")
            .Where(f => AttemptPattern().IsMatch(AttemptIn(id, f.Name)))
            .OrderByDescending(f => f.LastWriteTimeUtc).Select(f => f.FullName).FirstOrDefault();
    }

    /// <summary>
    /// The attempt in a ready file's name ("{id}.{attempt}.mp4"), or "". An id can hold dots itself (two tracks converted:
    /// "…-720-a1.2"), so the attempt is what comes between the id and ".mp4".
    /// </summary>
    private static string AttemptIn(string id, string fileName) =>
        fileName.Length > id.Length + 5 && fileName.StartsWith(id + ".", StringComparison.Ordinal) && fileName.EndsWith(".mp4", StringComparison.Ordinal)
            ? fileName[(id.Length + 1)..^4]
            : "";

    /// <summary>The conversion of <paramref name="source"/> to <paramref name="target"/>: ready, under way, or queued now.</summary>
    public DownloadStatus Request(PlaybackSource source, DownloadTarget target)
    {
        // A disc's main title, read off the disc into a transcode (its MPEG-2 is interlaced, and an MP4 can't take it).
        if (source.Disc is not null && target.Height is null) throw new RemuxException("A disc is always converted.");
        if (locator.FfmpegPath is null) throw new RemuxException("ffmpeg isn't available.");
        var video = source.Video ?? throw new RemuxException("The file has no video stream.");
        if (target.Height is { } h && TranscodePlan.QualityBox(h) is null) throw new RemuxException("height must be 1440, 1080, 720 or 480.");
        CleanOnce();
        var id = IdOf(new MediaFileState(source.File.Id, source.File.Size, source.File.ModifiedAt), target);
        lock (_gate)
        {
            if (_jobs.TryGetValue(id, out var running) && running.State is not DownloadState.Failed) return running.Status;
            if (Ready(id) is { } ready) return ready;
            var job = new Job(id, source, target, video, CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token));
            _jobs[id] = job;
            job.Run = Task.Run(() => RunAsync(job));
            return job.Status;
        }
    }

    /// <summary>Where a conversion is, or null when there's none by that id (never asked, removed, or lost in a restart).</summary>
    public DownloadStatus? Status(string id)
    {
        if (_jobs.TryGetValue(id, out var job)) return job.Status;
        return Ready(id);
    }

    /// <summary>A conversion and where to read it from (the file ffmpeg is writing while it converts), or null.</summary>
    public DownloadFile? File(string id)
    {
        if (_jobs.TryGetValue(id, out var job))
        {
            var status = job.Status;
            // Converting but ffmpeg hasn't made its file yet: nothing to read, as while queued.
            if (status.State is not DownloadState.Ready)
                return new DownloadFile(status, status.State is DownloadState.Converting && job.Part is { } part && System.IO.File.Exists(part) ? part : null);
        }
        var path = ReadyPath(id);
        return path is null ? null : new DownloadFile(ReadyStatus(id, path), path);
    }

    /// <summary>The app has the file (or doesn't want it): a queued or running conversion stops, a ready file goes.</summary>
    public async Task<bool> RemoveAsync(string id)
    {
        var found = false;
        if (_jobs.TryRemove(id, out var job))
        {
            found = true;
            try { await job.Cancel.CancelAsync(); } catch (ObjectDisposedException) { } // it had ended
        }
        try
        {
            while (ReadyPath(id) is { } path)
            {
                System.IO.File.Delete(path);
                found = true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Could not remove the download {Id}: {Message}", id, ex.Message);
        }
        return found;
    }

    private DownloadStatus? Ready(string id) => ReadyPath(id) is { } path ? ReadyStatus(id, path) : null;

    private static DownloadStatus ReadyStatus(string id, string path) =>
        new(id, DownloadState.Ready, 1, new FileInfo(path).Length, null, AttemptIn(id, Path.GetFileName(path)), VersionOf(id));

    private async Task RunAsync(Job job)
    {
        var ct = job.Cancel.Token;
        try
        {
            await _one.WaitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            job.Cancel.Dispose();
            return;
        }
        IDisposable? slot = null;
        var temp = Path.Combine(_dir, $"{job.Id}.{job.Attempt}.part");
        job.Part = temp;
        try
        {
            Directory.CreateDirectory(_dir);
            var started = Stopwatch.StartNew();
            string summary;
            TranscodeEncoder? encoder = null;
            if (job.Target.Height is { } height)
            {
                var hardware = await capability(ct);
                // Leave a slot for people watching (with one slot, take it only when nobody else has it).
                while ((slot = slots.TryTake(Math.Max(1, hardware.MaxTranscodes - 1))) is null)
                    await Task.Delay(SlotPoll, ct);
                job.State = DownloadState.Converting;
                var (w, h) = TranscodePlan.QualityBox(height)!.Value;
                var request = Request(job, temp) with { Transcode = new TranscodeRequest(w, h, height, null) };
                var args = TranscodePlan.Arguments(request, hardware, out var output);
                summary = $"{output.Summary}, {TranscodeCapability.LogName(output.Encoder)}";
                logger.LogInformation("Converting {Path} for a download: {Summary}", job.Source.File.RelativePath, summary);
                var error = await ConvertAsync(job, request, args, temp, ct);
                if (error is not null && hardware.Encoder != TranscodeEncoder.Cpu && !Remuxer.IsGpuBusy(error))
                {
                    logger.LogWarning("The GPU couldn't convert {Path} for a download ({Error}); trying the CPU", job.Source.File.RelativePath, error);
                    args = TranscodePlan.Arguments(request, hardware.OnCpu(), out output);
                    summary = $"{output.Summary}, CPU";
                    error = await ConvertAsync(job, request, args, temp, ct);
                }
                if (error is not null) throw new RemuxException(error);
                encoder = output.Encoder;
            }
            else
            {
                job.State = DownloadState.Converting;
                summary = "copied";
                logger.LogInformation("Converting {Path} for a download: video copied", job.Source.File.RelativePath);
                var request = Request(job, temp);
                if (await ConvertAsync(job, request, Remuxer.Arguments(request), temp, ct) is { } error) throw new RemuxException(error);
            }
            var ready = Path.Combine(_dir, $"{job.Id}.{job.Attempt}.mp4");
            SharedFile.Replace(temp, ready);
            var bytes = new FileInfo(ready).Length;
            job.State = DownloadState.Ready;
            job.Progress = 1;
            job.Bytes = bytes;
            logger.LogInformation("Converted {Path} for a download in {Elapsed} ({Summary}, {Megabytes:0} MB)",
                job.Source.File.RelativePath, started.Elapsed.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture), summary, bytes / 1e6);
            if (sizes is not null && encoder is { } used && job.Target.Height is { } made)
            {
                var aac = job.Target.AacTracks;
                sizes.Learn(await sizes.InputsAsync(job.Source, ct), made, used, a => aac.Contains(a.Index) || !DownloadTarget.CanCopy(a.Codec), bytes);
            }
            Trim();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            logger.LogInformation("Stopped converting {Path} for a download", job.Source.File.RelativePath);
        }
        catch (Exception ex) when (ex is RemuxException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            job.State = DownloadState.Failed;
            job.Message = ex is RemuxException ? $"ffmpeg couldn't convert this file: {ex.Message}" : ex.Message;
            logger.LogWarning("Could not convert {Path} for a download: {Message}", job.Source.File.RelativePath, ex.Message);
        }
        finally
        {
            slot?.Dispose();
            _one.Release();
            try { System.IO.File.Delete(temp); } catch (IOException) { }
            // A finished job is found by its file from now on; a failed one stays to say why until asked again.
            if (job.State is not DownloadState.Failed) _jobs.TryRemove(new KeyValuePair<string, Job>(job.Id, job));
            job.Cancel.Dispose();
        }
    }

    private static RemuxRequest Request(Job job, string output)
    {
        var tracks = job.Source.Audio
            .Select(a => new WholeFileTrack(a, job.Target.AacTracks.Contains(a.Index) || !DownloadTarget.CanCopy(a.Codec)))
            .ToList();
        // The request's one track only matters to streams: a whole file maps every track (none in a silent file).
        var first = job.Source.DefaultAudio ?? job.Video;
        return new RemuxRequest(job.Source, 0, first, false, Whole: new WholeFile(tracks, output));
    }

    /// <summary>Runs ffmpeg into <paramref name="temp"/> (a disc fed to its stdin); null when it worked, else its error.</summary>
    private async Task<string?> ConvertAsync(Job job, RemuxRequest request, List<string> args, string temp, CancellationToken ct)
    {
        var piped = job.Source.Piped;
        var psi = new ProcessStartInfo(locator.FfmpegPath!)
        {
            RedirectStandardError = true, RedirectStandardOutput = true, RedirectStandardInput = piped, UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi.Utf8()) ?? throw new RemuxException("Could not start ffmpeg.");
        try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        _ = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        if (piped) _ = Task.Run(() => Remuxer.PipeAsync(process, request, logger), CancellationToken.None);
        var errors = new Queue<string>();
        var lastProgress = Stopwatch.StartNew();
        var duration = job.Source.Duration;
        var written = 0.0;
        var reading = Task.Run(async () =>
        {
            while (await process.StandardError.ReadLineAsync(CancellationToken.None) is { } line)
            {
                if (line.StartsWith("out_time_us=", StringComparison.Ordinal))
                {
                    if (long.TryParse(line.AsSpan(12), NumberStyles.Integer, CultureInfo.InvariantCulture, out var us) && us > 0 && duration > 0)
                    {
                        written = Math.Max(written, us / 1e6);
                        job.Progress = Math.Clamp(us / 1e6 / duration, 0, 0.99);
                        lastProgress.Restart();
                    }
                }
                else if (!ProgressLine().IsMatch(line))
                {
                    errors.Enqueue(line);
                    if (errors.Count > 10) errors.Dequeue();
                }
            }
        }, CancellationToken.None);
        try
        {
            while (!process.HasExited)
            {
                await Task.WhenAny(process.WaitForExitAsync(ct), Task.Delay(TimeSpan.FromSeconds(1), ct));
                ct.ThrowIfCancellationRequested();
                if (lastProgress.Elapsed > StallTimeout)
                {
                    process.Kill(entireProcessTree: true);
                    return $"no progress for {StallTimeout.TotalMinutes:0} minutes";
                }
            }
            await reading;
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw;
        }
        // ffmpeg stopped by a signal (a container stopping, say) closes a fragmented file and can still exit 0: a run that
        // didn't reach the end isn't the whole film.
        if (process.ExitCode == 0 && duration > 0 && written < duration - Math.Max(10, duration * 0.02))
            return $"ffmpeg stopped at {TimeSpan.FromSeconds(written):h\\:mm\\:ss} of {TimeSpan.FromSeconds(duration):h\\:mm\\:ss}";
        if (process.ExitCode == 0 && System.IO.File.Exists(temp)) return null;
        var tail = string.Join(" ", errors).Trim();
        return tail.Length > 0 ? tail : $"exit code {process.ExitCode}";
    }

    [GeneratedRegex("^[a-z_0-9]+=")]
    private static partial Regex ProgressLine();

    /// <summary>Once per run: parts left by a restart, and files past <see cref="KeepReady"/>.</summary>
    private void CleanOnce()
    {
        if (Interlocked.Exchange(ref _cleaned, 1) == 0)
            try
            {
                if (Directory.Exists(_dir))
                {
                    foreach (var part in Directory.EnumerateFiles(_dir, "*.part")) System.IO.File.Delete(part);
                    // Whole MP4s from before downloads were fragmented ("{id}.mp4", no attempt): the app can't take them.
                    foreach (var old in Directory.EnumerateFiles(_dir, "*.mp4").Where(f => IsId(Path.GetFileNameWithoutExtension(f))))
                        System.IO.File.Delete(old);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning("Download cache clean-up stopped: {Message}", ex.Message);
            }
        Trim();
    }

    /// <summary>
    /// Removes ready files older than <see cref="KeepReady"/> and keeps the rest under <see cref="MaxCacheBytes"/>, the
    /// oldest going first. Runs after every conversion and when one is asked for.
    /// </summary>
    public void Trim()
    {
        if (!Directory.Exists(_dir)) return;
        try
        {
            var files = new DirectoryInfo(_dir).EnumerateFiles("*.mp4").OrderByDescending(f => f.LastWriteTimeUtc).ToList();
            long total = 0;
            foreach (var file in files)
            {
                total += file.Length;
                if (total > MaxCacheBytes || DateTime.UtcNow - file.LastWriteTimeUtc > KeepReady) file.Delete();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Download cache trim stopped: {Message}", ex.Message);
        }
    }

    /// <summary>Removes every ready file (Administration → System → Status); conversions under way go on.</summary>
    public long Clear() => CacheFiles.Delete(_dir, f => f.EndsWith(".mp4", StringComparison.Ordinal));

    public async ValueTask DisposeAsync()
    {
        await _stopping.CancelAsync();
        var running = _jobs.Values.Select(j => j.Run).OfType<Task>().ToList();
        try { await Task.WhenAll(running).WaitAsync(TimeSpan.FromSeconds(5)); } catch (TimeoutException) { }
        _stopping.Dispose();
    }

    private sealed class Job(string id, PlaybackSource source, DownloadTarget target, ProbeStream video, CancellationTokenSource cancel)
    {
        public string Id { get; } = id;
        public PlaybackSource Source { get; } = source;
        public DownloadTarget Target { get; } = target;
        public ProbeStream Video { get; } = video;
        public CancellationTokenSource Cancel { get; } = cancel;
        public Task? Run { get; set; }
        public volatile DownloadState State = DownloadState.Queued;
        public double Progress;
        public long? Bytes;
        public string? Message;

        /// <summary>This run's attempt (a new job is a new run): in the file's name, and the app's check that bytes belong together.</summary>
        public string Attempt { get; } = Guid.NewGuid().ToString("N")[..12];

        /// <summary>The file ffmpeg writes, once converting.</summary>
        public string? Part;

        public DownloadStatus Status
        {
            get
            {
                var state = State;
                var bytes = Bytes;
                if (state == DownloadState.Converting && Part is { } part)
                {
                    var file = new FileInfo(part);
                    bytes = file.Exists ? file.Length : 0;
                }
                return new(Id, state, state == DownloadState.Ready ? 1 : Volatile.Read(ref Progress), bytes, Message,
                    state == DownloadState.Queued ? null : Attempt, VersionOf(Id));
            }
        }
    }
}

/// <summary>What makes a file's conversions its own: its id, size and modification time (a changed file is new).</summary>
public readonly record struct MediaFileState(Guid Id, long Size, DateTime Modified);
