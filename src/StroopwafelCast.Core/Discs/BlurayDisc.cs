using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text;
using StroopwafelCast.Core.Probing;

namespace StroopwafelCast.Core.Discs;

/// <summary>An image holds a Blu-ray (a BDMV folder), not a DVD: <see cref="BlurayDisc"/> reads it.</summary>
public sealed class BlurayImageException() : DvdException("This is a Blu-ray disc, not a DVD.");

/// <summary>
/// One of the film's tracks. <paramref name="Index"/> is its stream index everywhere (the probe, the API, the player);
/// <paramref name="Pid"/> its packet id in the clips and <paramref name="Coding"/> the disc's stream type.
/// </summary>
public sealed record BlurayTrack(int Index, string Type, int Pid, byte Coding, string? Language);

/// <summary>A place where decoding can begin: its time on the clip's clock (90 kHz) and its packet in the clip.</summary>
public readonly record struct BlurayKey(long Pts, long Packet);

/// <summary>
/// A part of the film: one clip (<c>.m2ts</c>) from <paramref name="In"/> to <paramref name="Out"/> on its own clock
/// (90 kHz), which starts at <paramref name="Start"/> in the film. <paramref name="Keys"/> is the disc's own seek table.
/// </summary>
public sealed record BlurayPart(string Clip, ClipReader File, long In, long Out, long Start, IReadOnlyList<BlurayKey> Keys)
{
    public long Length => Out - In;

    /// <summary>The last key at or before <paramref name="at"/> (from this part's start), or the first.</summary>
    public BlurayKey KeyAt(long at)
    {
        // The table's times are cut to 512 ticks (6 ms), so a key asked for by its own time can look a little later.
        var wanted = In + at + 512;
        var (low, high) = (0, Keys.Count - 1);
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (Keys[middle].Pts <= wanted) low = middle;
            else high = middle - 1;
        }
        return Keys.Count > 0 ? Keys[low] : new BlurayKey(In, 0);
    }

    /// <summary>The clip's time at a packet: its last key's before it.</summary>
    public long TimeAt(long packet)
    {
        var (low, high) = (0, Keys.Count - 1);
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (Keys[middle].Packet <= packet) low = middle;
            else high = middle - 1;
        }
        return Keys.Count > 0 ? Keys[low].Pts : In;
    }

    /// <summary>The packet this part ends before: the first key at or after its end, else the clip's end.</summary>
    public long EndPacket => Keys.Where(k => k.Pts >= Out).Select(k => (long?)k.Packet).FirstOrDefault() ?? File.Packets;
}

/// <summary>
/// A video on a decrypted Blu-ray image (its main film, or one of its <see cref="Extras"/>), read from the disc's own
/// tables: the playlist (which parts of which clips, their tracks, languages and chapters) and each clip's seek table, so
/// a stream starts at a picture without searching for it. Menus (often Java programs) aren't read.
/// </summary>
public sealed class BlurayDisc
{
    /// <summary>The clock of everything here: 90 kHz.</summary>
    public const long Clock = 90_000;

    /// <summary>A playlist with the same clip more often than this is a loop (a menu's background), not a film.</summary>
    private const int MaxRepeats = 2;

    private readonly IReadOnlyList<BlurayPlaylist> _playlists;
    private readonly BlurayPlaylist _main;

    private BlurayDisc(IReadOnlyList<BlurayPlaylist> playlists, BlurayPlaylist main, int playlist, IReadOnlyList<BlurayPart> parts,
        IReadOnlyList<BlurayTrack> tracks, IReadOnlyList<double> chapters)
    {
        (_playlists, _main) = (playlists, main);
        Playlist = playlist;
        Parts = parts;
        Tracks = tracks;
        Chapters = chapters;
    }

    /// <summary>The number of the film's playlist (<c>00100.mpls</c> is 100).</summary>
    public int Playlist { get; }

