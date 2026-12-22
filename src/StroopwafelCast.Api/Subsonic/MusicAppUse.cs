using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using StroopwafelCast.Core.Data;

namespace StroopwafelCast.Api.Subsonic;

/// <summary>
/// The music app each person last used and when, for Administration → Music. An app asks for every cover and song, so
/// it is written at most once an hour, or once a minute when it is another app; the newest is kept in memory.
/// </summary>
public sealed class MusicAppUse(IDbContextFactory<StroopwafelCastDbContext> dbFactory, TimeProvider time)
{
    private static readonly TimeSpan WriteEvery = TimeSpan.FromHours(1);
    private static readonly TimeSpan WriteAppEvery = TimeSpan.FromMinutes(1);

    private sealed class Entry
    {
        public string App = "";
        public DateTime At;
        public string WrittenApp = "";
        public DateTime WrittenAt;
    }

    private readonly ConcurrentDictionary<Guid, Entry> _last = new();

    /// <summary>This person's app asked for something now.</summary>
    public async Task NoteAsync(Guid userId, string app)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var entry = _last.GetOrAdd(userId, _ => new Entry());
        lock (entry)
        {
            (entry.App, entry.At) = (app, now);
            var since = now - entry.WrittenAt;
            if (since < WriteAppEvery || (since < WriteEvery && entry.WrittenApp == app)) return;
            (entry.WrittenApp, entry.WrittenAt) = (app, now);
        }
        await using var db = await dbFactory.CreateDbContextAsync();
        await db.Users.Where(u => u.Id == userId && u.ProtectedAppPassword != null)
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.MusicApp, app).SetProperty(x => x.MusicAppUsedAt, now), CancellationToken.None);
    }

    /// <summary>The last use: the one in memory, else what the database has.</summary>
    public (string? App, DateTime? At) Last(Guid userId, string? app, DateTime? at) =>
        _last.TryGetValue(userId, out var entry) && entry.At > (at ?? DateTime.MinValue) ? (entry.App, entry.At) : (app, at);

    /// <summary>Their app password was replaced or removed: its use goes with it.</summary>
    public void Forget(Guid userId) => _last.TryRemove(userId, out _);
}
