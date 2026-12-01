namespace StroopwafelCast.Core.Discs;

/// <summary>
/// Reads a title PGC's cells in play order, for one angle. A plain cell is read straight through. An interleaved cell
/// (an angle block, or seamless branching: two cuts of a film sharing their common scenes) holds the other angles' (or
/// the other cut's) units between its own, so it's read VOBU by VOBU, each NAV pack's "next VOBU" (VOBU_SRI) leading to
/// the next one of this angle, as players do.
/// </summary>
public sealed class DvdCellReader
{
    private readonly SectorReader _vobs;
    private readonly byte[] _nav = new byte[DvdSource.SectorSize];
    private int _cell;
    private long _sector;
    private long _runEnd = -1;
    private NavPack? _vobu;
    private bool _placed;

    public DvdCellReader(SectorReader vobs, IReadOnlyList<(DvdCell Cell, double Start)> cells)
    {
        _vobs = vobs;
        Cells = cells;
    }

    /// <summary>The sector the last <see cref="Read"/> began at (in its cell's VOB set).</summary>
    public long LastRead { get; private set; } = -1;

    /// <summary>The cells played, with their start times in the title.</summary>
    public IReadOnlyList<(DvdCell Cell, double Start)> Cells { get; }

    /// <summary>
    /// The cells of a PGC as played at <paramref name="angle"/> (1–9): of an angle block its nth cell (the last when the
    /// block has fewer), every other cell as it is. An angle block counts once in the title's time.
    /// </summary>
    public static List<(DvdCell Cell, double Start)> CellsOf(DvdPgc pgc, int angle)
    {
        var list = new List<(DvdCell, double)>();
        var at = 0.0;
        for (var i = 0; i < pgc.Cells.Count; i++)
        {
            var cell = pgc.Cells[i];
            if (cell.BlockType == 1 && cell.BlockMode == 1)
            {
                // The block: from its first cell up to its last (mode 3), or until it's broken off.
                var block = new List<DvdCell> { cell };
                while (i + 1 < pgc.Cells.Count && pgc.Cells[i + 1] is { BlockType: 1, BlockMode: 2 or 3 } next)
                {
                    block.Add(next);
                    i++;
                    if (next.BlockMode == 3) break;
                }
                cell = block[Math.Clamp(angle, 1, block.Count) - 1];
            }
            else if (cell.BlockType == 1 && cell.BlockMode is 2 or 3)
            {
                continue; // a block without its first cell: nothing sensible to play
            }
            list.Add((cell, at));
            at += cell.Duration;
        }
        return list;
    }

    /// <summary>How many angles a PGC's angle blocks have (1 without any).</summary>
    public static int AnglesOf(DvdPgc pgc)
    {
        int most = 1, run = 0;
        foreach (var cell in pgc.Cells)
        {
            run = cell.BlockType == 1 && cell.BlockMode is 1 or 2 or 3 ? (cell.BlockMode == 1 ? 1 : run + 1) : 0;
            most = Math.Max(most, run);
        }
        return most;
    }

    /// <summary>The index of the cell played at <paramref name="time"/> (seconds into the title).</summary>
    public int CellAt(double time)
    {
        var index = Cells.ToList().FindLastIndex(c => c.Start <= time + 0.001);
        return Math.Max(0, index);
    }

