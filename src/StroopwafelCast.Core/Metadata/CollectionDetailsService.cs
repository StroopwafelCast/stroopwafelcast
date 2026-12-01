using System.Collections.Concurrent;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Metadata.Tmdb;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace StroopwafelCast.Core.Metadata;

/// <summary>
/// A collection's overview and how many films TMDB counts in it, fetched when its page is first opened and refreshed
/// after <see cref="TmdbOptions.RefreshDays"/>, like person bios (<see cref="PersonDetailsService"/>): only a first
/// fetch is waited for, briefly; one fetch per collection at a time; nobody waits after a failure for a while.
/// </summary>
public sealed class CollectionDetailsService(
    IDbContextFactory<StroopwafelCastDbContext> dbFactory,
    TmdbClient tmdb,
    IOptions<StroopwafelCastOptions> options,
    TimeProvider time,
    ILogger<CollectionDetailsService> logger) : IDisposable
{
    private readonly ConcurrentDictionary<Guid, Lazy<Task>> _inFlight = new();
    private readonly CancellationTokenSource _stopping = new();
    private long _failedAtTicks;

    private TmdbOptions Options => options.Value.Tmdb;

    public async Task EnsureAsync(Guid collectionId, int tmdbId, DateTime? refreshedAt, string language, CancellationToken ct)
    {
        if (!tmdb.IsConfigured) return;
        var now = time.GetUtcNow().UtcDateTime;
        if (refreshedAt is { } r && now - r < TimeSpan.FromDays(Options.RefreshDays)) return;
        var failedAt = Interlocked.Read(ref _failedAtTicks);
        if (failedAt != 0 && now - new DateTime(failedAt, DateTimeKind.Utc) < PersonDetailsService.FailureCooldown) return;

        var fetch = _inFlight.GetOrAdd(collectionId, id => new Lazy<Task>(() => FetchAsync(id, tmdbId, language))).Value;
        if (refreshedAt is not null) return; // stale: refresh in the background
        try
        {
            await fetch.WaitAsync(TimeSpan.FromSeconds(Options.PersonTimeoutSeconds), ct);
        }
        catch (TimeoutException)
        {
            // Show the page without the overview; the fetch carries on.
        }
    }

    private async Task FetchAsync(Guid collectionId, int tmdbId, string language)
    {
        await Task.Yield(); // never run the fetch inside GetOrAdd
        var ct = _stopping.Token;
        try
        {
            var collection = await tmdb.GetCollectionAsync(tmdbId, language, ct);
            var now = time.GetUtcNow().UtcDateTime;
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            if (collection is null)
            {
                await db.Collections.Where(c => c.Id == collectionId).ExecuteUpdateAsync(s => s.SetProperty(c => c.DetailsRefreshedAt, now), ct);
                return;
            }
            var overview = TmdbMapper.CollectionOverview(collection, language);
            if (overview is { Length: > 4096 }) overview = overview[..4096];
            int? parts = collection.Parts.Count > 0 ? collection.Parts.Count : null;
            await db.Collections.Where(c => c.Id == collectionId).ExecuteUpdateAsync(s => s
                .SetProperty(c => c.Overview, c => c.OverviewLocked ? c.Overview : overview)
                .SetProperty(c => c.PartCount, parts)
                .SetProperty(c => c.DetailsRefreshedAt, now), ct);
        }
        catch (TmdbUnavailableException ex)
        {
            Interlocked.Exchange(ref _failedAtTicks, time.GetUtcNow().UtcDateTime.Ticks);
            logger.LogDebug("No collection details for TMDB {TmdbId}: {Reason}", tmdbId, ex.Message);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Fetching collection details for TMDB {TmdbId} failed", tmdbId);
        }
        finally
        {
            _inFlight.TryRemove(collectionId, out _);
        }
    }

    public void Dispose()
    {
        _stopping.Cancel();
        _stopping.Dispose();
    }
}
