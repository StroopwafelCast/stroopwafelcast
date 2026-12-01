using System.Buffers.Binary;

namespace StroopwafelCast.Core.Discs;

/// <summary>
/// A navigation pack: the first sector of every VOBU (about half a second). Its PCI carries the VOBU's times and the
/// menu's buttons (highlight information, HLI); its DSI the cell's elapsed time and where the VOBU ends. PTMs are
/// 90 kHz ticks.
/// </summary>
public sealed record NavPack(
    long Sector,
    uint VobuStartPtm,
    uint VobuEndPtm,
    double CellElapsed,
    int VobId,
    int CellId,
    long VobuEnd,
    NavHighlight? Highlight,
    int HighlightStatus)
{
    private const int PciAt = 0x2D;
    private const int DsiAt = 0x407;

    /// <summary>VOBU_SRI's "no VOBU there" (the end of the cell), after masking the flags.</summary>
    public const uint NoVobu = 0x3FFFFFFF;

    /// <summary>
    /// VOBU_SRI's next VOBU, relative to <see cref="Sector"/> (flags masked; <see cref="NoVobu"/> at the cell's end). In
    /// an interleaved block it stays on this angle's (or this cut's) units and skips the others'.
    /// </summary>
    public uint NextVobu { get; init; } = NoVobu;

    /// <summary>
    /// VOBU_SRI's forward addresses, relative to <see cref="Sector"/> (flags masked), to the VOBUs
    /// <see cref="ForwardSeconds"/> ahead, on this angle like <see cref="NextVobu"/>.
    /// </summary>
    public IReadOnlyList<uint> Forward { get; init; } = [];

    /// <summary>How far ahead each of <see cref="Forward"/> points (half-second steps: 240, 120, 60, 20, 15 … 1).</summary>
    public static readonly double[] ForwardSeconds = [120, 60, 30, 10, 7.5, 7, 6.5, 6, 5.5, 5, 4.5, 4, 3.5, 3, 2.5, 2, 1.5, 1, 0.5];

    /// <summary>True when the sector is a NAV pack (pack header, system header, PCI then DSI private stream 2).</summary>
    public static bool Is(ReadOnlySpan<byte> s) =>
        s.Length >= DvdSource.SectorSize && s[0] == 0 && s[1] == 0 && s[2] == 1 && s[3] == 0xBA &&
        s[0x26] == 0 && s[0x27] == 0 && s[0x28] == 1 && s[0x29] == 0xBF && s[0x2C] == 0 &&
        s[0x400] == 0 && s[0x401] == 0 && s[0x402] == 1 && s[0x403] == 0xBF && s[0x406] == 1;

    /// <summary>Parses a NAV pack sector found at <paramref name="sector"/> of its VOB set.</summary>
    public static NavPack Parse(ReadOnlySpan<byte> s, long sector)
    {
        var pci = s.Slice(PciAt, 0x3D4 - 1);
        var dsi = s.Slice(DsiAt, 0x3FA - 1);
        var start = BinaryPrimitives.ReadUInt32BigEndian(pci[0x0C..]);
        var end = BinaryPrimitives.ReadUInt32BigEndian(pci[0x10..]);
        var vobuEa = BinaryPrimitives.ReadUInt32BigEndian(dsi[0x08..]);
        var vobId = BinaryPrimitives.ReadUInt16BigEndian(dsi[0x18..]);
        var cellId = dsi[0x1B];
        var (elapsed, _) = IfoReader.Time(dsi[0x1C], dsi[0x1D], dsi[0x1E], dsi[0x1F]);
        var status = BinaryPrimitives.ReadUInt16BigEndian(pci[0x60..]) & 3;
        // VOBU_SRI after DSI_GI (0x20), SML_PBI (0x94) and SML_AGLI (0x36): next video, 19 forward, next, previous, …
        var forward = new uint[19];
        for (var i = 0; i < forward.Length; i++) forward[i] = BinaryPrimitives.ReadUInt32BigEndian(dsi[(0xEE + i * 4)..]) & NoVobu;
        return new NavPack(sector, start, end, elapsed, vobId, cellId, sector + vobuEa, status == 0 ? null : ParseHighlight(pci), status)
        {
            NextVobu = BinaryPrimitives.ReadUInt32BigEndian(dsi[0x13A..]) & NoVobu,
            Forward = forward,
        };
    }

    private static NavHighlight ParseHighlight(ReadOnlySpan<byte> pci)
    {
        var h = pci[0x60..];
        var startPtm = BinaryPrimitives.ReadUInt32BigEndian(h[2..]);
        var endPtm = BinaryPrimitives.ReadUInt32BigEndian(h[6..]);
        var selectEndPtm = BinaryPrimitives.ReadUInt32BigEndian(h[10..]);
        var mode = BinaryPrimitives.ReadUInt16BigEndian(h[14..]);
        var groupCount = (mode >> 12) & 3;
        int[] groupTypes = [(mode >> 8) & 7, (mode >> 4) & 7, mode & 7];
        var offset = h[16];
        var buttonCount = h[17];
        var numericCount = h[18];
        var forcedSelect = h[20];
        var forcedActivate = h[21];

        var colours = new NavColours[3];
        for (var i = 0; i < 3; i++)
            colours[i] = new NavColours(BinaryPrimitives.ReadUInt32BigEndian(h[(22 + i * 8)..]),
                BinaryPrimitives.ReadUInt32BigEndian(h[(26 + i * 8)..]));

        var groups = new List<NavButtonGroup>();
        var count = Math.Max(1, groupCount);
        var perGroup = 36 / count;
        for (var g = 0; g < count; g++)
        {
            var buttons = new List<NavButton>();
            for (var i = 0; i < Math.Min((int)buttonCount, perGroup); i++)
            {
                var bi = h.Slice(46 + (g * perGroup + i) * 18, 18);
                buttons.Add(new NavButton(
                    Number: i + 1,
                    ColourTable: bi[0] >> 6,
                    X1: ((bi[0] & 0x3F) << 4) | (bi[1] >> 4),
                    X2: ((bi[1] & 0x03) << 8) | bi[2],
                    AutoAction: (bi[3] >> 6) != 0,
                    Y1: ((bi[3] & 0x3F) << 4) | (bi[4] >> 4),
                    Y2: ((bi[4] & 0x03) << 8) | bi[5],
                    Up: bi[6] & 0x3F,
                    Down: bi[7] & 0x3F,
                    Left: bi[8] & 0x3F,
                    Right: bi[9] & 0x3F,
                    Command: bi.Slice(10, 8).ToArray()));
            }
            groups.Add(new NavButtonGroup(groupCount == 0 ? 0 : groupTypes[g], buttons));
        }
        return new NavHighlight(startPtm, endPtm, selectEndPtm, offset, numericCount, forcedSelect, forcedActivate, colours, groups);
    }
}