    /// <summary>Whether this is the main film, not another video on the disc.</summary>
    public bool IsMain => Playlist == _main.Number;

    /// <summary>The disc's other videos (<see cref="ExtrasOf"/>).</summary>
    public IReadOnlyList<BlurayPlaylist> Extras(double minSeconds) => ExtrasOf(_playlists, _main, minSeconds);

    public IReadOnlyList<BlurayPart> Parts { get; }
    public IReadOnlyList<BlurayTrack> Tracks { get; }

    /// <summary>Where the chapters start, in seconds.</summary>
    public IReadOnlyList<double> Chapters { get; }

    public double Duration => Parts.Sum(p => p.Length) / (double)Clock;

    /// <summary>
    /// Where the latest stream of the film started (seconds): its subtitles are read from there first, as reading them all
    /// takes minutes.
    /// </summary>
    public double Watching
    {
        get => Volatile.Read(ref _watching);
        set
        {
            Volatile.Write(ref _watching, value);
            Volatile.Write(ref _watchedAt, Environment.TickCount64);
        }
    }
    private double _watching;
    private long _watchedAt = -1_000_000;

    /// <summary>How long ago <see cref="Watching"/> was set.</summary>
    public TimeSpan SinceWatching => TimeSpan.FromMilliseconds(Environment.TickCount64 - Volatile.Read(ref _watchedAt));

    /// <summary>Whether the film is read now to play it (or download it): other reading leaves room for that.</summary>
    public bool Playing => Volatile.Read(ref _playing) > 0;
    internal void AddPlaying(int change) => Interlocked.Add(ref _playing, change);
    private int _playing;

    /// <summary>The film's average bitrate, every track included.</summary>
    public long Bitrate => Duration <= 0 ? 0 : (long)(Parts.Sum(p => Math.Max(0, p.EndPacket - p.KeyAt(0).Packet)) * ClipReader.PacketSize * 8 / Duration);

    /// <summary>The part playing at a time in the film (90 kHz).</summary>
    public int PartAt(long at)
    {
        for (var i = Parts.Count - 1; i > 0; i--)
            if (Parts[i].Start <= at) return i;
        return 0;
    }

    /// <summary>The last picture at or before <paramref name="seconds"/> that a copied stream can start from.</summary>
    public double KeyframeAt(double seconds)
    {
        var at = (long)Math.Round(Math.Max(0, seconds) * Clock);
        var part = Parts[PartAt(at)];
        return Math.Max(part.Start, part.Start + part.KeyAt(at - part.Start).Pts - part.In) / (double)Clock;
    }

