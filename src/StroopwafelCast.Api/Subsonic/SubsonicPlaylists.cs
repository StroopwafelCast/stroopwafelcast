using StroopwafelCast.Api.Endpoints;
using StroopwafelCast.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Api.Subsonic;

/// <summary>
/// Playlists as the web has them: a person's own (they change them; shared ones everyone plays, as Subsonic's
/// "public"), and the music folder's .m3u files (read-only). A song can be in one twice.
/// </summary>
public static class SubsonicPlaylists
{
    private const int MaxTracks = 10_000;

    private static async Task<List<SubsonicNode>> NodesAsync(SubsonicRequest r, List<Playlist> playlists)
    {
        var ids = playlists.Select(p => p.Id).ToList();
        var owners = playlists.Where(p => p.OwnerId != null).Select(p => p.OwnerId!.Value).Distinct().ToList();
        var names = await r.Db.Users.AsNoTracking().Where(u => owners.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Username, r.Ct);
        var entries = (await r.Db.PlaylistEntries.AsNoTracking().Where(e => ids.Contains(e.PlaylistId))
                .Join(r.Db.Items, e => e.TrackId, t => t.Id, (e, t) => new { e.PlaylistId, t.RuntimeTicks, Cover = r.Db.Items.Any(a => a.Id == t.ParentId && a.PrimaryImageId != null) })
                .ToListAsync(r.Ct))
            .GroupBy(e => e.PlaylistId).ToDictionary(g => g.Key, g => g.ToList());
        return playlists.Select(p =>
        {
            var list = entries.GetValueOrDefault(p.Id) ?? [];
            var node = new SubsonicNode("playlist").Attr("id", p.Id).Attr("name", p.Name).Attr("comment", "")
                .Attr("owner", p.OwnerId is { } o ? names.GetValueOrDefault(o, "") : "Music folder").Attr("public", p.Shared || p.OwnerId is null)
                .Attr("songCount", list.Count).Attr("duration", SubsonicMapping.Seconds(list.Sum(e => e.RuntimeTicks ?? 0)) ?? 0)
                .Attr("created", p.CreatedAt).Attr("changed", p.UpdatedAt).Attr("coverArt", list.Any(e => e.Cover) ? p.Id : null)
                .Attr("readonly", p.OwnerId != r.UserId);
            node.Id = p.Id;
            return node;
        }).ToList();
    }

    /// <summary>Mine (latest changed first), then others' shared ones, then the music folder's (A–Z): as the web lists them.</summary>
    public static async Task<IResult> ListAsync(SubsonicRequest r)
    {
        var userId = r.UserId;
        var playlists = (await PlaylistEndpoints.Visible(r.Db, userId).ToListAsync(r.Ct))
            .OrderBy(p => p.OwnerId == userId ? 0 : p.OwnerId != null ? 1 : 2)
            .ThenBy(p => p.OwnerId == userId ? -p.UpdatedAt.Ticks : 0)
            .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return SubsonicResult.Ok(new SubsonicNode("playlists").List("playlist", await NodesAsync(r, playlists)));
    }

    private static async Task<SubsonicNode> DetailAsync(SubsonicRequest r, Playlist playlist)
    {
        var trackIds = await r.Db.PlaylistEntries.AsNoTracking().Where(e => e.PlaylistId == playlist.Id).OrderBy(e => e.Position)
            .Select(e => e.TrackId).ToListAsync(r.Ct);
        return (await NodesAsync(r, [playlist]))[0].List("entry", await SubsonicMapping.SongsByIdAsync(r, trackIds, "entry"));
    }

    public static async Task<IResult> GetAsync(SubsonicRequest r)
    {
        var id = r.RequiredId();
        var playlist = await PlaylistEndpoints.Visible(r.Db, r.UserId).FirstOrDefaultAsync(p => p.Id == id, r.Ct)
                       ?? throw new SubsonicException(70, "No such playlist.");
        return SubsonicResult.Ok(await DetailAsync(r, playlist));
    }

    /// <summary>The playlist when this person may change it; 70 when they don't see it, 50 when it isn't theirs.</summary>
    private static async Task<Playlist> OwnAsync(SubsonicRequest r, Guid id)
    {
        var playlist = await r.Db.Playlists.FirstOrDefaultAsync(p => p.Id == id && (p.OwnerId == r.UserId || p.Shared || p.OwnerId == null), r.Ct)
                       ?? throw new SubsonicException(70, "No such playlist.");
        if (playlist.OwnerId != r.UserId)
            throw new SubsonicException(50, playlist.OwnerId is null ? "A playlist in the music folder can't be changed." : "Only the person who made this playlist changes it.");
        return playlist;
    }

