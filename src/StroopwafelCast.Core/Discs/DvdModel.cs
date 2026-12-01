namespace StroopwafelCast.Core.Discs;

/// <summary>A DVD-Video disc as its info files (IFO) describe it. Times are seconds.</summary>
public sealed record DvdDisc(DvdVmg Vmg, IReadOnlyList<DvdTitleSet> TitleSets)
{
    /// <summary>Title set <paramref name="vts"/> (1-based).</summary>
    public DvdTitleSet TitleSet(int vts) =>
        vts >= 1 && vts <= TitleSets.Count ? TitleSets[vts - 1] : throw new DvdException($"The disc has no title set {vts}.");

    /// <summary>The title PGC a title (1-based, from the VMG's title table) starts with.</summary>
    public (DvdTitleSet Vts, DvdPgc Pgc, int Pgcn)? TitlePgc(int title)
    {
        if (title < 1 || title > Vmg.Titles.Count) return null;
        var entry = Vmg.Titles[title - 1];
        if (entry.Vts < 1 || entry.Vts > TitleSets.Count) return null;
        var vts = TitleSets[entry.Vts - 1];
        if (entry.VtsTitle < 1 || entry.VtsTitle > vts.Parts.Count) return null;
        var parts = vts.Parts[entry.VtsTitle - 1];
        if (parts.Count == 0) return null;
        var pgcn = parts[0].Pgcn;
        return pgcn >= 1 && pgcn <= vts.Pgcs.Count ? (vts, vts.Pgcs[pgcn - 1], pgcn) : null;
    }

    /// <summary>
    /// The main title: the longest title in the title table. Its total length counts every PGC its chapters go
    /// through (a film split over PGCs, which some discs do).
    /// </summary>
    public int? MainTitle()
    {
        int? best = null;
        double longest = 0;
        for (var t = 1; t <= Vmg.Titles.Count; t++)
        {
            var length = TitleLength(t);
            if (length > longest + 1) (best, longest) = (t, length);
        }
        return best;
    }

    public double TitleLength(int title)
    {
        if (title < 1 || title > Vmg.Titles.Count) return 0;
        var entry = Vmg.Titles[title - 1];
        if (entry.Vts < 1 || entry.Vts > TitleSets.Count) return 0;
        var vts = TitleSets[entry.Vts - 1];
        if (entry.VtsTitle < 1 || entry.VtsTitle > vts.Parts.Count) return 0;
        return vts.Parts[entry.VtsTitle - 1].Select(p => p.Pgcn).Distinct()
            .Where(n => n >= 1 && n <= vts.Pgcs.Count).Sum(n => vts.Pgcs[n - 1].Duration);
    }
}

/// <summary>The video manager (VIDEO_TS.IFO): first play, the title table and the top-level menus.</summary>
public sealed record DvdVmg(
    DvdPgc? FirstPlay,
    IReadOnlyList<DvdTitleEntry> Titles,
    IReadOnlyList<DvdMenuLanguage> Menus,
    DvdVideoAttributes MenuVideo,
    IReadOnlyList<DvdAudioAttributes> MenuAudio,
    int TitleSetCount,
    int RegionMask);

/// <summary>One title of the disc's title table.</summary>
public sealed record DvdTitleEntry(int Vts, int VtsTitle, int Parts, int Angles, int PlaybackType);

/// <summary>A title set (VTS_nn_0.IFO): its menus, its program chains, and the titles' chapters (parts).</summary>
public sealed record DvdTitleSet(
    int Number,
    IReadOnlyList<DvdMenuLanguage> Menus,
    IReadOnlyList<DvdPgc> Pgcs,
    IReadOnlyList<IReadOnlyList<DvdPart>> Parts,
    DvdVideoAttributes Video,
    IReadOnlyList<DvdAudioAttributes> Audio,
    IReadOnlyList<DvdSubpictureAttributes> Subpictures,
    DvdVideoAttributes MenuVideo,
    IReadOnlyList<DvdAudioAttributes> MenuAudio,
    IReadOnlyList<DvdTimeMap> TimeMaps);

