using System.Buffers.Binary;
using StroopwafelCast.Core.Discs;

namespace StroopwafelCast.Tests.Discs;

/// <summary>
/// Reading cells by angle on a disc built in memory: NAV packs with their VOBU_SRI, so the reader follows an angle's
/// interleaved units and skips the others', as players do. dvdauthor can't author angles, and no real disc with them is
/// at hand.
/// </summary>
public sealed class DvdCellReaderTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"stroopwafelcast-cells-{Guid.NewGuid():N}.vob");

    public void Dispose() => File.Delete(_file);

    private const uint No = NavPack.NoVobu;

    /// <summary>A NAV pack at <paramref name="sector"/>: its VOBU is it plus one data sector.</summary>
    private static byte[] Nav(int sector, double elapsed, uint next, uint oneSecond = No)
    {
        var s = new byte[DvdSource.SectorSize];
        s[0] = 0; s[1] = 0; s[2] = 1; s[3] = 0xBA;
        s[0x26] = 0; s[0x27] = 0; s[0x28] = 1; s[0x29] = 0xBF; s[0x2C] = 0;
        s[0x400] = 0; s[0x401] = 0; s[0x402] = 1; s[0x403] = 0xBF; s[0x406] = 1;
        var dsi = s.AsSpan(0x407);
        BinaryPrimitives.WriteUInt32BigEndian(dsi[0x08..], 1); // vobu_ea: one data sector
        var seconds = (int)elapsed;
        dsi[0x1E] = (byte)(((seconds / 10) << 4) | (seconds % 10));
        dsi[0x1F] = 0x40; // 25 fps, frame 0
        for (var i = 0; i < 19; i++) BinaryPrimitives.WriteUInt32BigEndian(dsi[(0xEE + i * 4)..], No);
        BinaryPrimitives.WriteUInt32BigEndian(dsi[(0xEE + 17 * 4)..], oneSecond); // forward 1 s
        BinaryPrimitives.WriteUInt32BigEndian(dsi[0x13A..], next | 0x80000000); // the flag is masked off
        Mark(s, sector);
        return s;
    }

    private static byte[] Data(int sector)
    {
        var s = new byte[DvdSource.SectorSize];
        s[3] = 0xBA;
        Mark(s, sector);
        return s;
    }

    private static void Mark(byte[] s, int sector) => BinaryPrimitives.WriteInt32BigEndian(s.AsSpan(DvdSource.SectorSize - 4), sector);

    private static int MarkOf(ReadOnlySpan<byte> s) => BinaryPrimitives.ReadInt32BigEndian(s[(DvdSource.SectorSize - 4)..]);

    private static DvdCell Cell(long first, long lastVobu, long last, double duration, int blockMode = 0, int blockType = 0, bool interleaved = false) =>
        new(duration, 0, 0, first, lastVobu, last, blockMode, blockType, interleaved, interleaved, false, 1, 1);

    private static DvdPgc Pgc(params DvdCell[] cells) =>
        new(cells.Sum(c => c.Duration), 25, [1], cells, [], [], [], 0, 0, 0, 0, 0, 0, new int?[8], new DvdSubpictureStreams?[32], []);

    /// <summary>
    /// Sectors 0–11: a two-angle interleaved block, one VOBU (a second) per unit, the angles taking turns: angle 1 at 0, 4,
    /// 8; angle 2 at 2, 6, 10. Sectors 12–15: a plain cell of two VOBUs.
    /// </summary>
    private (SectorReader Vobs, DvdPgc Pgc) TwoAngles()
    {
        var sectors = new List<byte[]>();
        for (var unit = 0; unit < 3; unit++)
        {
            var last = unit == 2;
            sectors.Add(Nav(unit * 4, unit, last ? No : 4, last ? No : 4));
            sectors.Add(Data(unit * 4 + 1));
            sectors.Add(Nav(unit * 4 + 2, unit, last ? No : 4, last ? No : 4));
            sectors.Add(Data(unit * 4 + 3));
        }
        sectors.Add(Nav(12, 0, 2));
        sectors.Add(Data(13));
        sectors.Add(Nav(14, 1, No));
        sectors.Add(Data(15));
        File.WriteAllBytes(_file, sectors.SelectMany(s => s).ToArray());
        var pgc = Pgc(
            Cell(0, 8, 9, 3, blockMode: 1, blockType: 1, interleaved: true),
            Cell(2, 10, 11, 3, blockMode: 3, blockType: 1, interleaved: true),
            Cell(12, 14, 15, 2));
        return (SectorReader.ForFile(_file), pgc);
    }

    private static List<int> ReadAll(DvdCellReader reader)
    {
        var marks = new List<int>();
        var buffer = new byte[8 * DvdSource.SectorSize];
        int read;
        while ((read = reader.Read(buffer, out _)) > 0)
            for (var i = 0; i < read; i++) marks.Add(MarkOf(buffer.AsSpan(i * DvdSource.SectorSize, DvdSource.SectorSize)));
        return marks;
    }

    [Fact]
    public void An_angle_block_plays_one_of_its_cells_and_counts_once_in_the_time()
    {
        var (_, pgc) = TwoAngles();
        Assert.Equal(2, DvdCellReader.AnglesOf(pgc));
        Assert.Equal([(0L, 0.0), (12L, 3.0)], DvdCellReader.CellsOf(pgc, 1).Select(c => (c.Cell.FirstSector, c.Start)));
        Assert.Equal([(2L, 0.0), (12L, 3.0)], DvdCellReader.CellsOf(pgc, 2).Select(c => (c.Cell.FirstSector, c.Start)));
        Assert.Equal(2, DvdCellReader.CellsOf(pgc, 7)[0].Cell.FirstSector); // more than it has: the last
        Assert.Equal(1, DvdCellReader.AnglesOf(Pgc(Cell(0, 0, 1, 1))));
    }

    [Theory]
    [InlineData(1, new[] { 0, 1, 4, 5, 8, 9, 12, 13, 14, 15 })]
    [InlineData(2, new[] { 2, 3, 6, 7, 10, 11, 12, 13, 14, 15 })]
    public void Reads_only_its_angles_units(int angle, int[] expected)
    {
        var (vobs, pgc) = TwoAngles();
        Assert.Equal(expected, ReadAll(new DvdCellReader(vobs, DvdCellReader.CellsOf(pgc, angle))));
    }

    [Fact]
    public void A_start_inside_the_block_lands_in_its_angles_unit()
    {
        var (vobs, pgc) = TwoAngles();
        var reader = new DvdCellReader(vobs, DvdCellReader.CellsOf(pgc, 2));
        var cell = reader.CellAt(1.5);
        Assert.Equal(0, cell);
        var nav = reader.Locate(cell, 1.5, hint: 4)!; // the time map's sector is angle 1's: not trusted here
        Assert.Equal(6, nav.Sector);
        Assert.Equal(1, nav.CellElapsed);
        reader.Seek(cell, nav.Sector);
        Assert.Equal([6, 7, 10, 11, 12, 13, 14, 15], ReadAll(reader));

        // In the plain cell after the block, by the time map's hint.
        var later = reader.Locate(reader.CellAt(4.2), 4.2, hint: 14)!;
        Assert.Equal(14, later.Sector);
    }

    [Fact]
    public void Seamless_branching_follows_its_own_units()
    {
        // One cut's cell interleaved with the other's (not an angle block): units of this cut at 0, 4, 8.
        var (vobs, _) = TwoAngles();
        var pgc = Pgc(Cell(0, 8, 9, 3, interleaved: true), Cell(12, 14, 15, 2));
        Assert.Equal(1, DvdCellReader.AnglesOf(pgc));
        Assert.Equal([0, 1, 4, 5, 8, 9, 12, 13, 14, 15], ReadAll(new DvdCellReader(vobs, DvdCellReader.CellsOf(pgc, 1))));
    }

    [Fact]
    public void A_plain_cell_is_read_straight_through()
    {
        var (vobs, _) = TwoAngles();
        var reader = new DvdCellReader(vobs, DvdCellReader.CellsOf(Pgc(Cell(12, 14, 15, 2)), 1));
        Assert.Equal([12, 13, 14, 15], ReadAll(reader));
    }
}