    /// <summary>The ids that are songs, in the order given, repeats kept.</summary>
    private static async Task<List<Guid>> SongsAsync(SubsonicRequest r, IReadOnlyList<Guid> ids)
    {
        var wanted = ids.Take(MaxTracks).ToList();
        var distinct = wanted.Distinct().ToList();
        var found = (await r.Db.Items.Where(i => distinct.Contains(i.Id) && i.Kind == ItemKind.Track).Select(i => i.Id).ToListAsync(r.Ct)).ToHashSet();
        return wanted.Where(found.Contains).ToList();
    }

    private static string Name(string? name)
    {
        var trimmed = name?.Trim() ?? "";
        return trimmed.Length is > 0 and <= 256 ? trimmed : throw new SubsonicException(10, "A playlist needs a name of at most 256 characters.");
    }

    /// <summary>A new playlist with these songs, or (with <c>playlistId</c>) the same playlist with these songs instead.</summary>
    public static async Task<IResult> CreateAsync(SubsonicRequest r)
    {
        var songs = await SongsAsync(r, r.P.Ids("songId"));
        Playlist playlist;
        if (r.P.Id("playlistId") is { } existing)
        {
            playlist = await OwnAsync(r, existing);
            if (r.P.Get("name") is { Length: > 0 } name) playlist.Name = Name(name);
            await r.Db.PlaylistEntries.Where(e => e.PlaylistId == playlist.Id).ExecuteDeleteAsync(r.Ct);
        }
        else
        {
            if (!await r.Db.Users.AnyAsync(u => u.Id == r.UserId, r.Ct)) throw new SubsonicException(40, "Wrong username or password.");
            playlist = new Playlist { Name = Name(r.P.Get("name")), OwnerId = r.UserId };
            r.Db.Playlists.Add(playlist);
        }
        r.Db.PlaylistEntries.AddRange(songs.Select((t, i) => new PlaylistEntry { PlaylistId = playlist.Id, TrackId = t, Position = i }));
        playlist.UpdatedAt = DateTime.UtcNow;
        await r.Db.SaveChangesAsync(r.Ct);
        return SubsonicResult.Ok(await DetailAsync(r, playlist));
    }

    /// <summary>Renames it, shares it (<c>public</c>) or not, removes songs by their place, adds songs at the end.</summary>
    public static async Task<IResult> UpdateAsync(SubsonicRequest r)
    {
        var playlist = await OwnAsync(r, r.RequiredId("playlistId"));
        if (r.P.Get("name") is { } name) playlist.Name = Name(name);
        if (r.P.Bool("public") is { } shared) playlist.Shared = shared;

        var entries = await r.Db.PlaylistEntries.Where(e => e.PlaylistId == playlist.Id).OrderBy(e => e.Position).ToListAsync(r.Ct);
        var remove = r.P.All("songIndexToRemove").Select(v => int.TryParse(v, out var i) ? i : -1).Where(i => i >= 0 && i < entries.Count).ToHashSet();
        r.Db.PlaylistEntries.RemoveRange(remove.Select(i => entries[i]));
        var kept = entries.Where((_, i) => !remove.Contains(i)).ToList();
        for (var i = 0; i < kept.Count; i++) kept[i].Position = i;
        var added = (await SongsAsync(r, r.P.Ids("songIdToAdd"))).Take(Math.Max(0, MaxTracks - kept.Count)).ToList();
        r.Db.PlaylistEntries.AddRange(added.Select((t, i) => new PlaylistEntry { PlaylistId = playlist.Id, TrackId = t, Position = kept.Count + i }));
        playlist.UpdatedAt = DateTime.UtcNow;
        await r.Db.SaveChangesAsync(r.Ct);
        return SubsonicResult.Ok();
    }

    public static async Task<IResult> DeleteAsync(SubsonicRequest r)
    {
        var playlist = await OwnAsync(r, r.RequiredId());
        r.Db.Playlists.Remove(playlist);
        await r.Db.SaveChangesAsync(r.Ct);
        return SubsonicResult.Ok();
    }
}
