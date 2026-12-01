using StroopwafelCast.Core.Scanning;

namespace StroopwafelCast.Core.Music;

/// <summary>One audio file of a music library and its tags, for <see cref="MusicResolver"/>.</summary>
public sealed record MusicFileInput(Guid FolderId, string RelativePath, long Size, DateTime ModifiedUtc, AudioTags Tags)
{
    public string Directory => RelativePath.Contains('/') ? RelativePath[..RelativePath.LastIndexOf('/')] : "";
    public string BaseName => Path.GetFileNameWithoutExtension(RelativePath);
}

public sealed record PlannedTrack(
    MusicFileInput File,
    string Title,
    /// <summary>Artist keys, the primary first.</summary>
    List<string> ArtistKeys,
    string AlbumKey,
    int? TrackNumber,
    int? DiscNumber,
    int? Year,
    List<string> Genres,
    /// <summary>What named it: "tags", "file name", "title" (an upload's "Artist - Title").</summary>
    string ResolvedBy);

public sealed record PlannedAlbum(
    string Key,
    string Title,
    string ArtistKey,
    AlbumType Type,
    int? Year,
    List<string> Genres,
    List<PlannedTrack> Tracks,
    /// <summary>Folders holding this album's tracks and nothing else: their images can be its cover.</summary>
    List<(Guid FolderId, string Directory)> OwnFolders);

public sealed record PlannedArtist(
    string Key,
    string Name,
    string SortName,
    /// <summary>Top-level folders that are this artist's: their images can be the artist's picture.</summary>
    List<(Guid FolderId, string Directory)> Folders);

public sealed record MusicPlan(List<PlannedArtist> Artists, List<PlannedAlbum> Albums, List<PlannedTrack> Tracks);

/// <summary>
/// Turns a music library's files and tags into artists, albums and tracks (pure). The rules (docs/music.md), highest
/// first:
/// <list type="bullet">
/// <item>Title: the tag, else the file name without its track number and "Artist - " prefix; video suffixes go.</item>
/// <item>Artists: the tag, else the file name's "Artist - " prefix, else the artist folder; a title tag "X - Y" whose X
/// is the file name's artist or the folder's means the artist tag is an uploader's channel. Lists are split where a part
/// is an artist this library knows (<see cref="MusicNaming.SplitArtists"/>).</item>
/// <item>Album: the tag. Without one, a song in its artist's folder (or at the root) is a single, its own album named
/// after it (Platenkast); one in a collection folder (Kerst) or deeper takes the folder's name.</item>
/// <item>Album artist: the tag (three names or more: Various Artists), else the one artist every track names, else
/// Various Artists. Albums are grouped by album artist + title across folders (discs).</item>
/// </list>
/// </summary>
public static class MusicResolver
{
    /// <summary>Genres that say nothing (YouTube's "Music").</summary>
    private static readonly HashSet<string> PlaceholderGenres = new(StringComparer.OrdinalIgnoreCase) { "Music", "Other", "Unknown", "Genre", "Misc", "None" };

    /// <param name="redirects">Names that are one artist (name key → the name to use: MusicBrainz's, from its aliases;
    /// <see cref="Online.ArtistMatcher.Redirects"/>), so "ELO" is "Electric Light Orchestra".</param>
    public static MusicPlan Resolve(IReadOnlyList<MusicFileInput> files, IReadOnlyDictionary<string, string>? redirects = null)
    {
        string Canon(string name) => redirects is not null && redirects.TryGetValue(MusicNaming.Key(name), out var canonical) ? canonical : name;
        // Names this library knows on their own: single names from tags, and album artists without a comma.
        var known = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in files)
        {
            foreach (var value in f.Tags.Artists)
                foreach (var name in value.Split(';').SelectMany(SplitFeat))
                    if (MusicNaming.IsSingleName(name)) known.Add(MusicNaming.Key(name));
            foreach (var value in f.Tags.AlbumArtists)
                if (!value.Contains(',') && !value.Contains(';')) known.Add(MusicNaming.Key(value));
        }

        var byDir = files.GroupBy(f => (f.FolderId, f.Directory)).ToDictionary(g => g.Key, g => g.ToList());
        var numbered = byDir.ToDictionary(kv => kv.Key, kv =>
        {
            var count = kv.Value.Count(f => MusicNaming.StartsWithNumber(f.BaseName));
            return count >= 2 && count * 3 >= kv.Value.Count * 2;
        });

