using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Music;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace StroopwafelCast.Core.Scanning;

/// <summary>
/// A music library's scan: walk the folders, read the tags of new and changed files (stored, so unchanged files are
/// never opened again), map every file to its artists, album and track (<see cref="MusicResolver"/>), and write the
/// difference. Tracks are their files: a retagged file keeps its track (and its plays, favourite and playlists), and so
/// does a moved or renamed one. Media folders are only ever read.
/// </summary>
public sealed partial class LibraryScanner
{
    private static readonly JsonSerializerOptions TagsJsonOptions = new() { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault };

    /// <summary>Tag reads at once: over SMB a few in flight hide the round trips.</summary>
    private const int TagReadConcurrency = 4;

    /// <summary>Tracks written per transaction, so a big library doesn't hold the database for long.</summary>
    private const int MusicSaveBatch = 500;

    private sealed record KnownFile(Guid Id, Guid ItemId, Guid FolderId, string RelativePath, long Size, DateTime ModifiedAt, string? TagsJson, int TagsVersion, int MissingScans);

    private async Task<ScanStatus> ScanMusicAsync(Library library, ScanProgress.State state, ScanStats stats, CancellationToken ct)
    {
        var status = ScanStatus.Ok;
        var trees = new Dictionary<Guid, FsDir>();
        foreach (var folder in library.Folders)
        {
            ct.ThrowIfCancellationRequested();
            state.Phase(ScanPhase.Walking);
            var (isOnline, reason) = await Task.Run(() => FolderCheck.Check(folder.Path), ct);
            if (!isOnline)
            {
                await SetFolderStateAsync(library.Id, folder.Id, offline: true,
                    [new ResolvedIssue(ScanIssueKind.Offline, "", $"{folder.Path}: {reason} Nothing was changed for this folder.")], ct);
                status = ScanStatus.Partial;
                continue;
            }
            var tree = await Task.Run(() => LibraryWalker.Walk(folder.Path, ct, state.Walking), ct);
            if (tree.Unreadable)
            {
                await SetFolderStateAsync(library.Id, folder.Id, offline: true,
                    [new ResolvedIssue(ScanIssueKind.Unreadable, "", $"{folder.Path} could not be listed. Nothing was changed for this folder.")], ct);
                status = ScanStatus.Partial;
                continue;
            }
            await SetFolderStateAsync(library.Id, folder.Id, offline: false, [], ct);
            trees[folder.Id] = tree;
        }
        if (trees.Count == 0 && library.Folders.Count > 0) status = ScanStatus.Offline;

        List<KnownFile> known;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            known = await db.MediaFiles.AsNoTracking()
                .Where(f => f.Item.LibraryId == library.Id && f.Item.Kind == ItemKind.Track)
                .Select(f => new KnownFile(f.Id, f.ItemId, f.LibraryFolderId, f.RelativePath, f.Size, f.ModifiedAt, f.TagsJson, f.TagsVersion, f.MissingScans))
                .ToListAsync(ct);
        }
        var knownByPath = known.ToDictionary(k => (k.FolderId, k.RelativePath));

        // What's there, and what has to be read: new files, changed ones, ones read by an older reader.
        var present = trees.SelectMany(t => t.Value.AllFiles().Where(f => f.IsAudio).Select(f => (FolderId: t.Key, File: f))).ToList();
        var toRead = present.Where(p => !knownByPath.TryGetValue((p.FolderId, p.File.RelativePath), out var k)
                                        || k.Size != p.File.Size || k.ModifiedAt != p.File.ModifiedUtc || k.TagsVersion < TagReader.Version || k.TagsJson is null)
            .ToList();
        var roots = library.Folders.ToDictionary(f => f.Id, f => f.Path);
        var read = new ConcurrentDictionary<(Guid, string), AudioTags>();
        state.Phase(ScanPhase.Probing, toRead.Count);
        await Parallel.ForEachAsync(toRead, new ParallelOptions { MaxDegreeOfParallelism = TagReadConcurrency, CancellationToken = ct }, (p, _) =>
        {
            read[(p.FolderId, p.File.RelativePath)] = TagReader.Read(Path.Combine(roots[p.FolderId], p.File.RelativePath));
            state.Probed(p.File.RelativePath);
            Interlocked.Increment(ref stats.Probed);
            return ValueTask.CompletedTask;
        });

