using StroopwafelCast.Core.Probing;

namespace StroopwafelCast.Core.Discs;

/// <summary>A title's program chain: title set and PGC number (both 1-based), written "1:1".</summary>
public readonly record struct DvdTitleRef(int Vts, int Pgcn)
{
    /// <summary>A Blu-ray's title is a playlist: "0:121" is <c>00121.mpls</c> (a DVD has no title set 0).</summary>
    public static DvdTitleRef OfPlaylist(int number) => new(0, number);

    /// <summary>The Blu-ray playlist this is, or null for a DVD's title.</summary>
    public int? Playlist => Vts == 0 ? Pgcn : null;

    public override string ToString() => $"{Vts}:{Pgcn}";

    public static bool TryParse(string? text, out DvdTitleRef title)
    {
        title = default;
        var parts = text?.Split(':');
        if (parts is not { Length: 2 } || !int.TryParse(parts[0], out var vts) || !int.TryParse(parts[1], out var pgcn) ||
            (vts == 0 ? pgcn is < 0 or > 99999 : vts is < 0 or > 99 || pgcn is < 1 or > 999))
            return false;
        title = new DvdTitleRef(vts, pgcn);
        return true;
    }
}

/// <summary>
/// "Probes" a DVD from its info files instead of ffprobe: the main title becomes the file's duration, streams and
/// chapters, so the item page and the 2%/90% progress rule work as for any film.
/// </summary>
public static class DvdProbe
{
    /// <summary>A disc entry: an ISO image, or the VIDEO_TS.IFO standing for its VIDEO_TS folder.</summary>
    public static bool IsDisc(string path)
    {
        var name = Path.GetFileName(path);
        return name.Equals("VIDEO_TS.IFO", StringComparison.OrdinalIgnoreCase) ||
               Path.GetExtension(name).Equals(".iso", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsFolder(string path) => Path.GetFileName(path).Equals("VIDEO_TS.IFO", StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads the disc; throws <see cref="DvdException"/> with a message for Needs attention.</summary>
    public static (ProbeResult Result, DvdDisc Disc, DvdTitleRef Main) Probe(DvdSource source) => Probe(source, IfoReader.Read(source));

    /// <inheritdoc cref="Probe(DvdSource)"/>
    public static (ProbeResult Result, DvdDisc Disc, DvdTitleRef Main) Probe(DvdSource source, DvdDisc disc)
    {
        var main = MainTitle(disc) ?? throw new DvdException("The disc has no titles to play.");
        if (IsEncrypted(source, disc, main))
            throw new DvdException("Encrypted DVD: only unencrypted copies can be played.");
        return (ForTitle(disc, main), disc, main);
    }

    /// <summary>The main title's first program chain.</summary>
    public static DvdTitleRef? MainTitle(DvdDisc disc)
    {
        if (disc.MainTitle() is not { } title || disc.TitlePgc(title) is not { } found) return null;
        return new DvdTitleRef(found.Vts.Number, found.Pgcn);
    }

    /// <summary>A program chain as ffprobe would describe it: video at index 0, audio stream n at index n + 1.</summary>
    public static ProbeResult ForTitle(DvdDisc disc, DvdTitleRef title)
    {
        var vts = disc.TitleSet(title.Vts);
        if (title.Pgcn < 1 || title.Pgcn > vts.Pgcs.Count) throw new DvdException($"The disc has no title {title}.");
        var pgc = vts.Pgcs[title.Pgcn - 1];
        var v = vts.Video;
        var fps = v.Pal ? 25.0 : 30000.0 / 1001;
        var streams = new List<ProbeStream>
        {
            new(0, "video", v.Mpeg2 ? "mpeg2video" : "mpeg1video", v.Mpeg2 ? "Main" : null, null, null, true, false, null, null,
                v.Width, v.Height, 8, "yuv420p", null, FrameRate: fps, FieldOrder: "tt", SampleAspectRatio: SampleAspect(v)),
        };
        for (var i = 0; i < 8; i++)
        {
            if (pgc.AudioStreams[i] is null || i >= vts.Audio.Count) continue;
            var a = vts.Audio[i];
            var title2 = a.Extension switch { 2 => "Audio description", 3 or 4 => "Commentary", _ => null };
            streams.Add(new ProbeStream(1 + i, "audio", AudioCodec(a.Coding), null, a.Language, title2, streams.Count == 1, false,
                a.Channels, null, null, null, null, null, null));
        }
        var chapters = new List<ProbeChapter>();
        for (var p = 1; p <= pgc.ProgramCells.Count; p++)
        {
            var start = pgc.ProgramStart(p);
            var end = p < pgc.ProgramCells.Count ? pgc.ProgramStart(p + 1) : pgc.Duration;
            chapters.Add(new ProbeChapter(start, end, null));
        }
        var ticks = (long)Math.Round(pgc.Duration * TimeSpan.TicksPerSecond);
        return new ProbeResult("dvd", ticks, null, streams, 0, chapters);
    }

    /// <summary>The DVD logical audio stream (0–7) behind a <see cref="ForTitle"/> stream index.</summary>
    public static int AudioStreamOf(int index) => Math.Clamp(index - 1, 0, 7);

    private static string AudioCodec(string coding) => coding switch
    {
        "ac3" => "ac3",
        "dts" => "dts",
        "lpcm" => "pcm_dvd",
        "mpeg1" or "mpeg2" => "mp2",
        _ => coding,
    };

    /// <summary>The pixel aspect of a DVD frame (ITU-R BT.601, as players show it).</summary>
    private static string SampleAspect(DvdVideoAttributes v) => (v.Pal, v.Widescreen, v.Width) switch
    {
        (true, true, 352) => "128:45",
        (true, false, 352) => "32:45",
        (true, true, _) => "64:45",
        (true, false, _) => "16:15",
        (false, true, 352) => "64:27",
        (false, false, 352) => "20:27",
        (false, true, _) => "32:27",
        _ => "8:9",
    };

    /// <summary>
    /// CSS-scrambled packs carry their scrambling bits in the clear: a few hundred sectors spread over the main title
    /// tell whether this copy was decrypted.
    /// </summary>
    private static bool IsEncrypted(DvdSource source, DvdDisc disc, DvdTitleRef main)
    {
        var pgc = disc.TitleSet(main.Vts).Pgcs[main.Pgcn - 1];
        if (pgc.Cells.Count == 0) return false;
        var vobs = source.Vobs(main.Vts, menu: false);
        var first = pgc.Cells[0].FirstSector;
        var last = pgc.Cells[^1].LastSector;
        var buffer = new byte[64 * DvdSource.SectorSize];
        for (var i = 0; i < 4; i++)
        {
            var at = first + (last - first) * i / 4;
            var read = vobs.Read(at, buffer);
            for (var s = 0; s < read; s++)
                if (ProgramStream.IsScrambled(buffer.AsSpan(s * DvdSource.SectorSize, DvdSource.SectorSize))) return true;
        }
        return false;
    }
}
