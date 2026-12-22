using System.Collections.Concurrent;
using System.Diagnostics;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Probing;
using Microsoft.Extensions.Logging;
using StroopwafelCast.Core.IO;

namespace StroopwafelCast.Core.Music;

/// <summary>What a song is converted to: AAC in an MP4 (<c>aac</c>) or MP3 (<c>mp3</c>), at a bitrate in kbps.</summary>
public sealed record AudioTarget(string Format, int Kbps)
{
    /// <summary>What the web player asks for: AAC at 256 kbps.</summary>
    public static readonly AudioTarget Default = new("aac", 256);

    /// <summary>The bitrates a conversion is made at (an asked one goes down to the nearest).</summary>
    public static readonly int[] Bitrates = [64, 96, 128, 160, 192, 256, 320];

    public string Extension => Format == "mp3" ? "mp3" : "m4a";

    public string Mime => Format == "mp3" ? "audio/mpeg" : "audio/mp4";

    /// <summary>The largest of <see cref="Bitrates"/> at or under <paramref name="kbps"/> (at least the smallest).</summary>
    public static int Round(int kbps) => Bitrates.LastOrDefault(b => b <= kbps, Bitrates[0]);
}

/// <summary>
/// Songs converted once and kept in data/cache/music: for a browser that can't play them (WMA anywhere, ALAC in Chrome
/// and Firefox, Vorbis on older Safari, APE, …: AAC 256k in an MP4 with its index in front), and for music apps asking
/// for a lower bitrate or another format (<see cref="AudioTarget"/>). Served like any file: range requests, seeking,
/// and the iPhone playing on with the screen locked. Requests for a conversion being made share it. The cache is
/// capped (<see cref="MusicSettings.ConversionGigabytes"/>), the least recently played going first.
/// </summary>
public sealed class AudioConversions(FfmpegLocator locator, StroopwafelCastPaths paths, MusicSettingsStore settings, ILogger<AudioConversions> logger)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(5);

    private readonly string _dir = Path.Combine(paths.CacheDir, "music");
    private readonly ConcurrentDictionary<string, Lazy<Task<string?>>> _running = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _slots = new(2);

    public bool IsAvailable => locator.FfmpegPath is not null;

    /// <summary>What every conversion of a file's current state starts with: a changed file is a new conversion.</summary>
    public static string Stem(Guid fileId, long size, DateTime modified) => $"{fileId:N}-{size:x}-{modified.Ticks:x}";

    /// <summary>The cached file's name (AAC 256k keeps the name it had before there were others).</summary>
    public static string Name(Guid fileId, long size, DateTime modified, AudioTarget? target = null) =>
        target is null || target == AudioTarget.Default
            ? Stem(fileId, size, modified) + ".m4a"
            : $"{Stem(fileId, size, modified)}-{target.Format}{target.Kbps}.{target.Extension}";

    /// <summary>The converted file (converting it now if it isn't there yet), or null when it can't be converted.</summary>
    public Task<string?> GetAsync(Guid fileId, long size, DateTime modified, string source, CancellationToken ct) =>
        GetAsync(fileId, size, modified, source, AudioTarget.Default, ct);

    /// <inheritdoc cref="GetAsync(Guid, long, DateTime, string, CancellationToken)"/>
    public async Task<string?> GetAsync(Guid fileId, long size, DateTime modified, string source, AudioTarget target, CancellationToken ct)
    {
        var destination = Path.Combine(_dir, Name(fileId, size, modified, target));
        if (File.Exists(destination))
        {
            Touch(destination);
            return destination;
        }
        var job = _running.GetOrAdd(destination, d => new Lazy<Task<string?>>(() => ConvertAsync(source, d, target)));
        return await job.Value.WaitAsync(ct);
    }

    /// <summary>ffmpeg's arguments for a conversion: the first sound, in stereo, an MP4's index in front.</summary>
    public static List<string> Arguments(string source, string output, AudioTarget target)
    {
        var args = new List<string> { "-nostdin", "-v", "error", "-y", "-i", source, "-map", "0:a:0", "-vn" };
        args.AddRange(target.Format == "mp3"
            ? ["-c:a", "libmp3lame", "-b:a", $"{target.Kbps}k", "-ac", "2", "-f", "mp3"]
            : ["-c:a", "aac", "-b:a", $"{target.Kbps}k", "-ac", "2", "-movflags", "+faststart", "-f", "mp4"]);
        args.Add(output);
        return args;
    }

    private async Task<string?> ConvertAsync(string source, string destination, AudioTarget target)
    {
        await _slots.WaitAsync();
        var temp = destination + $".{Guid.NewGuid():N}.part";
        try
        {
            Directory.CreateDirectory(_dir);
            var psi = new ProcessStartInfo(locator.FfmpegPath!) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
            foreach (var arg in Arguments(source, temp, target)) psi.ArgumentList.Add(arg);
            var stopwatch = Stopwatch.StartNew();
            using var process = Process.Start(psi.Utf8())!;
            var errors = process.StandardError.ReadToEndAsync();
            _ = process.StandardOutput.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(Timeout);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                logger.LogWarning("Converting {File} took longer than {Minutes} minutes", Path.GetFileName(source), Timeout.TotalMinutes);
                return null;
            }
            if (process.ExitCode != 0 || !File.Exists(temp))
            {
                logger.LogWarning("Could not convert {File}: {Error}", Path.GetFileName(source), (await errors).Trim());
                return null;
            }
            SharedFile.Replace(temp, destination);
            logger.LogInformation("Converted {File} for playing in {Seconds:0.0} s", Path.GetFileName(source), stopwatch.Elapsed.TotalSeconds);
            Trim((await settings.GetAsync(CancellationToken.None)).ConversionBytes);
            return destination;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            logger.LogWarning("Could not convert {File}: {Message}", Path.GetFileName(source), ex.Message);
            return null;
        }
        finally
        {
            try { File.Delete(temp); } catch (IOException) { }
            _slots.Release();
            _running.TryRemove(destination, out _);
        }
    }

    /// <summary>
    /// Removes conversions of files that are gone or changed (after a scan): <paramref name="live"/> are the
    /// <see cref="Stem"/>s still wanted.
    /// </summary>
    public void Sweep(IReadOnlySet<string> live)
    {
        if (!Directory.Exists(_dir)) return;
        try
        {
            foreach (var file in Converted(new DirectoryInfo(_dir)).Select(f => f.FullName).ToList())
                if (!live.Contains(StemOf(Path.GetFileName(file)))) File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Music cache sweep stopped: {Message}", ex.Message);
        }
    }

    /// <summary>
    /// Removes every conversion (Administration → System → Status), leaving ones being made (<c>.part</c>); songs are
    /// converted again when next played. Returns the bytes freed.
    /// </summary>
    public long Clear() =>
        Configuration.CacheFiles.Delete(_dir, f => f.EndsWith(".m4a", StringComparison.Ordinal) || f.EndsWith(".mp3", StringComparison.Ordinal));

    /// <summary>A conversion's <see cref="Stem"/> from its name ("{file}-{size}-{time}" before any "-aac128" and the extension).</summary>
    public static string StemOf(string name) => string.Join('-', Path.GetFileNameWithoutExtension(name).Split('-').Take(3));

    private static IEnumerable<FileInfo> Converted(DirectoryInfo dir) =>
        dir.EnumerateFiles("*.m4a").Concat(dir.EnumerateFiles("*.mp3"));

    /// <summary>The bytes the conversions take now.</summary>
    public long Size() => Configuration.CacheFiles.Size(_dir).Bytes;

    /// <summary>Keeps the cache under its cap: the files played longest ago go first.</summary>
    public void Trim(long maxBytes)
    {
        if (!Directory.Exists(_dir)) return;
        try
        {
            var files = Converted(new DirectoryInfo(_dir)).OrderByDescending(f => f.LastWriteTimeUtc).ToList();
            long total = 0;
            foreach (var file in files)
            {
                total += file.Length;
                if (total > maxBytes) file.Delete();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Music cache trim stopped: {Message}", ex.Message);
        }
    }

    /// <summary>A conversion played again counts as new for <see cref="Trim"/> (it's our own file, never a media file).</summary>
    private static void Touch(string path)
    {
        try
        {
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Read-only cache: it's still served.
        }
    }
}