        // Gone: known files of a walked folder that weren't found (not below a folder that couldn't be listed).
        var seen = present.Select(p => (p.FolderId, p.File.RelativePath)).ToHashSet();
        var unreadable = trees.ToDictionary(t => t.Key, t => t.Value.AllDirs().Where(d => d.Unreadable).Select(d => d.RelativePath + "/").ToList());
        bool Hidden(KnownFile k) => unreadable[k.FolderId].Any(u => k.RelativePath.StartsWith(u, StringComparison.Ordinal));
        var gone = known.Where(k => trees.ContainsKey(k.FolderId) && !seen.Contains((k.FolderId, k.RelativePath)) && !Hidden(k)).ToList();

        // A gone file and a new one of the same size, length and title are one track that moved (renamed, sorted into a folder).
        var moves = new Dictionary<(Guid, string), KnownFile>();
        var goneBySize = gone.GroupBy(g => g.Size).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var p in present.Where(p => !knownByPath.ContainsKey((p.FolderId, p.File.RelativePath))))
        {
            if (!goneBySize.TryGetValue(p.File.Size, out var candidates) || !read.TryGetValue((p.FolderId, p.File.RelativePath), out var tags)) continue;
            var match = candidates.FirstOrDefault(c => !moves.ContainsValue(c) && ParseTags(c.TagsJson) is { } old
                                                       && Math.Abs(old.DurationMs - tags.DurationMs) <= 1000
                                                       && MusicNaming.Key(old.Title ?? "") == MusicNaming.Key(tags.Title ?? ""));
            if (match is not null) moves[(p.FolderId, p.File.RelativePath)] = match;
        }
        var moved = moves.Values.ToHashSet();
        var missing = gone.Where(g => !moved.Contains(g)).ToList();

        // Everything the plan is made of: what's there, plus what can't be seen now (an offline folder, an unreadable one,
        // a file missing for the first time), so albums don't fall apart while a disk is away.
        var inputs = new List<MusicFileInput>(present.Count);
        foreach (var p in present)
        {
            var key = (p.FolderId, p.File.RelativePath);
            var tags = read.TryGetValue(key, out var fresh) ? fresh : ParseTags(knownByPath[key].TagsJson) ?? new AudioTags { Unreadable = true };
            inputs.Add(new MusicFileInput(p.FolderId, p.File.RelativePath, p.File.Size, p.File.ModifiedUtc, tags));
        }
        foreach (var k in known)
        {
            var keep = !trees.ContainsKey(k.FolderId) || Hidden(k) || (missing.Contains(k) && k.MissingScans + 1 < MissingScansBeforeRemoval);
            if (keep) inputs.Add(new MusicFileInput(k.FolderId, k.RelativePath, k.Size, k.ModifiedAt, ParseTags(k.TagsJson) ?? new AudioTags { Unreadable = true }));
        }

        // Names MusicBrainz says are one artist (found by the online lookups) are merged.
        Dictionary<string, string> redirects;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
            redirects = (await Music.Online.MusicInfoService.RedirectsAsync(db, [library.Id], ct))[library.Id];
        var plan = await Task.Run(() => MusicResolver.Resolve(inputs, redirects), ct);
        state.Phase(ScanPhase.Saving, 1);
        await ApplyMusicPlanAsync(library, plan, trees, seen, read, moves, missing, stats, ct);
        await SyncFolderPlaylistsAsync(library, trees, ct);
        state.FolderSaved("", stats.NewFiles, stats.ChangedFiles);
        state.Missing(stats.MissingFiles);

        // Conversions of songs that are gone or changed.
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            var live = (await db.MediaFiles.AsNoTracking().Where(f => f.Item.Kind == ItemKind.Track).Select(f => new { f.Id, f.Size, f.ModifiedAt }).ToListAsync(ct))
                .Select(f => AudioConversions.Stem(f.Id, f.Size, f.ModifiedAt)).ToHashSet(StringComparer.Ordinal);
            conversions.Sweep(live);
        }
        return status;
    }

    private static AudioTags? ParseTags(string? json)
    {
        if (json is null) return null;
        try
        {
            return JsonSerializer.Deserialize<AudioTags>(json, TagsJsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task ApplyMusicPlanAsync(Library library, MusicPlan plan, Dictionary<Guid, FsDir> trees, HashSet<(Guid, string)> present,
        ConcurrentDictionary<(Guid, string), AudioTags> read, Dictionary<(Guid, string), KnownFile> moves, List<KnownFile> missing,
        ScanStats stats, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var items = await db.Items.Where(i => i.LibraryId == library.Id && (i.Kind == ItemKind.Artist || i.Kind == ItemKind.Album || i.Kind == ItemKind.Track))
            .ToListAsync(ct);
        var files = await db.MediaFiles.Where(f => f.Item.LibraryId == library.Id && f.Item.Kind == ItemKind.Track).ToListAsync(ct);
        var links = await db.TrackArtists.Where(l => db.Items.Any(i => i.Id == l.TrackId && i.LibraryId == library.Id)).ToListAsync(ct);
        var art = await db.Artwork.Where(a => a.ItemId != null && db.Items.Any(i => i.Id == a.ItemId && i.LibraryId == library.Id
                                                                                  && (i.Kind == ItemKind.Artist || i.Kind == ItemKind.Album)))
            .ToListAsync(ct);
        var itemById = items.ToDictionary(i => i.Id);
        var fileById = files.ToDictionary(f => f.Id);
        var fileByPath = files.ToDictionary(f => (f.LibraryFolderId, f.RelativePath));
        var now = DateTime.UtcNow;

        // Moves: the old row takes the new path, so the track stays the same item.
        foreach (var (to, from) in moves)
        {
            var file = fileById[from.Id];
            fileByPath.Remove((file.LibraryFolderId, file.RelativePath));
            (file.LibraryFolderId, file.RelativePath) = to;
            fileByPath[to] = file;
        }

        // Missing: counted, and removed with their track after MissingScansBeforeRemoval scans of a folder that's there.
        foreach (var k in missing)
        {
            var file = fileById[k.Id];
            file.MissingSince ??= now;
            file.MissingScans++;
            if (file.MissingScans >= MissingScansBeforeRemoval)
            {
                db.MediaFiles.Remove(file);
                fileByPath.Remove((file.LibraryFolderId, file.RelativePath));
                stats.RemovedFiles++;
            }
            else
            {
                stats.MissingFiles++;
            }
        }

        // What each track belonged to before (for renamed artists and albums).
        MediaItem? TrackOf(PlannedTrack t) =>
            fileByPath.TryGetValue((t.File.FolderId, t.File.RelativePath), out var f) && itemById.TryGetValue(f.ItemId, out var item) ? item : null;
        var primaryBefore = links.Where(l => l.Order == 0).ToDictionary(l => l.TrackId, l => l.ArtistId);
        string ArtistKeyOf(MediaItem artist) => MusicNaming.Key(artist.Title);
        var albumKeyBefore = items.Where(i => i.Kind == ItemKind.Album)
            .ToDictionary(i => i.Id, i => (i.ParentId is { } p && itemById.TryGetValue(p, out var a) ? ArtistKeyOf(a) : "") + "\u001f" + MusicNaming.Key(i.Title));

        // Artists: by name, else (renamed in the tags) the one artist all its tracks named first before, if that name is gone.
        var artistsByKey = items.Where(i => i.Kind == ItemKind.Artist).GroupBy(ArtistKeyOf).ToDictionary(g => g.Key, g => g.First());
        var albumsByKey = items.Where(i => i.Kind == ItemKind.Album).GroupBy(i => albumKeyBefore[i.Id]).ToDictionary(g => g.Key, g => g.First());
        var plannedArtistKeys = plan.Artists.Select(a => a.Key).ToHashSet(StringComparer.Ordinal);
        var plannedAlbumKeys = plan.Albums.Select(a => a.Key).ToHashSet(StringComparer.Ordinal);
        var tracksByPrimary = plan.Tracks.GroupBy(t => t.ArtistKeys[0]).ToDictionary(g => g.Key, g => g.ToList());
        var claimed = new HashSet<Guid>();
        var artistByKey = new Dictionary<string, MediaItem>(StringComparer.Ordinal);
        foreach (var a in plan.Artists)
        {
            if (!artistsByKey.TryGetValue(a.Key, out var item))
            {
                var before = tracksByPrimary.GetValueOrDefault(a.Key)?.Select(t => TrackOf(t) is { } tr && primaryBefore.TryGetValue(tr.Id, out var id) ? id : (Guid?)null)
                    .Distinct().ToList() ?? [];
                if (before is [{ } only] && itemById.TryGetValue(only, out var old) && !plannedArtistKeys.Contains(ArtistKeyOf(old)) && claimed.Add(only))
                {
                    item = old;
                }
                else
                {
                    item = new MediaItem { Kind = ItemKind.Artist, LibraryId = library.Id, Title = a.Name, SortTitle = a.SortName, SearchTitle = "", DateAdded = now };
                    db.Items.Add(item);
                    itemById[item.Id] = item;
                }
            }
            if (item.Title != a.Name) item.Title = a.Name;
            if (item.SortTitle != a.SortName) item.SortTitle = a.SortName;
            artistByKey[a.Key] = item;
        }

        // Albums: by album artist + title, else (renamed) the one album all its tracks were on, if that one is gone.
        var albumByKey = new Dictionary<string, MediaItem>(StringComparer.Ordinal);
        foreach (var a in plan.Albums)
        {
            if (!albumsByKey.TryGetValue(a.Key, out var item))
            {
                var before = a.Tracks.Select(t => TrackOf(t)?.ParentId).Distinct().ToList();
                if (before is [{ } only] && itemById.TryGetValue(only, out var old) && old.Kind == ItemKind.Album
                    && !plannedAlbumKeys.Contains(albumKeyBefore[old.Id]) && claimed.Add(only))
                {
                    item = old;
                }
                else
                {
                    item = new MediaItem { Kind = ItemKind.Album, LibraryId = library.Id, Title = a.Title, SortTitle = "", SearchTitle = "", DateAdded = now };
                    db.Items.Add(item);
                    itemById[item.Id] = item;
                }
            }
            var artistId = artistByKey[a.ArtistKey].Id;
            var sortTitle = MusicNaming.SortName(a.Title);
            if (item.Title != a.Title) item.Title = a.Title;
            if (item.SortTitle != sortTitle) item.SortTitle = sortTitle;
            if (item.ParentId != artistId) item.ParentId = artistId;
            if (item.Year != a.Year) item.Year = a.Year;
            if (item.AlbumType != a.Type) item.AlbumType = a.Type;
            if (!item.Genres.SequenceEqual(a.Genres)) item.Genres = a.Genres;
            var runtime = a.Tracks.Sum(t => t.File.Tags.DurationMs) * TimeSpan.TicksPerMillisecond;
            if (item.RuntimeTicks != runtime) item.RuntimeTicks = runtime;
            albumByKey[a.Key] = item;
        }
        await db.SaveChangesAsync(ct);

        // Tracks, their files and artists.
        var linksByTrack = links.GroupBy(l => l.TrackId).ToDictionary(g => g.Key, g => g.ToList());
        var trackByFile = new Dictionary<(Guid, string), MediaItem>();
        var pending = 0;
        foreach (var t in plan.Tracks)
        {
            var key = (t.File.FolderId, t.File.RelativePath);
            var album = albumByKey[t.AlbumKey];
            if (!fileByPath.TryGetValue(key, out var file) || !itemById.TryGetValue(file.ItemId, out var item))
            {
                item = new MediaItem
                {
                    Kind = ItemKind.Track, LibraryId = library.Id, Title = t.Title, SortTitle = "", SearchTitle = "",
                    DateAdded = t.File.ModifiedUtc > now ? now : t.File.ModifiedUtc,
                };
                db.Items.Add(item);
                itemById[item.Id] = item;
                file = new MediaFile
                {
                    ItemId = item.Id, LibraryFolderId = t.File.FolderId, RelativePath = t.File.RelativePath,
                    Container = Probing.PlayabilityRules.ContainerOf(t.File.RelativePath),
                };
                db.MediaFiles.Add(file);
                fileByPath[key] = file;
                stats.NewFiles++;
            }
            else if (file.Size != t.File.Size || file.ModifiedAt != t.File.ModifiedUtc)
            {
                stats.ChangedFiles++;
            }
            trackByFile[key] = item;

            var sortTitle = MusicNaming.SortName(t.Title);
            var runtime = t.File.Tags.DurationMs > 0 ? t.File.Tags.DurationMs * TimeSpan.TicksPerMillisecond : (long?)null;
            if (item.Title != t.Title) item.Title = t.Title;
            if (item.SortTitle != sortTitle) item.SortTitle = sortTitle;
            if (item.ParentId != album.Id) item.ParentId = album.Id;
            if (item.Year != t.Year) item.Year = t.Year;
            if (item.TrackNumber != t.TrackNumber) item.TrackNumber = t.TrackNumber;
            if (item.DiscNumber != t.DiscNumber) item.DiscNumber = t.DiscNumber;
            if (item.RuntimeTicks != runtime) item.RuntimeTicks = runtime;
            if (item.ResolvedBy != t.ResolvedBy) item.ResolvedBy = t.ResolvedBy;
            if (!item.Genres.SequenceEqual(t.Genres)) item.Genres = t.Genres;

            if (present.Contains(key))
            {
                file.Size = t.File.Size;
                file.ModifiedAt = t.File.ModifiedUtc;
                file.MissingSince = null;
                file.MissingScans = 0;
            }
            if (read.TryGetValue(key, out var tags))
            {
                file.TagsJson = JsonSerializer.Serialize(tags, TagsJsonOptions);
                file.TagsVersion = TagReader.Version;
                file.Container = Probing.PlayabilityRules.ContainerOf(t.File.RelativePath);
                file.DurationTicks = tags.DurationMs > 0 ? tags.DurationMs * TimeSpan.TicksPerMillisecond : null;
                file.Bitrate = tags.Bitrate;
                file.DefaultAudioCodec = tags.Codec;
                file.AudioCodecs = tags.Codec is { } codec ? [codec] : [];
                file.AudioChannels = tags.Channels;
                file.Playability = tags.Unreadable ? Playability.Unknown : Playability.DirectPlay;
                file.ProbeError = tags.Unreadable ? "Its tags could not be read." : null;
                file.LastProbedAt = now;
            }

            // Its artists, in order.
            var wanted = t.ArtistKeys.Select((k, i) => (Id: artistByKey[k].Id, Order: i)).DistinctBy(x => x.Id).ToList();
            var have = linksByTrack.GetValueOrDefault(item.Id) ?? [];
            foreach (var link in have.Where(l => !wanted.Any(w => w.Id == l.ArtistId)).ToList())
                db.TrackArtists.Remove(link);
            foreach (var (id, order) in wanted)
            {
                var link = have.FirstOrDefault(l => l.ArtistId == id);
                if (link is null) db.TrackArtists.Add(new TrackArtist { TrackId = item.Id, ArtistId = id, Order = order });
                else if (link.Order != order) link.Order = order;
            }

            if (++pending >= MusicSaveBatch)
            {
                await db.SaveChangesAsync(ct);
                pending = 0;
            }
        }

        // Albums are as new as their newest track.
        foreach (var a in plan.Albums)
        {
            var album = albumByKey[a.Key];
            var newest = a.Tracks.Select(t => trackByFile[(t.File.FolderId, t.File.RelativePath)].DateAdded).Max();
            if (album.DateAdded != newest) album.DateAdded = newest;
        }
        foreach (var a in plan.Artists)
        {
            var artist = artistByKey[a.Key];
            var newest = tracksByPrimary.GetValueOrDefault(a.Key)?.Select(t => trackByFile[(t.File.FolderId, t.File.RelativePath)].DateAdded).DefaultIfEmpty(artist.DateAdded).Max()
                         ?? artist.DateAdded;
            if (artist.DateAdded != newest) artist.DateAdded = newest;
        }

        // Pictures: an album's cover (the first track's embedded picture, then its own folders' images), an artist's
        // (images in their folder).
        var artByItem = art.GroupBy(a => a.ItemId!.Value).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var a in plan.Albums)
        {
            var album = albumByKey[a.Key];
            if (!a.Tracks.Any(t => trees.ContainsKey(t.File.FolderId))) continue; // all of it is on a disk that's away: leave it
            var wanted = new List<Artwork>();
            if (a.Tracks.FirstOrDefault(t => t.File.Tags.HasPicture) is { } covered)
            {
                wanted.Add(new Artwork
                {
                    Kind = ArtKind.Primary, Source = ArtworkSource.Embedded, LibraryFolderId = covered.File.FolderId, RelativePath = covered.File.RelativePath,
                    Size = covered.File.Size, ModifiedAt = covered.File.ModifiedUtc,
                    Hash = MusicArtHash(covered.File.FolderId, covered.File.RelativePath, covered.File.Size, covered.File.ModifiedUtc),
                });
            }
            foreach (var (folderId, dir) in a.OwnFolders)
            {
                if (!trees.TryGetValue(folderId, out var tree) || FindDir(tree, dir) is not { } fsDir) continue;
                foreach (var image in fsDir.Files.Where(f => f.IsImage && MusicArt.CoverRank(f.BaseName) is not null).OrderBy(f => MusicArt.CoverRank(f.BaseName)))
                    wanted.Add(LocalArt(folderId, image));
            }
            SyncMusicArt(db, album, wanted, artByItem.GetValueOrDefault(album.Id) ?? []);
        }
        foreach (var a in plan.Artists)
        {
            var artist = artistByKey[a.Key];
            if (a.Folders.Count > 0 && !a.Folders.Any(f => trees.ContainsKey(f.FolderId))) continue;
            var wanted = new List<Artwork>();
            foreach (var (folderId, dir) in a.Folders)
            {
                if (!trees.TryGetValue(folderId, out var tree) || FindDir(tree, dir) is not { } fsDir) continue;
                foreach (var image in fsDir.Files.Where(f => f.IsImage && MusicArt.ArtistRank(f.BaseName) is not null).OrderBy(f => MusicArt.ArtistRank(f.BaseName)))
                    wanted.Add(LocalArt(folderId, image));
            }
            SyncMusicArt(db, artist, wanted, artByItem.GetValueOrDefault(artist.Id) ?? []);
        }

        // Issues: files whose tags couldn't be read (still listed, under their file name).
        var walked = trees.Keys.ToList();
        await db.ScanIssues.Where(i => i.LibraryId == library.Id && walked.Contains(i.LibraryFolderId) && i.TopLevelPath != "").ExecuteDeleteAsync(ct);
        foreach (var t in plan.Tracks.Where(t => t.File.Tags.Unreadable && trees.ContainsKey(t.File.FolderId)))
        {
            var path = t.File.RelativePath;
            db.ScanIssues.Add(new ScanIssue
            {
                LibraryId = library.Id, LibraryFolderId = t.File.FolderId, TopLevelPath = path.Contains('/') ? path[..path.IndexOf('/')] : path,
                RelativePath = path, Kind = ScanIssueKind.Unreadable, Message = "Its tags could not be read: it's listed under its file name.",
                ItemId = trackByFile[(t.File.FolderId, path)].Id,
            });
        }
        await db.SaveChangesAsync(ct);

        // What nothing holds any more: tracks without a file, albums without tracks, artists nobody names.
        await db.Items.Where(i => i.LibraryId == library.Id && i.Kind == ItemKind.Track && !db.MediaFiles.Any(f => f.ItemId == i.Id)).ExecuteDeleteAsync(ct);
        await db.Items.Where(i => i.LibraryId == library.Id && i.Kind == ItemKind.Album && !db.Items.Any(c => c.ParentId == i.Id)).ExecuteDeleteAsync(ct);
        await db.Items.Where(i => i.LibraryId == library.Id && i.Kind == ItemKind.Artist && !db.Items.Any(c => c.ParentId == i.Id)
                                  && !db.TrackArtists.Any(l => l.ArtistId == i.Id)).ExecuteDeleteAsync(ct);
    }

    /// <summary>
    /// The .m3u/.m3u8 files of the folders that were walked, as read-only playlists everyone sees: made, renamed and
    /// refilled from the file on every scan, gone with the file. Songs a file names that aren't here are left out and
    /// listed under Needs attention. A file that can't be read keeps its playlist as it was.
    /// </summary>
    private async Task SyncFolderPlaylistsAsync(Library library, Dictionary<Guid, FsDir> trees, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var now = DateTime.UtcNow;
        foreach (var (folderId, tree) in trees)
        {
            var root = library.Folders.First(f => f.Id == folderId).Path;
            var songs = await db.MediaFiles.AsNoTracking().Where(f => f.LibraryFolderId == folderId && f.Item.Kind == ItemKind.Track)
                .Select(f => new { f.RelativePath, f.ItemId }).ToListAsync(ct);
            var byPath = songs.GroupBy(f => f.RelativePath.ToLowerInvariant()).ToDictionary(g => g.Key, g => g.First());
            var known = byPath.ToDictionary(kv => kv.Key, kv => kv.Value.RelativePath);
            var existing = await db.Playlists.Where(p => p.LibraryFolderId == folderId).ToListAsync(ct);
            var unreadableDirs = tree.AllDirs().Where(d => d.Unreadable).Select(d => d.RelativePath + "/").ToList();
            var files = tree.AllFiles().Where(f => FolderPlaylists.IsPlaylist(f.Name)).ToList();
            foreach (var file in files)
            {
                List<string> entries;
                try
                {
                    entries = await Task.Run(() => FolderPlaylists.Read(Path.Combine(root, file.RelativePath)), ct);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    logger.LogWarning("Could not read the playlist {Path}: {Message}", file.RelativePath, ex.Message);
                    continue;
                }
                var resolved = entries.Select(e => FolderPlaylists.Resolve(file.RelativePath, e, known)).ToList();
                var ids = resolved.OfType<string>().Select(p => byPath[p.ToLowerInvariant()].ItemId).ToList();
                var playlist = existing.FirstOrDefault(p => p.RelativePath == file.RelativePath);
                if (playlist is null)
                {
                    playlist = new Playlist { Name = file.BaseName, LibraryFolderId = folderId, RelativePath = file.RelativePath, CreatedAt = now };
                    db.Playlists.Add(playlist);
                }
                else
                {
                    await db.PlaylistEntries.Where(e => e.PlaylistId == playlist.Id).ExecuteDeleteAsync(ct);
                }
                playlist.Name = file.BaseName;
                playlist.UpdatedAt = file.ModifiedUtc;
                db.PlaylistEntries.AddRange(ids.Select((id, i) => new PlaylistEntry { PlaylistId = playlist.Id, TrackId = id, Position = i, AddedAt = now }));
                var missing = resolved.Count(r => r is null);
                if (missing > 0)
                {
                    var path = file.RelativePath;
                    db.ScanIssues.Add(new ScanIssue
                    {
                        LibraryId = library.Id, LibraryFolderId = folderId, TopLevelPath = path.Contains('/') ? path[..path.IndexOf('/')] : path,
                        RelativePath = path, Kind = ScanIssueKind.PlaylistIncomplete,
                        Message = $"{missing} of {entries.Count} songs in this playlist aren't in the library: they're left out.",
                    });
                }
            }
            var present = files.Select(f => f.RelativePath).ToHashSet(StringComparer.Ordinal);
            db.Playlists.RemoveRange(existing.Where(p => !present.Contains(p.RelativePath!)
                                                         && !unreadableDirs.Any(u => p.RelativePath!.StartsWith(u, StringComparison.Ordinal))));
        }
        await db.SaveChangesAsync(ct);
    }

    private static Artwork LocalArt(Guid folderId, FsFile image) => new()
    {
        Kind = ArtKind.Primary, Source = ArtworkSource.Local, LibraryFolderId = folderId, RelativePath = image.RelativePath,
        Size = image.Size, ModifiedAt = image.ModifiedUtc, Hash = ArtHash(folderId, image),
    };

    /// <summary>Makes an item's music art rows the wanted ones (in order) and points its Primary at the first.</summary>
    private static void SyncMusicArt(StroopwafelCast.Core.Data.StroopwafelCastDbContext db, MediaItem item, List<Artwork> wanted, List<Artwork> existing)
    {
        var kept = new List<Artwork>();
        for (var i = 0; i < wanted.Count; i++)
        {
            var w = wanted[i];
            var row = existing.FirstOrDefault(e => e.Source == w.Source && e.LibraryFolderId == w.LibraryFolderId && e.RelativePath == w.RelativePath && !kept.Contains(e));
            if (row is null)
            {
                row = w;
                row.ItemId = item.Id;
                db.Artwork.Add(row);
            }
            if (row.Hash != w.Hash) (row.Width, row.Height) = (null, null);
            row.Hash = w.Hash;
            row.Size = w.Size;
            row.ModifiedAt = w.ModifiedAt;
            row.SortOrder = i;
            kept.Add(row);
        }
        db.Artwork.RemoveRange(existing.Where(e => e.Source is ArtworkSource.Local or ArtworkSource.Embedded).Except(kept));
        // Its own picture first; else the one from the internet (an artist's photo, a cover from the Cover Art Archive).
        var primary = kept.FirstOrDefault() ?? existing.FirstOrDefault(e => e.Source == ArtworkSource.Remote && e.Kind == ArtKind.Primary);
        if (item.PrimaryImageId != primary?.Id) item.PrimaryImageId = primary?.Id;
        if (item.PrimaryImageHash != primary?.Hash) item.PrimaryImageHash = primary?.Hash;
    }

    private static FsDir? FindDir(FsDir tree, string relativePath)
    {
        if (relativePath.Length == 0) return tree;
        var dir = tree;
        foreach (var part in relativePath.Split('/'))
        {
            dir = dir.Dirs.FirstOrDefault(d => d.Name == part);
            if (dir is null) return null;
        }
        return dir;
    }

    /// <summary>8 hex characters of an embedded picture's file, size and mtime: a retagged file is a new URL.</summary>
    public static string MusicArtHash(Guid folderId, string relativePath, long size, DateTime modified)
    {
        var key = $"embedded|{folderId:N}|{relativePath}|{size}|{modified.Ticks}";
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)).AsSpan(0, 4));
    }
}