    /// <summary>
    /// Reads the main film of the image at <paramref name="path"/>, or the video of another <paramref name="playlist"/>;
    /// throws <see cref="DvdException"/> with a message for Needs attention.
    /// </summary>
    public static BlurayDisc Open(string path, int? playlist = null)
    {
        using var stream = DvdSource.OpenRead(path);
        var udf = UdfReader.Read(stream);
        var bdmv = Folder(udf.Root, "BDMV") ?? throw new DvdException("Not a Blu-ray disc: there's no BDMV folder.");
        var folders = udf.List(stream, bdmv);
        IReadOnlyList<UdfReader.Entry> List(string name) => Folder(folders, name) is { } folder ? udf.List(stream, folder) : [];

        var playlists = new List<BlurayPlaylist>();
        foreach (var entry in List("PLAYLIST"))
        {
            if (entry.IsDirectory || !entry.Name.EndsWith(".mpls", StringComparison.OrdinalIgnoreCase)) continue;
            if (!int.TryParse(entry.Name.AsSpan(0, entry.Name.Length - 5), out var number)) continue;
            if (BlurayPlaylist.Parse(number, ReadFile(stream, entry)) is { } parsed) playlists.Add(parsed);
        }
        var main = MainOf(playlists) ?? throw new DvdException("The disc has no movie to play.");
        var chosen = playlist is not { } wanted ? main
            : playlists.FirstOrDefault(p => p.Number == wanted && p.Tracks.Count > 0) ?? throw new DvdException($"The disc has no video {wanted}.");

        var clips = List("STREAM").Where(e => !e.IsDirectory).ToDictionary(e => e.Name, StringComparer.OrdinalIgnoreCase);
        var infos = List("CLIPINF").Where(e => !e.IsDirectory).ToDictionary(e => e.Name, StringComparer.OrdinalIgnoreCase);
        var tracks = chosen.Tracks;
        var parts = new List<BlurayPart>();
        long start = 0;
        foreach (var item in chosen.Items)
        {
            if (!clips.TryGetValue(item.Clip + ".m2ts", out var clip)) throw new DvdException($"The disc's clip {item.Clip} is missing.");
            if (!infos.TryGetValue(item.Clip + ".clpi", out var info)) throw new DvdException($"The disc's clip information {item.Clip} is missing.");
            var reader = new ClipReader(path, clip.Extents);
            var keys = BlurayClipInfo.Keys(ReadFile(stream, info), tracks[0].Pid, item.Clock);
            parts.Add(new BlurayPart(item.Clip, reader, item.In, item.Out, start, keys));
            start += item.Out - item.In;
        }
        foreach (var part in parts.DistinctBy(p => p.Clip))
            if (part.File.IsEncrypted()) throw new DvdException("Encrypted Blu-ray: only unencrypted copies can be played.");
        return new BlurayDisc(playlists, main, chosen.Number, parts, tracks, chosen.ChapterTimes());
    }

    /// <summary>
    /// The film: the longest playlist that isn't a loop. Discs list the same film more than once (a playlist per
    /// country, say): of those within a second of the longest, the one with the most tracks, then the first.
    /// </summary>
    public static BlurayPlaylist? MainOf(IReadOnlyList<BlurayPlaylist> playlists)
    {
        var films = playlists.Where(p => p.Tracks.Count > 0 && p.Length > 0 && !IsLoop(p)).ToList();
        if (films.Count == 0) return null;
        var longest = films.Max(p => p.Length);
        return films.Where(p => p.Length >= longest - Clock).OrderByDescending(p => p.Tracks.Count).ThenBy(p => p.Number).First();
    }

    private static bool IsLoop(BlurayPlaylist playlist) => playlist.Items.GroupBy(i => (i.Clip, i.In)).Any(g => g.Count() > MaxRepeats);