        // Top-level folders: an artist's, or a collection (Kerst, Eurobeat).
        var artistFolders = new HashSet<(Guid, string)>();
        foreach (var top in files.Where(f => f.RelativePath.Contains('/')).GroupBy(f => (f.FolderId, Top: TopOf(f.RelativePath))))
        {
            var folderKey = MusicNaming.Key(top.Key.Top);
            var names = top.SelectMany(f => NamesOf(f, numbered[(f.FolderId, f.Directory)]));
            var direct = top.Where(f => f.Directory == top.Key.Top).ToList();
            var primaries = direct.Select(f => PrimaryNameOf(f, numbered[(f.FolderId, f.Directory)])).OfType<string>()
                .Select(MusicNaming.Key).Distinct().Count();
            if (names.Any(n => MusicNaming.Key(n) == folderKey) || primaries <= 1)
            {
                artistFolders.Add(top.Key);
                known.Add(folderKey);
            }
        }
        bool IsKnown(string name) => known.Contains(MusicNaming.Key(name));

        // Per file: title, artists, the album group it belongs to.
        var spellings = new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);
        var sortTags = new Dictionary<string, string>(StringComparer.Ordinal);
        void Spell(string name, double weight)
        {
            var key = MusicNaming.Key(name);
            if (!spellings.TryGetValue(key, out var counts)) spellings[key] = counts = new Dictionary<string, double>(StringComparer.Ordinal);
            counts[name] = counts.GetValueOrDefault(name) + weight;
        }

        // The album most of a folder's files are tagged with (leaving out singles tagged with their own title): a
        // track tagged as its own single inside another album's folder belongs to that album.
        var folderAlbum = byDir.ToDictionary(kv => kv.Key, kv =>
        {
            var albums = kv.Value.Where(f => f.Tags.Album is { } a && MusicNaming.Key(a) != MusicNaming.Key(f.Tags.Title ?? ""))
                .GroupBy(f => f.Tags.Album!, StringComparer.Ordinal).OrderByDescending(g => g.Count()).FirstOrDefault();
            return albums is not null && albums.Count() >= 2 && albums.Count() * 2 >= kv.Value.Count ? albums.Key : null;
        });

        var entries = new List<Entry>(files.Count);
        foreach (var f in files)
        {
            var tags = f.Tags;
            var parsed = MusicNaming.ParseFileName(f.BaseName, numbered[(f.FolderId, f.Directory)]);
            var depth = f.RelativePath.Count(c => c == '/');
            var top = depth > 0 ? TopOf(f.RelativePath) : null;
            var folderArtist = top is not null && artistFolders.Contains((f.FolderId, top)) ? top : null;

            var resolvedBy = "tags";
            var title = tags.Title;
            if (title is null)
            {
                title = parsed.Title;
                resolvedBy = "file name";
            }
            var artistValues = tags.Artists.ToList();
            var fromFolder = false;
            if (artistValues.Count == 0)
            {
                if (parsed.Artist is { } fileArtist) artistValues.Add(fileArtist);
                else if (folderArtist is not null)
                {
                    artistValues.Add(folderArtist);
                    fromFolder = true;
                }
            }

            // A title "X - Y": an upload's name. X names the song's artist: drop it from the title; X names the file's or
            // the folder's artist while the artist tag says someone else (the uploader's channel): X is the artist.
            if (tags.Title is not null && MusicNaming.SplitArtistTitle(title) is var (x, y))
            {
                var xKey = MusicNaming.Key(x);
                if (artistValues.Any(a => MusicNaming.Key(a) == xKey || MusicNaming.AllNames(a).Any(n => MusicNaming.Key(n) == xKey)))
                {
                    title = y;
                }
                else if ((parsed.Artist is { } fa && MusicNaming.Key(fa) == xKey)
                         || (folderArtist is not null && MusicNaming.AllNames(x).Prepend(x).Any(n => MusicNaming.Key(n) == MusicNaming.Key(folderArtist))))
                {
                    artistValues = [x];
                    title = y;
                    resolvedBy = "title";
                }
            }

            var artists = MusicNaming.SplitArtists(artistValues, IsKnown);
            if (MusicNaming.FeaturedInTitle(title) is { } featured)
                foreach (var guest in MusicNaming.SplitArtists([featured], IsKnown))
                    if (!artists.Any(a => MusicNaming.Key(a) == MusicNaming.Key(guest))) artists.Add(guest);
            artists = artists.Select(Canon).DistinctBy(MusicNaming.Key).ToList();
            if (artists.Count == 0) artists.Add(MusicNaming.UnknownArtist);
            foreach (var a in artists) Spell(a, fromFolder ? 0.5 : 1);
            if (tags.SortArtist is { } sortArtist && artists.Count == 1) sortTags.TryAdd(MusicNaming.Key(artists[0]), sortArtist);

            title = MusicNaming.CleanTitle(title);

            // The album.
            string albumTitle;
            string groupDir;
            var single = false;
            var disc = tags.Disc;
            if (tags.Album is { } album)
            {
                // A YouTube rip's album is its own (raw) title: a single, named like the cleaned title.
                var isOwnTitle = tags.Title is not null && MusicNaming.Key(album) == MusicNaming.Key(tags.Title);
                if (isOwnTitle && folderAlbum[(f.FolderId, f.Directory)] is { } theFolders)
                {
                    albumTitle = theFolders;
                    groupDir = DiscParent(f.Directory, ref disc);
                }
                else
                {
                    albumTitle = isOwnTitle ? title : album;
                    groupDir = isOwnTitle ? f.RelativePath : DiscParent(f.Directory, ref disc);
                }
            }
            else if (depth == 0 || (depth == 1 && folderArtist is not null))
            {
                albumTitle = title;
                groupDir = f.RelativePath;
                single = true;
            }
            else
            {
                groupDir = DiscParent(f.Directory, ref disc);
                albumTitle = StripDiscSuffix(NameOf(groupDir), ref disc);
            }

            entries.Add(new Entry(f, title, artists, folderArtist is null ? null : Canon(folderArtist), albumTitle, groupDir, single,
                tags.Track ?? parsed.Track, disc, resolvedBy));
        }

        // Album artists per group (one folder's tracks with one album title), then albums by album artist + title.
        var groups = entries.GroupBy(e => (e.File.FolderId, e.GroupDir, Title: MusicNaming.Key(e.AlbumTitle))).ToList();
        var albums = new Dictionary<string, AlbumBuilder>(StringComparer.Ordinal);
        foreach (var group in groups)
        {
            var list = group.ToList();
            var albumArtist = Canon(AlbumArtistOf(list, IsKnown));
            Spell(albumArtist, 1);
            var key = MusicNaming.Key(albumArtist) + "\u001f" + group.Key.Title;
            if (!albums.TryGetValue(key, out var builder)) albums[key] = builder = new AlbumBuilder(key, MusicNaming.Key(albumArtist));
            builder.Entries.AddRange(list);
            builder.Single |= list.Any(e => e.Single);
            if (!list[0].Single) builder.GroupDirs.Add((group.Key.FolderId, group.Key.GroupDir));
            foreach (var e in list) e.AlbumKey = key;
            if (list.Select(e => e.File.Tags.SortAlbumArtist).FirstOrDefault(s => s is not null) is { } sortAlbumArtist)
                sortTags.TryAdd(MusicNaming.Key(albumArtist), sortAlbumArtist);
        }

        // Tracks.
        var tracks = entries.Select(e => new PlannedTrack(e.File, e.Title, e.Artists.Select(MusicNaming.Key).ToList(), e.AlbumKey!,
            e.TrackNumber, e.Disc, e.File.Tags.Year, CleanGenres(e.File.Tags.Genres), e.ResolvedBy)).ToList();
        var tracksByFile = tracks.ToDictionary(t => t.File);

        // Albums. Which albums each folder holds, itself and below (for their covers).
        var albumsBelow = new Dictionary<(Guid, string), HashSet<string>>();
        foreach (var e in entries)
        {
            var dir = e.File.Directory;
            while (true)
            {
                if (!albumsBelow.TryGetValue((e.File.FolderId, dir), out var set)) albumsBelow[(e.File.FolderId, dir)] = set = new HashSet<string>(StringComparer.Ordinal);
                set.Add(e.AlbumKey!);
                if (dir.Length == 0) break;
                dir = dir.Contains('/') ? dir[..dir.LastIndexOf('/')] : "";
            }
        }
        var plannedAlbums = new List<PlannedAlbum>(albums.Count);
        foreach (var b in albums.Values)
        {
            var albumTracks = b.Entries.Select(e => tracksByFile[e.File])
                .OrderBy(t => t.DiscNumber ?? 1).ThenBy(t => t.TrackNumber ?? int.MaxValue).ThenBy(t => t.Title, StringComparer.OrdinalIgnoreCase).ToList();
            var title = MostCommon(b.Entries.Select(e => e.AlbumTitle));
            var type = b.ArtistKey == MusicNaming.Key(MusicNaming.VariousArtists) ? AlbumType.Compilation
                : b.Single || (albumTracks.Count == 1 && MusicNaming.Key(albumTracks[0].Title) == MusicNaming.Key(title)) ? AlbumType.Single
                : AlbumType.Album;
            var year = albumTracks.Select(t => t.Year).OfType<int>().GroupBy(y => y).OrderByDescending(g => g.Count()).ThenBy(g => g.Key)
                .Select(g => (int?)g.Key).FirstOrDefault();
            var genres = albumTracks.SelectMany(t => t.Genres).GroupBy(g => g, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g => g.Count()).Select(g => g.First()).ToList();

            // Its folders: those whose audio is all this album's (and, for disc folders, their parent likewise).
            var own = new List<(Guid, string)>();
            foreach (var (folderId, dir) in b.GroupDirs.Distinct())
            {
                if (albumsBelow.TryGetValue((folderId, dir), out var set) && set.Count == 1) own.Add((folderId, dir));
            }
            // And disc folders below those.
            foreach (var e in b.Entries)
            {
                var d = (e.File.FolderId, e.File.Directory);
                if (!own.Contains(d) && albumsBelow.TryGetValue(d, out var set) && set.Count == 1 && !e.Single && e.File.Directory.Length > 0
                    && (e.File.Tags.Album is not null || e.GroupDir != e.File.RelativePath))
                    own.Add(d);
            }
            plannedAlbums.Add(new PlannedAlbum(b.Key, title, b.ArtistKey, type, year, genres, albumTracks, own.Distinct().ToList()));
        }

        // Artists: everyone a track or an album names.
        var artistKeys = tracks.SelectMany(t => t.ArtistKeys).Concat(plannedAlbums.Select(a => a.ArtistKey)).Distinct().ToList();
        var foldersByKey = artistFolders.GroupBy(f => MusicNaming.Key(f.Item2)).ToDictionary(g => g.Key, g => g.ToList());
        var plannedArtists = artistKeys.Select(key =>
        {
            var name = BestSpelling(spellings.GetValueOrDefault(key));
            return new PlannedArtist(key, name, MusicNaming.SortName(name, sortTags.GetValueOrDefault(key)),
                foldersByKey.GetValueOrDefault(key)?.Select(f => (f.Item1, f.Item2)).ToList() ?? []);
        }).ToList();

        return new MusicPlan(plannedArtists, plannedAlbums, tracks);
    }

    private sealed class Entry(MusicFileInput file, string title, List<string> artists, string? folderArtist, string albumTitle,
        string groupDir, bool single, int? trackNumber, int? disc, string resolvedBy)
    {
        public MusicFileInput File { get; } = file;
        public string Title { get; } = title;
        public List<string> Artists { get; } = artists;
        public string? FolderArtist { get; } = folderArtist;
        public string AlbumTitle { get; } = albumTitle;
        public string GroupDir { get; } = groupDir;
        public bool Single { get; } = single;
        public int? TrackNumber { get; } = trackNumber;
        public int? Disc { get; } = disc;
        public string ResolvedBy { get; } = resolvedBy;
        public string? AlbumKey { get; set; }
    }

    private sealed class AlbumBuilder(string key, string artistKey)
    {
        public string Key { get; } = key;
        public string ArtistKey { get; } = artistKey;
        public List<Entry> Entries { get; } = [];
        public List<(Guid, string)> GroupDirs { get; } = [];
        public bool Single { get; set; }
    }

    /// <summary>
    /// A group's album artist: the album artist tag (three names or more: Various Artists; a pair the library knows
    /// apart: the folder's, else the first), else the one artist every track names (the folder's first), else Various
    /// Artists. A lone track of a compilation is Various Artists too.
    /// </summary>
    private static string AlbumArtistOf(List<Entry> group, Func<string, bool> isKnown)
    {
        var folderKey = group[0].FolderArtist is { } fa ? MusicNaming.Key(fa) : null;
        var tag = group.Select(e => e.File.Tags.AlbumArtists.Count == 0 ? null : string.Join(", ", e.File.Tags.AlbumArtists))
            .OfType<string>().GroupBy(t => t).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
        if (tag is not null)
        {
            if (MusicNaming.CountNames(tag) >= 3) return MusicNaming.VariousArtists;
            var names = MusicNaming.SplitArtists([tag], isKnown);
            return names.FirstOrDefault(n => MusicNaming.Key(n) == folderKey) ?? names.FirstOrDefault() ?? MusicNaming.VariousArtists;
        }
        if (group.Count == 1 && group[0].File.Tags.Compilation && !group[0].Single) return MusicNaming.VariousArtists;
        var common = group[0].Artists.Where(a => group.All(e => e.Artists.Any(o => MusicNaming.Key(o) == MusicNaming.Key(a)))).ToList();
        if (common.Count == 0) return MusicNaming.VariousArtists;
        return common.FirstOrDefault(a => MusicNaming.Key(a) == folderKey) ?? common[0];
    }

    /// <summary>Every name a file could stand for: its tags' artists and album artists, and its file name's artist.</summary>
    private static IEnumerable<string> NamesOf(MusicFileInput f, bool numbered)
    {
        foreach (var value in f.Tags.Artists.Concat(f.Tags.AlbumArtists))
        {
            yield return value;
            foreach (var name in MusicNaming.AllNames(value)) yield return name;
        }
        if (MusicNaming.ParseFileName(f.BaseName, numbered).Artist is { } fileArtist)
        {
            yield return fileArtist;
            foreach (var name in MusicNaming.AllNames(fileArtist)) yield return name;
        }
    }

    /// <summary>The first artist a file names (its tag, else its file name), or null when it names none.</summary>
    private static string? PrimaryNameOf(MusicFileInput f, bool numbered)
    {
        var value = f.Tags.Artists.FirstOrDefault() ?? MusicNaming.ParseFileName(f.BaseName, numbered).Artist;
        return value is null ? null : MusicNaming.AllNames(value).FirstOrDefault();
    }

    private static IEnumerable<string> SplitFeat(string value) =>
        MusicNaming.SplitArtists([value], _ => true);

    private static string TopOf(string relativePath) => relativePath[..relativePath.IndexOf('/')];

    private static string NameOf(string dir) => dir.Contains('/') ? dir[(dir.LastIndexOf('/') + 1)..] : dir;

    /// <summary>A "CD1"/"Disc 2" folder is a disc of its parent: the parent, and the disc number when the tags have none.</summary>
    private static string DiscParent(string dir, ref int? disc)
    {
        if (!dir.Contains('/')) return dir;
        if (DiscFolder(NameOf(dir)) is not { } n) return dir;
        disc ??= n;
        return dir[..dir.LastIndexOf('/')];
    }

    private static int? DiscFolder(string name)
    {
        var m = System.Text.RegularExpressions.Regex.Match(name, @"^(?:cd|disc|disk)\s*(\d{1,2})$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return m.Success ? int.Parse(m.Groups[1].Value) : null;
    }

    /// <summary>"Ultimate... 90s [Disc 3]" → "Ultimate... 90s", disc 3 (when the tags have none).</summary>
    private static string StripDiscSuffix(string name, ref int? disc)
    {
        var m = System.Text.RegularExpressions.Regex.Match(name, @"^(?<name>.+?)\s*[\(\[]?\s*\b(?:cd|disc|disk)\s*(?<n>\d{1,2})\s*[\)\]]?$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!m.Success) return name;
        disc ??= int.Parse(m.Groups["n"].Value);
        return m.Groups["name"].Value.Trim();
    }

    private static List<string> CleanGenres(List<string> genres) =>
        genres.SelectMany(g => g.Split(';')).Select(g => g.Trim()).Where(g => g.Length > 0 && !PlaceholderGenres.Contains(g))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private static string MostCommon(IEnumerable<string> values) =>
        values.GroupBy(v => v, StringComparer.Ordinal).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).First().Key;

    /// <summary>The spelling used most; on a tie the one with more accents (Günter over Gunter), then the first.</summary>
    private static string BestSpelling(Dictionary<string, double>? counts) =>
        counts is null || counts.Count == 0
            ? MusicNaming.UnknownArtist
            : counts.OrderByDescending(kv => kv.Value).ThenByDescending(kv => kv.Key.Count(c => c > 127)).ThenBy(kv => kv.Key, StringComparer.Ordinal).First().Key;
}