/// <summary>A chapter of a title: the PGC and program it starts at (both 1-based).</summary>
public sealed record DvdPart(int Pgcn, int Pgn);

/// <summary>The menus of one language. <see cref="DvdMenuPgc.MenuType"/>: 2 title, 3 root, 4 subpicture, 5 audio, 6 angle, 7 chapters.</summary>
public sealed record DvdMenuLanguage(string Language, IReadOnlyList<DvdMenuPgc> Pgcs);

public sealed record DvdMenuPgc(DvdPgc Pgc, int MenuType, bool Entry);

/// <summary>
/// A program chain: commands around a list of cells grouped into programs. Commands are kept raw (8 bytes each): the
/// virtual machine in the browser decodes them.
/// </summary>
public sealed record DvdPgc(
    double Duration,
    double FrameRate,
    IReadOnlyList<int> ProgramCells,
    IReadOnlyList<DvdCell> Cells,
    IReadOnlyList<byte[]> PreCommands,
    IReadOnlyList<byte[]> PostCommands,
    IReadOnlyList<byte[]> CellCommands,
    int NextPgcn,
    int PrevPgcn,
    int GoUpPgcn,
    int StillTime,
    int PlaybackMode,
    uint ProhibitedOps,
    IReadOnlyList<int?> AudioStreams,
    IReadOnlyList<DvdSubpictureStreams?> SubpictureStreams,
    IReadOnlyList<uint> Palette)
{
    /// <summary>The time a cell starts at within the PGC. An angle block counts once; each angle's cell starts with it.</summary>
    public double CellStart(int cellIndex)
    {
        while (cellIndex > 0 && cellIndex < Cells.Count && OtherAngle(Cells[cellIndex])) cellIndex--;
        return Cells.Take(cellIndex).Where(c => !OtherAngle(c)).Sum(c => c.Duration);
    }

    private static bool OtherAngle(DvdCell cell) => cell.BlockType == 1 && cell.BlockMode is 2 or 3;

    /// <summary>The time a program (1-based) starts at within the PGC.</summary>
    public double ProgramStart(int pgn) =>
        pgn >= 1 && pgn <= ProgramCells.Count ? CellStart(ProgramCells[pgn - 1] - 1) : 0;
}

/// <summary>
/// A cell: a run of VOBUs, sectors relative to its VOB set. <see cref="StillTime"/>: 0 none, 1–254 seconds, 255
/// until a button is pressed. <see cref="Command"/>: the cell command (1-based) run after it, 0 none.
/// </summary>
public sealed record DvdCell(
    double Duration,
    int StillTime,
    int Command,
    long FirstSector,
    long LastVobuSector,
    long LastSector,
    int BlockMode,
    int BlockType,
    bool Seamless,
    bool Interleaved,
    bool StcDiscontinuity,
    int VobId,
    int CellId);

/// <summary>Logical subpicture stream → physical stream number (0–31) per display mode.</summary>
public sealed record DvdSubpictureStreams(int Normal, int Wide, int Letterbox, int PanScan);

public sealed record DvdVideoAttributes(bool Mpeg2, bool Pal, bool Widescreen, int Width, int Height, bool Letterboxed)
{
    public static readonly DvdVideoAttributes Unknown = new(true, true, false, 720, 576, false);
}

/// <summary>Coding: ac3, mpeg1, mpeg2, lpcm, dts, sdds. Extension: 1 normal, 2 visually impaired, 3/4 director's comments.</summary>
public sealed record DvdAudioAttributes(string Coding, int Channels, string? Language, int Extension, int SampleRate);

/// <summary>Extension: 1 normal, 2 large, 3 children, 5–7 captions, 9 forced, 13–15 director's comments.</summary>
public sealed record DvdSubpictureAttributes(string? Language, int Extension);

/// <summary>A title PGC's time map: the sector (relative to the title VOBs) of the VOBU at every <see cref="Unit"/> seconds.</summary>
public sealed record DvdTimeMap(int Unit, IReadOnlyList<long> Sectors);
