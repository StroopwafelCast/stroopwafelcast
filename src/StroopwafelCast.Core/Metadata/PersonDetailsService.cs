using System.Collections.Concurrent;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Metadata.Tmdb;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace StroopwafelCast.Core.Metadata;

/// <summary>
/// Biography, birth and death for the person page, fetched from TMDB when the page is first opened and refreshed
/// after <see cref="TmdbOptions.RefreshDays"/>.
/// <list type="bullet">
/// <item>Only a first fetch is waited for, and only up to <see cref="TmdbOptions.PersonTimeoutSeconds"/>; a refresh runs
/// in the background while the page shows what's stored.</item>
/// <item>One fetch per person at a time, on the service's own token: a hover preload and the visit share it, and a
/// cancelled request never cancels it.</item>
/// <item>After TMDB fails, nobody waits on it for <see cref="FailureCooldown"/>.</item>
/// </list>
/// </summary>
public sealed class PersonDetailsService(
    IDbContextFactory<StroopwafelCastDbContext> dbFactory,
    TmdbClient tmdb,
    IOptions<StroopwafelCastOptions> options,
    TimeProvider time,
    ILogger<PersonDetailsService> logger) : IDisposable
{
    public static readonly TimeSpan FailureCooldown = TimeSpan.FromMinutes(10);

    private readonly ConcurrentDictionary<Guid, Lazy<Task>> _inFlight = new();
    private readonly CancellationTokenSource _stopping = new();
    private long _failedAtTicks;

    private TmdbOptions Options => options.Value.Tmdb;

    /// <summary>
    /// Makes sure the person's details are fetched: waits briefly when there are none yet, starts a background refresh
    /// when they're old, and does nothing when they're fresh, TMDB isn't configured or it failed recently.
    /// </summary>
    public async Task EnsureAsync(Guid personId, int tmdbId, DateTime? refreshedAt, string language, CancellationToken ct)
    {
        if (!tmdb.IsConfigured) return;
        var now = time.GetUtcNow().UtcDateTime;
        if (refreshedAt is { } r && now - r < TimeSpan.FromDays(Options.RefreshDays)) return;
        var failedAt = Interlocked.Read(ref _failedAtTicks);
        if (failedAt != 0 && now - new DateTime(failedAt, DateTimeKind.Utc) < FailureCooldown) return;

        var fetch = _inFlight.GetOrAdd(personId, id => new Lazy<Task>(() => FetchAsync(id, tmdbId, language))).Value;
        if (refreshedAt is not null) return; // stale: refresh in the background
        try
        {
            await fetch.WaitAsync(TimeSpan.FromSeconds(Options.PersonTimeoutSeconds), ct);
        }
        catch (TimeoutException)
        {
            // Show the page without the bio; the fetch carries on and the next visit has it.
        }
    }

    private async Task FetchAsync(Guid personId, int tmdbId, string language)
    {
        await Task.Yield(); // never run the fetch inside GetOrAdd
        var ct = _stopping.Token;
        try
        {
            var person = await tmdb.GetPersonAsync(tmdbId, ct);
            var now = time.GetUtcNow().UtcDateTime;
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            // ExecuteUpdate: no tracked entity to conflict with a scan, and a person removed meanwhile updates 0 rows.
            if (person is null)
            {
                await db.People.Where(p => p.Id == personId).ExecuteUpdateAsync(s => s.SetProperty(p => p.DetailsRefreshedAt, now), ct);
                return;
            }
            var biography = PickBiography(person, language);
            var birthplace = person.PlaceOfBirth is { Length: > 256 } place ? place[..256] : person.PlaceOfBirth;
            await db.People.Where(p => p.Id == personId).ExecuteUpdateAsync(s => s
                .SetProperty(p => p.Biography, biography)
                .SetProperty(p => p.Birthday, person.Birthday)
                .SetProperty(p => p.Deathday, person.Deathday)
                .SetProperty(p => p.Birthplace, birthplace)
                .SetProperty(p => p.DetailsRefreshedAt, now), ct);
        }
        catch (TmdbUnavailableException ex)
        {
            Interlocked.Exchange(ref _failedAtTicks, time.GetUtcNow().UtcDateTime.Ticks);
            logger.LogDebug("No person details for TMDB {TmdbId}: {Reason}", tmdbId, ex.Message);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Fetching person details for TMDB {TmdbId} failed", tmdbId);
        }
        finally
        {
            _inFlight.TryRemove(personId, out _);
        }
    }

    /// <summary>The biography in the library language (same region first), else the English one, else none.</summary>
    public static string? PickBiography(TmdbPerson person, string language)
    {
        var (lang, region) = TmdbMapper.Split(language);
        var translations = person.Translations?.Translations ?? [];
        var own = translations
            .Where(t => string.Equals(t.Language, lang, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(t.Data.Biography))
            .OrderByDescending(t => string.Equals(t.Country, region, StringComparison.OrdinalIgnoreCase))
            .Select(t => t.Data.Biography)
            .FirstOrDefault();
        var text = own ?? (string.IsNullOrWhiteSpace(person.Biography) ? null : person.Biography);
        return text?.Trim();
    }

    public void Dispose()
    {
        _stopping.Cancel();
        _stopping.Dispose();
    }
}