    /// <summary>
    /// The disc's other videos for the item page, as <see cref="DvdExtras"/> chooses a DVD's: at least
    /// <paramref name="minSeconds"/> long, not a loop, not mostly the film (it again for another region, another cut), and
    /// the same parts once. Those without sound are left out: they're menu backgrounds and warnings.
    /// </summary>
    public static IReadOnlyList<BlurayPlaylist> ExtrasOf(IReadOnlyList<BlurayPlaylist> playlists, BlurayPlaylist main, double minSeconds)
    {
        var extras = new List<BlurayPlaylist>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in playlists.OrderBy(p => p.Number))
        {
            if (p.Number == main.Number || p.Length < minSeconds * Clock || p.Tracks.All(t => t.Type != "audio") || IsLoop(p)) continue;
            var shared = p.Items.Sum(i => main.Items.Where(m => m.Clip == i.Clip && m.Clock == i.Clock)
                .Sum(m => Math.Max(0, Math.Min(i.Out, m.Out) - Math.Max(i.In, m.In))));
            if (shared * 2 > p.Length) continue;
            if (seen.Add(string.Join(',', p.Items.Select(i => $"{i.Clip}/{i.Clock}/{i.In}/{i.Out}")))) extras.Add(p);
        }
        return extras;
    }

    private static UdfReader.Entry? Folder(IReadOnlyList<UdfReader.Entry> entries, string name) =>
        entries.FirstOrDefault(e => e.IsDirectory && e.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static byte[] ReadFile(Stream stream, UdfReader.Entry entry)
    {
        try
        {
            return UdfReader.ReadAll(stream, entry);
        }
        catch (EndOfStreamException)
        {
            throw new DvdException("The disc image is cut short.");
        }
    }

    // ---- As a probe ------------------------------------------------------------------------------

    /// <summary>
    /// The film as ffprobe would describe a file: the tracks, languages, chapters and length from the disc, the details of
    /// the picture and the sound (profile, level, HDR, channels) from ffprobe on the film's first seconds.
    /// </summary>
    public async Task<ProbeResult> ProbeAsync(FfprobeService ffprobe, CancellationToken ct)
    {
        var played = Tracks.Where(t => t.Type != "subtitle").ToList();
        ProbeResult found;
        await using (var head = new BlurayStream(this, played, 0)) found = await ffprobe.ProbePipeAsync(head, "mpegts", ct);
        return Describe(found);
    }

    /// <summary><see cref="ProbeAsync"/>, read once for this opened disc (an extra's isn't stored like the film's).</summary>
    public async Task<ProbeResult> DetailsAsync(FfprobeService ffprobe, CancellationToken ct) => _details ??= await ProbeAsync(ffprobe, ct);
    private ProbeResult? _details;

    /// <summary>Puts ffprobe's details (its streams are in <see cref="Tracks"/>' order) on the disc's tracks.</summary>
    internal ProbeResult Describe(ProbeResult found)
    {
        var video = new Queue<ProbeStream>(found.Streams.Where(s => s.Type == "video"));
        var audio = new Queue<ProbeStream>(found.Streams.Where(s => s.Type == "audio"));
        var streams = new List<ProbeStream>();
        var first = true;
        foreach (var track in Tracks)
        {
            if (track.Type == "subtitle")
            {
                streams.Add(new ProbeStream(track.Index, "subtitle", "hdmv_pgs_subtitle", null, track.Language, null, false, false,
                    null, null, null, null, null, null, null));
                continue;
            }
            (track.Type == "video" ? video : audio).TryDequeue(out var details);
            if (HasCore(track)) audio.TryDequeue(out _);
            if (track.Type == "video" && details?.Width is not > 0) throw new DvdException("The disc's movie has no picture that can be read.");
            details ??= new ProbeStream(0, "audio", CodecOf(track.Coding), null, null, null, false, false, null, null, null, null, null, null, null);
            streams.Add(details with
            {
                Index = track.Index, Language = track.Language, Title = null, Forced = false, Default = track.Type == "video" || first,
            });
            if (track.Type == "audio") first = false;
        }
        return new ProbeResult("bluray", (long)Math.Round(Duration * TimeSpan.TicksPerSecond), Bitrate, streams, 0,
            Chapters.Select((start, i) => new ProbeChapter(start, i + 1 < Chapters.Count ? Chapters[i + 1] : Duration, null)).ToList());
    }

    /// <summary>A TrueHD track carries an AC-3 version in the same packets, which ffmpeg lists as a stream of its own after it.</summary>
    private static bool HasCore(BlurayTrack track) => track.Coding == 0x83;

    /// <summary>Which of ffmpeg's audio streams a track is, in a stream with the audio tracks <paramref name="kept"/>.</summary>
    public int AudioPosition(IEnumerable<int> kept, int index) => Tracks
        .Where(t => t.Type == "audio" && t.Index < index && kept.Contains(t.Index)).Sum(t => HasCore(t) ? 2 : 1);

    private static string CodecOf(byte coding) => coding switch
    {
        0x80 => "pcm_bluray",
        0x81 => "ac3",
        0x83 => "truehd",
        0x84 or 0xA1 => "eac3",
        0x03 or 0x04 => "mp2",
        _ => "dts",
    };
}

/// <summary>Opened Blu-ray images by path and stamp, as <see cref="DvdCatalog"/> keeps DVDs: a seek shouldn't read the tables again.</summary>
public sealed class BlurayCatalog
{
    private const int Keep = 16;