/// <summary>
/// The buttons of a menu from <see cref="StartPtm"/> to <see cref="EndPtm"/> (0xFFFFFFFF: to the end of the still).
/// Groups are the same buttons laid out per display: <see cref="NavButtonGroup.DisplayType"/> 0 normal (4:3), 1 wide
/// (16:9), 2 letterbox, 4 pan-scan.
/// </summary>
public sealed record NavHighlight(
    uint StartPtm,
    uint EndPtm,
    uint SelectEndPtm,
    int ButtonOffset,
    int NumericButtons,
    int ForcedSelect,
    int ForcedActivate,
    IReadOnlyList<NavColours> Colours,
    IReadOnlyList<NavButtonGroup> Groups);

/// <summary>
/// A colour table: each 32-bit value is 4 palette indices then 4 contrasts (0–15), for pixel indices 3, 2, 1, 0 from
/// the top nibble down.
/// </summary>
public sealed record NavColours(uint Select, uint Action);

public sealed record NavButtonGroup(int DisplayType, IReadOnlyList<NavButton> Buttons);

/// <summary>A button: its rectangle in storage pixels (inclusive), neighbours (button numbers) and its command.</summary>
public sealed record NavButton(
    int Number,
    int ColourTable,
    int X1,
    int X2,
    bool AutoAction,
    int Y1,
    int Y2,
    int Up,
    int Down,
    int Left,
    int Right,
    byte[] Command);
