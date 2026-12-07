using System.Collections.Concurrent;
using System.Text;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Metadata;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace StroopwafelCast.Core.Music.Online;

public enum LyricsSource
{
    None,

    /// <summary>A <c>.lrc</c> file next to the song.</summary>
    LrcFile,

    /// <summary>The song file's own tags.</summary>
    Tags,

    Lrclib,
}

/// <summary>A song's lyrics as shown: timed lines when known, else plain text; <see cref="Pending"/> while LRCLIB is still being asked.</summary>
public sealed record SongLyrics(LyricsSource Source, List<LyricLine>? Lines, string? Text, bool Instrumental, bool Pending, bool Chosen)
{
    public static readonly SongLyrics None = new(LyricsSource.None, null, null, false, false, false);
}

/// <summary>
/// A song's lyrics, looked for when someone asks (playing it, or a music app): an admin's choice, else a <c>.lrc</c>
/// next to the song, else the file's tags (both read each time, never copied), else LRCLIB (the server's, Administration →
/// Metadata fetching, unless lyrics are off there) for libraries that fetch lyrics (stored; "nothing" asked again after <c>RefreshDays</c>). Never a pass over the library: LRCLIB
/// is one volunteer's service.
/// </summary>
public sealed class LyricsService(
    IDbContextFactory<StroopwafelCastDbContext> dbFactory,
    MusicInfoClients clients,
    IOptions<StroopwafelCastOptions> options,
    MetadataSettingsStore settings,
    TimeProvider time,
    ILogger<LyricsService> logger) : IDisposable
{
    /// <summary>How far LRCLIB's length may be from ours (its own rule for a match).</summary>
    private const double DurationSlackSeconds = 2;

    private static readonly TimeSpan LocalTimeout = TimeSpan.FromSeconds(5);

    private readonly ConcurrentDictionary<Guid, Lazy<Task>> _inFlight = new();
    private readonly CancellationTokenSource _stopping = new();
    private int _failures;
    private DateTime? _pausedUntil;

    private MusicInfoOptions Options => options.Value.MusicInfo;

    private sealed record Song(Guid Id, string Title, string? Artist, string? Album, bool Single, long? RuntimeTicks, string? Path, bool Fetch);

    /// <summary>The song's lyrics; null when it isn't a song. Waits up to <see cref="MusicInfoOptions.LyricsTimeoutSeconds"/> for LRCLIB.</summary>
    public async Task<SongLyrics?> GetAsync(Guid trackId, CancellationToken ct)
    {
        var song = await SongAsync(trackId, ct);
        if (song is null) return null;
        var stored = await StoredAsync(trackId, ct);
        if (stored is { Chosen: true }) return FromStored(stored);

        if (song.Path is not null && await LocalAsync(song.Path, song.Title, ct) is { } local) return local;

        var now = time.GetUtcNow().UtcDateTime;
        if (stored is { State: LyricsState.Found or LyricsState.Instrumental }) return FromStored(stored);
        if (stored is { State: LyricsState.NotFound } && stored.CheckedAt > now.AddDays(-Options.RefreshDays)) return SongLyrics.None;
        if (!Options.Enabled || !settings.Current.Lyrics || !song.Fetch || _pausedUntil > now) return SongLyrics.None;

        try
        {
            await LookupOnceAsync(song).WaitAsync(TimeSpan.FromSeconds(Options.LyricsTimeoutSeconds), ct);
        }
        catch (TimeoutException)
        {
            return SongLyrics.None with { Pending = true };
        }
        catch (MusicInfoUnavailableException)
        {
            return SongLyrics.None;
        }
        return await StoredAsync(trackId, ct) is { } found ? FromStored(found) : SongLyrics.None;
    }

    /// <summary>LRCLIB's search for an admin picking other lyrics.</summary>
    public Task<List<LrclibRecord>> SearchAsync(string text, CancellationToken ct) => clients.LrclibSearchAsync(text, null, ct);

    /// <summary>
    /// An admin's choice: an LRCLIB record (false when LRCLIB doesn't have it), no lyrics, or (both null and false)
    /// automatic again, which forgets the choice and what was found.
    /// </summary>
    public async Task<bool> ChooseAsync(Guid trackId, long? lrclibId, bool none, CancellationToken ct)
    {
        LrclibRecord? record = null;
        if (lrclibId is { } id && (record = await clients.LrclibByIdAsync(id, ct)) is null) return false;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var row = await db.Lyrics.FindAsync([trackId], ct);
        if (record is null && !none)
        {
            if (row is not null) db.Lyrics.Remove(row);
        }
        else
        {
            var chosen = record is null ? new TrackLyrics { ItemId = trackId, State = LyricsState.NotFound } : ToRow(trackId, record);
            chosen.Chosen = true;
            if (!await SaveAsync(db, row, chosen, ct)) return true;
        }
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>Puts these lyrics in the song's row (made when there's none and the song is still there); false when it's gone.</summary>
    private async Task<bool> SaveAsync(StroopwafelCastDbContext db, TrackLyrics? row, TrackLyrics values, CancellationToken ct)
    {
        values.CheckedAt = time.GetUtcNow().UtcDateTime;
        if (row is null)
        {
            if (!await db.Items.AnyAsync(i => i.Id == values.ItemId, ct)) return false;
            db.Lyrics.Add(values);
        }
        else db.Entry(row).CurrentValues.SetValues(values);
        return true;
    }

    private async Task<Song?> SongAsync(Guid trackId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var row = await db.Items.AsNoTracking().Where(t => t.Id == trackId && t.Kind == ItemKind.Track)
            .Select(t => new
            {
                t.Id, t.Title, t.RuntimeTicks,
                Artist = db.TrackArtists.Where(l => l.TrackId == t.Id).OrderBy(l => l.Order)
                    .Join(db.Items, l => l.ArtistId, a => a.Id, (l, a) => a.Title).FirstOrDefault(),
                Album = db.Items.Where(a => a.Id == t.ParentId).Select(a => new
                {
                    a.Title, a.AlbumType,
                    Artist = db.Items.Where(p => p.Id == a.ParentId).Select(p => p.Title).FirstOrDefault(),
                }).FirstOrDefault(),
                File = t.Files.Select(f => new
                {
                    f.RelativePath,
                    Root = db.LibraryFolders.Where(l => l.Id == f.LibraryFolderId).Select(l => l.Path).FirstOrDefault(),
                }).FirstOrDefault(),
                Fetch = db.Libraries.Where(l => l.Id == t.LibraryId).Select(l => l.FetchLyrics).FirstOrDefault(),
            })
            .FirstOrDefaultAsync(ct);
        if (row is null) return null;
        var artist = row.Artist ?? row.Album?.Artist;
        if (artist is MusicNaming.UnknownArtist or MusicNaming.VariousArtists) artist = null;
        return new Song(row.Id, row.Title, artist, row.Album?.Title, row.Album?.AlbumType == AlbumType.Single, row.RuntimeTicks,
            row.File?.Root is { } root ? Path.Combine(root, row.File.RelativePath) : null, row.Fetch);
    }

    private async Task<TrackLyrics?> StoredAsync(Guid trackId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Lyrics.AsNoTracking().FirstOrDefaultAsync(l => l.ItemId == trackId, ct);
    }

    private static SongLyrics FromStored(TrackLyrics row) => row.State switch
    {
        LyricsState.Found when LrcParser.Parse(row.Synced) is { Count: > 0 } lines =>
            new SongLyrics(LyricsSource.Lrclib, lines, row.Plain ?? LrcParser.ToPlain(lines), false, false, row.Chosen),
        LyricsState.Found when row.Plain is not null => new SongLyrics(LyricsSource.Lrclib, null, row.Plain, false, false, row.Chosen),
        LyricsState.Instrumental => SongLyrics.None with { Source = LyricsSource.Lrclib, Instrumental = true, Chosen = row.Chosen },
        _ => SongLyrics.None with { Chosen = row.Chosen },
    };

    // ---- Next to the song, and in it ------------------------------------------------------------------------------------

    /// <summary>A <c>.lrc</c> next to the song, else the file's tags; bounded, since a dead NAS mount can hang.</summary>
    private static async Task<SongLyrics?> LocalAsync(string path, string title, CancellationToken ct)
    {
        try
        {
            return await Task.Run(() => ReadLocal(path, title), ct).WaitAsync(LocalTimeout, ct);
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    private static SongLyrics? ReadLocal(string path, string title)
    {
        if (ReadLrcFile(path) is { } lrc)
            return new SongLyrics(LyricsSource.LrcFile, lrc.Synced, lrc.Plain, false, false, false);
        // A tagger that put the song's title in its lyrics (seen on the dev share) gave none.
        return TagReader.ReadLyrics(path) is { } tags && (tags.Synced is not null || MusicNaming.Key(tags.Plain) != MusicNaming.Key(title))
            ? new SongLyrics(LyricsSource.Tags, tags.Synced, tags.Plain, false, false, false)
            : null;
    }

    /// <summary>The song's <c>.lrc</c> (<c>Song.mp3</c> → <c>Song.lrc</c>), read-only; plain text when it has no times.</summary>
    public static FileLyrics? ReadLrcFile(string audioPath)
    {
        foreach (var extension in new[] { ".lrc", ".LRC", ".Lrc" })
        {
            var lrc = Path.ChangeExtension(audioPath, extension);
            byte[] bytes;
            try
            {
                if (!File.Exists(lrc)) continue;
                using var stream = new FileStream(lrc, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (stream.Length > 1024 * 1024) return null;
                using var memory = new MemoryStream();
                stream.CopyTo(memory);
                bytes = memory.ToArray();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            var text = Decode(bytes).Replace("\r\n", "\n").Trim();
            if (text.Length == 0) return null;
            var lines = LrcParser.Parse(text);
            if (lines.Count > 0) return new FileLyrics(lines, LrcParser.ToPlain(lines));
            return new FileLyrics(null, text);
        }
        return null;
    }

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>UTF-8 (with or without a BOM), else Latin-1: older LRC files are often Windows-1252.</summary>
    private static string Decode(byte[] bytes)
    {
        var start = bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? 3 : 0;
        try
        {
            return StrictUtf8.GetString(bytes, start, bytes.Length - start);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(bytes);
        }
    }

    // ---- LRCLIB ---------------------------------------------------------------------------------------------------------

    /// <summary>One lookup per song at a time, on the service's own token (a closed page doesn't cancel it).</summary>
    private Task LookupOnceAsync(Song song)
    {
        var lookup = _inFlight.GetOrAdd(song.Id, _ => new Lazy<Task>(async () =>
        {
            try
            {
                await Task.Yield();
                await LookupAsync(song, _stopping.Token);
            }
            finally
            {
                _inFlight.TryRemove(song.Id, out Lazy<Task>? _);
            }
        }));
        return lookup.Value;
    }

    private async Task LookupAsync(Song song, CancellationToken ct)
    {
        LrclibRecord? record;
        try
        {
            record = await FindAsync(song, ct);
            Interlocked.Exchange(ref _failures, 0);
        }
        catch (MusicInfoUnavailableException ex)
        {
            if (Interlocked.Increment(ref _failures) >= MusicInfoService.FailuresBeforeStopping)
            {
                _pausedUntil = time.GetUtcNow().UtcDateTime + MusicInfoService.RetryAfter;
                Interlocked.Exchange(ref _failures, 0);
                logger.LogWarning("LRCLIB failed {Count} times in a row ({Error}); no lyrics are looked up until {Until:HH:mm} UTC",
                    MusicInfoService.FailuresBeforeStopping, ex.Message, _pausedUntil);
            }
            throw;
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var row = await db.Lyrics.FindAsync([song.Id], ct);
        if (row is { Chosen: true }) return;
        var found = record is null ? new TrackLyrics { ItemId = song.Id, State = LyricsState.NotFound } : ToRow(song.Id, record);
        if (await SaveAsync(db, row, found, ct)) await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// LRCLIB's match for the song: its own lookup by title, artist, album (not a single's: that's the title again) and
    /// length, else its search by title and artist, a result as long as ours (±2 s) and titled like ours, synced first.
    /// </summary>
    private async Task<LrclibRecord?> FindAsync(Song song, CancellationToken ct)
    {
        if (song.Artist is null) return null;
        var seconds = song.RuntimeTicks is > 0 and var t ? (double?)TimeSpan.FromTicks(t).TotalSeconds : null;
        var direct = await clients.LrclibGetAsync(song.Title, song.Artist, song.Single ? null : song.Album,
            seconds is { } s ? (int)Math.Round(s) : null, ct);
        if (direct is not null && HasSomething(direct)) return direct;

        var titleKeys = ArtistMatcher.TitleForms(song.Title).Select(MusicNaming.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var title in ArtistMatcher.TitleForms(song.Title).Reverse())
        {
            var results = await clients.LrclibSearchAsync(title, song.Artist, ct);
            var best = results
                .Where(HasSomething)
                .Where(r => seconds is null || Math.Abs(r.DurationSeconds - seconds.Value) <= DurationSlackSeconds)
                .Where(r => ArtistMatcher.TitleForms(r.Title).Select(MusicNaming.Key).Any(titleKeys.Contains))
                .OrderByDescending(r => r.Synced is not null)
                .ThenByDescending(r => r.Plain is not null)
                .ThenBy(r => seconds is null ? 0 : Math.Abs(r.DurationSeconds - seconds.Value))
                .FirstOrDefault();
            if (best is not null) return best;
        }
        return null;
    }

    private static bool HasSomething(LrclibRecord r) => r.Instrumental || r.Synced is not null || r.Plain is not null;

    private static TrackLyrics ToRow(Guid trackId, LrclibRecord r) => new()
    {
        ItemId = trackId,
        State = r.Synced is null && r.Plain is null ? (r.Instrumental ? LyricsState.Instrumental : LyricsState.NotFound) : LyricsState.Found,
        LrclibId = r.Id,
        Synced = r.Synced,
        Plain = r.Plain,
    };

    public void Dispose()
    {
        _stopping.Cancel();
        _stopping.Dispose();
    }
}