    private sealed record Entry(string Stamp, BlurayDisc Disc, DateTime UsedAt);

    private readonly ConcurrentDictionary<(string Path, int? Playlist), Entry> _entries = new();

    /// <summary>
    /// The film on the image at <paramref name="path"/>, or the video of another <paramref name="playlist"/>; throws
    /// <see cref="DvdException"/> or an I/O exception.
    /// </summary>
    public BlurayDisc Get(string path, long size, DateTime modified, int? playlist = null)
    {
        var stamp = DvdCatalog.Stamp(size, modified);
        var key = (path, playlist);
        if (!_entries.TryGetValue(key, out var entry) || entry.Stamp != stamp) entry = new Entry(stamp, BlurayDisc.Open(path, playlist), default);
        _entries[key] = entry with { UsedAt = DateTime.UtcNow };
        if (_entries.Count > Keep)
            foreach (var old in _entries.OrderBy(e => e.Value.UsedAt).Take(_entries.Count - Keep).ToList())
                _entries.TryRemove(old);
        return entry.Disc;
    }
}

/// <summary>A play item: a clip's name, its in and out times (90 kHz) and which of the clip's clocks they're on.</summary>
public sealed record BlurayItem(string Clip, long In, long Out, int Clock);

/// <summary>A playlist (<c>.mpls</c>): the clips it plays in order, the tracks to choose from and the chapter marks.</summary>
public sealed record BlurayPlaylist(int Number, IReadOnlyList<BlurayItem> Items, IReadOnlyList<BlurayTrack> Tracks,
    IReadOnlyList<(int Item, long Time)> Marks)
{
    public long Length => Items.Sum(i => i.Out - i.In);

    /// <summary>The chapters in seconds from the film's start.</summary>
    public IReadOnlyList<double> ChapterTimes() =>
        [.. Marks.Where(m => m.Item < Items.Count).Select(m =>
            (Items.Take(m.Item).Sum(i => i.Out - i.In) + Math.Clamp(m.Time - Items[m.Item].In, 0, Items[m.Item].Out - Items[m.Item].In)) / (double)BlurayDisc.Clock)];

    /// <summary>Reads a playlist file; null when it isn't one or is damaged. Of a part with angles, the first is played.</summary>
    public static BlurayPlaylist? Parse(int number, ReadOnlySpan<byte> d)
    {
        try
        {
            if (d.Length < 20 || !d[..4].SequenceEqual("MPLS"u8)) return null;
            var list = (int)U32(d, 8);
            var items = new List<BlurayItem>();
            List<BlurayTrack> tracks = [];
            long longest = 0;
            var at = list + 10;
            for (var i = U16(d, list + 6); i > 0; i--)
            {
                var length = U16(d, at);
                var item = d.Slice(at + 2, length);
                var part = new BlurayItem(Encoding.ASCII.GetString(item[..5]), U32(item, 12) * 2L, U32(item, 16) * 2L, item[11]);
                if (part.Out <= part.In) return null;
                items.Add(part);
                var angles = (item[10] & 0x10) != 0 ? 2 + (item[32] - 1) * 10 : 0;
                // The tracks of the longest part: a studio logo before the film can have fewer.
                if (part.Out - part.In > longest)
                {
                    longest = part.Out - part.In;
                    tracks = ReadTracks(item[(32 + angles)..]);
                }
                at += 2 + length;
            }
            var marks = new List<(int, long)>();
            var markList = (int)U32(d, 12);
            for (int i = 0, n = U16(d, markList + 4); i < n; i++)
            {
                var mark = d.Slice(markList + 6 + i * 14, 14);
                if (mark[1] == 1) marks.Add((U16(mark, 2), U32(mark, 4) * 2L));
            }
            return new BlurayPlaylist(number, items, tracks, marks);
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or IndexOutOfRangeException or OverflowException)
        {
            return null;
        }
    }

    /// <summary>
    /// The stream table: the picture, the sound and the PGS subtitles that are in the clip itself (others are in a clip of
    /// their own, for picture-in-picture and downloads). None when there's no picture.
    /// </summary>
    private static List<BlurayTrack> ReadTracks(ReadOnlySpan<byte> table)
    {
        var tracks = new List<BlurayTrack>();
        int video = table[4], audio = table[5], subtitles = table[6];
        var at = 16;
        for (var i = 0; i < video + audio + subtitles; i++)
        {
            var entry = table.Slice(at + 1, table[at]);
            at += 1 + entry.Length;
            var attributes = table.Slice(at + 1, table[at]);
            at += 1 + attributes.Length;
            if (entry[0] != 1) continue;
            var pid = U16(entry, 1);
            var coding = attributes[0];
            if (i < video)
            {
                if (tracks.Count == 0) tracks.Add(new BlurayTrack(0, "video", pid, coding, null));
            }
            else if (tracks.Count == 0) return [];
            else if (i < video + audio) tracks.Add(new BlurayTrack(tracks.Count, "audio", pid, coding, Language(attributes[2..])));
            else if (coding == 0x90) tracks.Add(new BlurayTrack(tracks.Count, "subtitle", pid, coding, Language(attributes[1..])));
        }
        return tracks;
    }

    private static string? Language(ReadOnlySpan<byte> code) =>
        code.Length >= 3 && Encoding.ASCII.GetString(code[..3]) is var text && text.All(char.IsAsciiLetter) && text != "und" ? text.ToLowerInvariant() : null;

    private static int U16(ReadOnlySpan<byte> d, int at) => BinaryPrimitives.ReadUInt16BigEndian(d[at..]);
    private static uint U32(ReadOnlySpan<byte> d, int at) => BinaryPrimitives.ReadUInt32BigEndian(d[at..]);
}

