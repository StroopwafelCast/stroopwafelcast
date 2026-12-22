using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Music;
using StroopwafelCast.Core.Music.Online;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Api.Subsonic;

/// <summary>
/// Lyrics for music apps, from <see cref="LyricsService"/> (so an app asking counts as playing): OpenSubsonic's
/// <c>getLyricsBySongId</c> (the <c>songLyrics</c> extension: timed lines when known) and the old <c>getLyrics</c>
/// (plain text, found by artist and title).
/// </summary>
public static class SubsonicLyrics
{
    public static async Task<IResult> BySongIdAsync(SubsonicRequest r)
    {
        var id = r.RequiredId();
        if (!await r.Db.Items.AnyAsync(t => t.Id == id, r.Ct)) throw new SubsonicException(70, "No such song.");
        var lyrics = await r.Service<LyricsService>().GetAsync(id, r.Ct) ?? throw new SubsonicException(70, "No such song.");
        var list = new SubsonicNode("lyricsList");
        if (lyrics.Lines is not { Count: > 0 } && lyrics.Text is null) return SubsonicResult.Ok(list.List("structuredLyrics", []));

        var song = await r.Db.Items.AsNoTracking().Where(t => t.Id == id)
            .Select(t => new
            {
                t.Title,
                Artist = r.Db.TrackArtists.Where(l => l.TrackId == t.Id).OrderBy(l => l.Order)
                    .Join(r.Db.Items, l => l.ArtistId, a => a.Id, (l, a) => a.Title).FirstOrDefault(),
            })
            .FirstAsync(r.Ct);
        var synced = lyrics.Lines is { Count: > 0 };
        var lines = synced
            ? lyrics.Lines!.Select(l => new SubsonicNode("line").Attr("start", l.StartMs).Value(l.Text))
            : lyrics.Text!.Split('\n').Select(t => new SubsonicNode("line").Value(t.TrimEnd()));
        var structured = new SubsonicNode("structuredLyrics")
            .Attr("displayArtist", song.Artist)
            .Attr("displayTitle", song.Title)
            .Attr("lang", "xxx")
            .Attr("offset", 0)
            .Attr("synced", synced)
            .List("line", lines);
        return SubsonicResult.Ok(list.List("structuredLyrics", [structured]));
    }

    public static async Task<IResult> ByArtistAndTitleAsync(SubsonicRequest r)
    {
        var artist = r.P.Get("artist")?.Trim();
        var title = r.P.Get("title")?.Trim();
        var node = new SubsonicNode("lyrics");
        if (string.IsNullOrEmpty(title)) return SubsonicResult.Ok(node);

        var candidates = await r.Db.Items.AsNoTracking()
            .Where(t => t.Kind == ItemKind.Track && EF.Functions.Like(t.Title, title))
            .Select(t => new
            {
                t.Id, t.Title,
                Artists = r.Db.TrackArtists.Where(l => l.TrackId == t.Id).OrderBy(l => l.Order)
                    .Join(r.Db.Items, l => l.ArtistId, a => a.Id, (l, a) => a.Title).ToList(),
            })
            .Take(50).ToListAsync(r.Ct);
        var key = string.IsNullOrEmpty(artist) ? null : MusicNaming.Key(artist);
        var song = candidates.FirstOrDefault(c => key is null || c.Artists.Any(a => MusicNaming.Key(a) == key));
        if (song is null) return SubsonicResult.Ok(node);

        var lyrics = await r.Service<LyricsService>().GetAsync(song.Id, r.Ct);
        if (lyrics?.Text is not { } text) return SubsonicResult.Ok(node);
        return SubsonicResult.Ok(node.Attr("artist", song.Artists.FirstOrDefault()).Attr("title", song.Title).Value(text));
    }
}
