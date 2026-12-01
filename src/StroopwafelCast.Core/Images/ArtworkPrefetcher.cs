using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace StroopwafelCast.Core.Images;

/// <summary>
/// Downloads the TMDB artwork pages show ahead of time, in the background, so browsing stops waiting for TMDB: grid
/// posters first, then backdrops, season posters, episode stills and cast photos (<see cref="ImageStore.TmdbImagesToFetchAsync"/>).
/// It never holds anything up: a scan (or Identify, Refresh, another episode order or art preference) only asks for a
/// pass, and asking during a pass makes one more pass after it. Until it gets there, an image downloads on first view
/// as before, and a view of an image it's fetching waits for that same download.
/// A few at a time (<see cref="ImageOptions.PrefetchConcurrency"/>), so the TMDB client's other image slots stay free
/// for what people are looking at. Failures in a row (TMDB or the internet down) end the pass; it tries again later.
/// </summary>
public sealed class ArtworkPrefetcher(ImageStore images, IOptions<StroopwafelCastOptions> options, ILogger<ArtworkPrefetcher> logger, TaskBoard? board = null)
{
    public const int FailuresBeforeStopping = 5;
    public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(30);

    private readonly Channel<bool> _requests = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    /// <summary>Images TMDB answered 404 for: not asked for again until a restart (a refresh with a new picture is a new path).</summary>
    private readonly ConcurrentDictionary<string, byte> _gone = new(StringComparer.Ordinal);

    private volatile bool _busy;

    public bool Enabled => options.Value.Images.Prefetch;

    /// <summary>The <see cref="TaskBoard"/>'s name for it.</summary>
    public const string TaskKey = "artwork";

    /// <summary>Whether a pass runs or is asked for.</summary>
    public bool Busy => _busy || _requests.Reader.Count > 0;

    /// <summary>When it tries again after failures ended the last pass; null when it waits to be asked.</summary>
    public DateTime? RetryAt { get; private set; }

    /// <summary>Asks for a pass; returns at once.</summary>
    public void Request()
    {
        if (Enabled) _requests.Writer.TryWrite(true);
    }

    /// <summary>Runs passes as they're asked for until <paramref name="stoppingToken"/> fires.</summary>
    public async Task RunAsync(CancellationToken stoppingToken)
    {
        if (!Enabled) return;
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
                    logger.LogWarning(ex, "Downloading TMDB artwork failed");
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

    /// <summary>Downloads what's missing; true when some downloads failed (so it tries again later).</summary>
    private async Task<bool> PassAsync(CancellationToken ct)
    {
        using var run = board?.Begin(TaskKey);
        var wanted = (await images.TmdbImagesToFetchAsync(ct)).Where(i => !_gone.ContainsKey(i.Key)).ToList();
        if (wanted.Count == 0)
        {
            run?.Finish(TaskResult.Ok, "Nothing new to download");
            return false;
        }

        var started = Stopwatch.GetTimestamp();
        var saved = 0;
        var gone = 0;
        var failed = 0;
        var inARow = 0;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            await Parallel.ForEachAsync(wanted, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, options.Value.Images.PrefetchConcurrency), CancellationToken = stop.Token },
                async (image, token) =>
                {
                    run?.Report(Volatile.Read(ref saved) + Volatile.Read(ref gone) + Volatile.Read(ref failed), wanted.Count);
                    switch (await images.DownloadTmdbAsync(image, token))
                    {
                        case TmdbDownload.Saved:
                            Interlocked.Increment(ref saved);
                            Interlocked.Exchange(ref inARow, 0);
                            break;
                        case TmdbDownload.Gone:
                            _gone[image.Key] = 0;
                            Interlocked.Increment(ref gone);
                            Interlocked.Exchange(ref inARow, 0);
                            break;
                        default:
                            Interlocked.Increment(ref failed);
                            if (Interlocked.Increment(ref inARow) >= FailuresBeforeStopping) await stop.CancelAsync();
                            break;
                    }
                });
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Stopped downloading TMDB artwork after {Failures} failures in a row ({Saved} of {Count} downloaded); trying again in {Minutes} minutes",
                FailuresBeforeStopping, saved, wanted.Count, RetryAfter.TotalMinutes);
            run?.Finish(TaskResult.Failed, $"Stopped after {FailuresBeforeStopping} failures in a row ({saved} of {wanted.Count} downloaded)");
            return true;
        }
        logger.LogInformation("Downloaded {Saved} of {Count} TMDB images in {Seconds:0.0} s{Gone}{Failed}", saved, wanted.Count,
            Stopwatch.GetElapsedTime(started).TotalSeconds, gone > 0 ? $"; {gone} no longer on TMDB" : "", failed > 0 ? $"; {failed} failed, trying again later" : "");
        run?.Finish(failed > 0 ? TaskResult.Partial : TaskResult.Ok,
            $"{saved} of {wanted.Count} downloaded{(gone > 0 ? $", {gone} no longer on TMDB" : "")}{(failed > 0 ? $", {failed} failed" : "")}");
        return failed > 0;
    }

    /// <summary>For tests: waits until no pass is running or asked for.</summary>
    public async Task WaitForIdleAsync(TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(60));
        while (_busy || _requests.Reader.Count > 0)
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("The artwork prefetch did not finish in time.");
            await Task.Delay(25);
        }
    }
}