/// <summary>A clip's information file (<c>.clpi</c>): where each picture that decoding can begin at is in the clip.</summary>
public static class BlurayClipInfo
{
    /// <summary>
    /// The seek table of the video track, in order. A clip can hold several clocks one after the other
    /// (<paramref name="clock"/> is the play item's): only that one's keys, as times repeat on the others.
    /// </summary>
    public static IReadOnlyList<BlurayKey> Keys(ReadOnlySpan<byte> d, int pid, int clock)
    {
        try
        {
            if (d.Length < 40 || !d[..4].SequenceEqual("HDMV"u8)) throw new DvdException("The disc's clip information is unreadable.");
            var (from, to) = ClockPackets(d, clock);
            var map = (int)U32(d, 16) + 6;
            for (var i = 0; i < d[map + 1]; i++)
            {
                var head = d.Slice(map + 2 + i * 12, 12);
                if (BinaryPrimitives.ReadUInt16BigEndian(head) != pid) continue;
                // 10 reserved bits, 4 of stream type, 16 for the number of coarse entries, 18 for the fine ones.
                var counts = ((ulong)BinaryPrimitives.ReadUInt16BigEndian(head[2..]) << 32) | U32(head, 4);
                var (coarse, fine) = ((int)(counts >> 18 & 0xFFFF), (int)(counts & 0x3FFFF));
                var table = map + (int)U32(head, 8);
                var fines = table + (int)U32(d, table);
                var keys = new List<BlurayKey>(fine);
                for (var c = 0; c < coarse; c++)
                {
                    var entry = U32(d, table + 4 + c * 8);
                    long packets = U32(d, table + 8 + c * 8);
                    var until = c + 1 < coarse ? (int)(U32(d, table + 12 + c * 8) >> 14) : fine;
                    for (var f = (int)(entry >> 14); f < until; f++)
                    {
                        var value = U32(d, fines + f * 4);
                        var packet = (packets & ~0x1FFFFL) + (value & 0x1FFFF);
                        var pts = ((long)(entry & 0x3FFE) << 19) + ((long)(value >> 17 & 0x7FF) << 9);
                        if (packet >= from && packet < to) keys.Add(new BlurayKey(pts, packet));
                    }
                }
                if (keys.Count > 0) return keys;
            }
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or IndexOutOfRangeException or OverflowException)
        {
            // Damaged: the message below.
        }
        throw new DvdException("The disc's seek table is missing.");
    }