    /// <summary>
    /// The VOBU of cell <paramref name="index"/> at or before <paramref name="time"/> (seconds into the title): its NAV
    /// pack, or null when the cell has none where expected. <paramref name="hint"/>: a sector at or before it in a plain
    /// cell (from the title's time map), so the walk starts close by.
    /// </summary>
    public NavPack? Locate(int index, double time, long? hint = null)
    {
        var (cell, cellStart) = Cells[index];
        var wanted = time - cellStart;
        // The time map points into angle 1's units; in an interleaved cell the walk starts at the cell's own first VOBU.
        var nav = !cell.Interleaved && hint is { } h && h > cell.FirstSector && h <= cell.LastVobuSector ? ReadNav(h) : null;
        if (nav is null || nav.CellElapsed > wanted + 0.001) nav = ReadNav(cell.FirstSector);
        if (nav is null) return null;
        for (var guard = 0; guard < 100_000; guard++)
        {
            NavPack? ahead = null;
            // In an interleaved cell, jump ahead as far as fits (each VOBU is a read of its own); one VOBU at a time else.
            if (cell.Interleaved)
            {
                for (var j = 0; j < nav.Forward.Count && ahead is null; j++)
                {
                    if (NavPack.ForwardSeconds[j] > wanted - nav.CellElapsed + 0.5) continue;
                    var offset = nav.Forward[j];
                    if (offset is 0 or NavPack.NoVobu) continue;
                    var candidate = ReadNav(nav.Sector + offset);
                    if (candidate is not null && candidate.CellElapsed <= wanted + 0.001 && candidate.CellElapsed > nav.CellElapsed &&
                        candidate.Sector <= cell.LastVobuSector)
                        ahead = candidate;
                }
            }
            if (ahead is null)
            {
                var next = NextSector(nav, cell);
                if (next is null) break;
                var after = ReadNav(next.Value);
                if (after is null || after.CellElapsed > wanted + 0.001) break;
                ahead = after;
            }
            nav = ahead;
        }
        return nav;
    }

    /// <summary>Starts reading at the VOBU whose NAV pack is at <paramref name="sector"/> in cell <paramref name="index"/>.</summary>
    public void Seek(int index, long sector)
    {
        _cell = index;
        _sector = sector;
        _runEnd = -1;
        _vobu = null;
        _placed = true;
    }

    /// <summary>
    /// Reads the next sectors (up to <c>buffer.Length / 2048</c>, never across a cell) into <paramref name="buffer"/>;
    /// <paramref name="cell"/> is the cell they're from. 0 at the title's end (or where the VOBs end early).
    /// </summary>
    public int Read(Span<byte> buffer, out int cell)
    {
        var wanted = buffer.Length / DvdSource.SectorSize;
        while (_cell < Cells.Count)
        {
            var current = Cells[_cell].Cell;
            if (!_placed)
            {
                Seek(_cell, current.FirstSector);
            }
            if (!current.Interleaved)
            {
                if (_sector > current.LastSector)
                {
                    NextCell();
                    continue;
                }
                var count = (int)Math.Min(wanted, current.LastSector - _sector + 1);
                var read = _vobs.Read(_sector, buffer[..(count * DvdSource.SectorSize)]);
                cell = _cell;
                LastRead = _sector;
                _sector += read;
                return read;
            }

            if (_sector > _runEnd)
            {
                // The next VOBU of this angle: where a seek put us, else after the one just read.
                long? next = _vobu is null ? _sector : NextSector(_vobu, current);
                var nav = next is { } at && at <= current.LastVobuSector ? ReadNav(at) : null;
                if (nav is null)
                {
                    NextCell();
                    continue;
                }
                _vobu = nav;
                _sector = nav.Sector;
                _runEnd = Math.Min(nav.VobuEnd, current.LastSector);
            }
            var n = (int)Math.Min(wanted, _runEnd - _sector + 1);
            var got = _vobs.Read(_sector, buffer[..(n * DvdSource.SectorSize)]);
            cell = _cell;
            LastRead = _sector;
            _sector += got;
            if (got < n) _runEnd = _sector - 1; // a short file: end this VOBU there
            return got;
        }
        cell = Cells.Count;
        return 0;
    }

    private void NextCell()
    {
        _cell++;
        _placed = false;
        _vobu = null;
        _runEnd = -1;
    }

    /// <summary>The sector of the VOBU after <paramref name="nav"/> in its cell, or null at the cell's end.</summary>
    private static long? NextSector(NavPack nav, DvdCell cell)
    {
        long next;
        if (cell.Interleaved)
        {
            if (nav.NextVobu is 0 or NavPack.NoVobu) return null;
            next = nav.Sector + nav.NextVobu;
        }
        else next = nav.VobuEnd + 1;
        return next <= cell.LastVobuSector ? next : null;
    }

    private NavPack? ReadNav(long sector)
    {
        if (sector < 0 || _vobs.Read(sector, _nav) == 0 || !NavPack.Is(_nav)) return null;
        return NavPack.Parse(_nav, sector);
    }
}
