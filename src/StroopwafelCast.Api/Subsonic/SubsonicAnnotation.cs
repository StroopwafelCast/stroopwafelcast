using StroopwafelCast.Api.Endpoints;
using StroopwafelCast.Core.Activity;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Music.Online;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Api.Subsonic;

/// <summary>Favourites (Subsonic's star) and plays (scrobble), the same ones the web shows.</summary>
public static class SubsonicAnnotation
{
    /// <summary>Songs (<c>id</c>), albums (<c>albumId</c>) and artists (<c>artistId</c>) made favourites, or not.</summary>
    public static async Task<IResult> StarAsync(SubsonicRequest r, bool favorite)
    {
        var ids = r.P.Ids("id").Concat(r.P.Ids("albumId")).Concat(r.P.Ids("artistId")).Distinct().ToList();
        if (ids.Count == 0) throw new SubsonicException(10, "Required parameter is missing: id");
        var music = await r.Db.Items.AsNoTracking()
            .Where(i => ids.Contains(i.Id) && (i.Kind == ItemKind.Track || i.Kind == ItemKind.Album || i.Kind == ItemKind.Artist))
            .Select(i => i.Id).ToListAsync(r.Ct);
        if (music.Count == 0) throw new SubsonicException(70, "Not found.");
        var now = DateTime.UtcNow;
        try
        {
            foreach (var id in music) await UserDataWrites.SetFavoriteAsync(r.Db, r.UserId, id, favorite, now, r.Ct);
        }
        catch (Microsoft.Data.Sqlite.SqliteException ex) when (ex.SqliteErrorCode == 19) // the person was removed meanwhile
        {
            throw new SubsonicException(40, "Wrong username or password.");
        }
        return SubsonicResult.Ok();
    }

    /// <summary>
    /// <c>submission</c> (the default): songs played, at <c>time</c> (ms since 1970; an app catching up after playing
    /// offline sends when) or now: each counts a play. Otherwise: what this app plays now, shown in Activity and to
    /// getNowPlaying until the song's end (apps say it once per song).
    /// </summary>
    public static async Task<IResult> ScrobbleAsync(SubsonicRequest r)
    {
        var ids = r.P.Ids("id");
        if (ids.Count == 0) throw new SubsonicException(10, "Required parameter is missing: id");
        var now = DateTime.UtcNow;
        if (r.P.Bool("submission") ?? true)
        {
            var times = r.P.All("time");
            try
            {
                for (var i = 0; i < ids.Count; i++)
                {
                    var said = i < times.Count && long.TryParse(times[i], out var ms) && ms > 0
                        ? DateTimeOffset.FromUnixTimeMilliseconds(Math.Min(ms, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())).UtcDateTime
                        : (DateTime?)null;
                    if (await UserDataWrites.CountPlayAsync(r.Db, r.UserId, ids[i], said ?? now, now, r.Ct) > 0)
                        await r.Service<ListenBrainzService>().PlayedAsync(r.UserId, ids[i], said ?? now, isStart: said is not null, r.Ct);
                }
            }
            catch (Microsoft.Data.Sqlite.SqliteException ex) when (ex.SqliteErrorCode == 19)
            {
                throw new SubsonicException(40, "Wrong username or password.");
            }
            return SubsonicResult.Ok();
        }

        var playing = ids[^1];
        var ticks = await r.Db.Items.AsNoTracking().Where(i => i.Id == playing && i.Kind == ItemKind.Track).Select(i => (long?)(i.RuntimeTicks ?? 0))
            .FirstOrDefaultAsync(r.Ct) ?? throw new SubsonicException(70, "No such song.");
        var length = ticks > 0 ? TimeSpan.FromTicks(ticks) : TimeSpan.FromMinutes(10);
        r.Service<ActivityTracker>().Report(new ActivitySession(r.UserId, "subsonic:" + r.Client, ActivityKind.Music, playing, null, null, 0, false, null,
            r.Http.Connection.RemoteIpAddress?.ToString(), r.Http.Request.Headers.UserAgent.ToString(), now, now, now + length));
        return SubsonicResult.Ok();
    }
}