    /// <summary>The packets a clock runs over: from its own start to the next one's.</summary>
    private static (long From, long To) ClockPackets(ReadOnlySpan<byte> d, int clock)
    {
        var at = (int)U32(d, 8) + 6;
        long? from = null;
        for (var runs = d[at - 1]; runs > 0; runs--)
        {
            int clocks = d[at + 4], first = d[at + 5];
            at += 6;
            for (var i = 0; i < clocks; i++, at += 14)
            {
                long packet = U32(d, at + 2);
                if (from is { } found) return (found, packet);
                if (first + i == clock) from = packet;
            }
        }
        return (from ?? 0, long.MaxValue);
    }

    private static uint U32(ReadOnlySpan<byte> d, int at) => BinaryPrimitives.ReadUInt32BigEndian(d[at..]);
}

/// <summary>Reads a clip (<c>.m2ts</c>) off the image by its 192-byte packets (a 4-byte arrival time, then an MPEG-TS packet).</summary>
public sealed class ClipReader
{
    public const int PacketSize = 192;

    /// <summary>Blu-ray encrypts clips per 32 packets, leaving only the first 16 bytes readable.</summary>
    private const int UnitPackets = 32;

    private readonly string _path;
    private readonly (long At, long Offset, long Length)[] _runs;

    internal ClipReader(string path, IReadOnlyList<UdfReader.Extent> extents)
    {
        _path = path;
        var runs = new List<(long At, long Offset, long Length)>();
        long at = 0;
        foreach (var e in extents)
        {
            var offset = e.Sector * DvdSource.SectorSize;
            // A 90 GB clip is a row of 1 GB extents, usually one after the other.
            if (runs.Count > 0 && runs[^1].Offset + runs[^1].Length == offset) runs[^1] = runs[^1] with { Length = runs[^1].Length + e.Length };
            else runs.Add((at, offset, e.Length));
            at += e.Length;
        }
        _runs = [.. runs];
        Packets = at / PacketSize;
    }

    public long Packets { get; }

    public FileStream Open() => DvdSource.OpenRead(_path);

    /// <summary>Reads whole packets from <paramref name="packet"/> on (<paramref name="image"/> from <see cref="Open"/>); returns how many.</summary>
    public int Read(FileStream image, long packet, Span<byte> buffer)
    {
        var at = packet * PacketSize;
        var done = 0;
        foreach (var run in _runs)
        {
            if (at >= run.At + run.Length) continue;
            while (done < buffer.Length && at < run.At + run.Length)
            {
                image.Position = run.Offset + at - run.At;
                var n = image.Read(buffer[done..(done + (int)Math.Min(buffer.Length - done, run.At + run.Length - at))]);
                if (n == 0) return done / PacketSize; // a copy that's cut short
                done += n;
                at += n;
            }
            if (done == buffer.Length) break;
        }
        return done / PacketSize;
    }

    /// <summary>Whether the clip is still encrypted: its packets don't start with the sync byte.</summary>
    internal bool IsEncrypted()
    {
        var buffer = new byte[UnitPackets * PacketSize];
        using var image = Open();
        for (var i = 0; i < 4; i++)
        {
            var read = Read(image, Packets * i / 4 / UnitPackets * UnitPackets, buffer);
            var synced = 0;
            for (var p = 0; p < read; p++)
                if (buffer[p * PacketSize + 4] == 0x47) synced++;
            if (synced < read / 2) return true;
        }
        return false;
    }
}
