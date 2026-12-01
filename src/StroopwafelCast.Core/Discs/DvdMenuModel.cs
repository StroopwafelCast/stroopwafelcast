namespace StroopwafelCast.Core.Discs;

/// <summary>
/// A prepared menu cell, as the menu page in the browser shows it: the picture (a still image, or a clip for a motion
/// menu), its music, the buttons over time and the overlay bitmaps they recolour. Times are seconds from the cell's
/// start; coordinates are the disc's storage pixels (<see cref="StorageWidth"/> × <see cref="StorageHeight"/>), the
/// picture is <see cref="Width"/> × <see cref="Height"/> (square pixels, the display shape).
/// </summary>
public sealed record DvdMenuCell(
    string Key,
    double Duration,
    bool Still,
    string? Picture,
    string? Audio,
    int Width,
    int Height,
    int StorageWidth,
    int StorageHeight,
    IReadOnlyList<DvdMenuHighlight> Highlights,
    IReadOnlyList<DvdMenuOverlay> Overlays);

/// <summary>
/// The buttons from <see cref="Start"/> to <see cref="End"/> (null: to the end of the cell and its still). Selecting
/// stops at <see cref="SelectEnd"/>. <see cref="ForcedSelect"/>/<see cref="ForcedActivate"/>: a button number, 0 none.
/// </summary>
public sealed record DvdMenuHighlight(
    double Start,
    double? End,
    double? SelectEnd,
    int ForcedSelect,
    int ForcedActivate,
    IReadOnlyList<DvdMenuColours> Colours,
    IReadOnlyList<DvdMenuButtonGroup> Groups);

/// <summary>
/// A colour table: 4 palette indices then 4 contrasts (0–15), for overlay pixel values 3, 2, 1, 0 from the top
/// nibble down, when a button is selected and when it's activated.
/// </summary>
public sealed record DvdMenuColours(long Select, long Action);

/// <summary>The buttons laid out for one display: 0 normal (4:3), 1 wide (16:9), 2 letterbox, 4 pan-scan.</summary>
public sealed record DvdMenuButtonGroup(int DisplayType, IReadOnlyList<DvdMenuButton> Buttons);

/// <summary>A button: its rectangle (inclusive), colour table (1–3, 0 none), neighbours and command (16 hex digits).</summary>
public sealed record DvdMenuButton(
    int Number,
    int ColourTable,
    int X1,
    int Y1,
    int X2,
    int Y2,
    bool AutoAction,
    int Up,
    int Down,
    int Left,
    int Right,
    string Command);

/// <summary>
/// An overlay bitmap of subpicture stream <see cref="Stream"/> (0–31), shown from <see cref="Start"/> to
/// <see cref="End"/>: pixel values 0–3 run-length encoded in <see cref="Pixels"/> (base64 of (value, run − 1) byte
/// pairs, rows top to bottom). Outside a highlighted button a pixel shows palette entry <see cref="Colours"/>[v] at
/// alpha <see cref="Contrasts"/>[v] / 15.
/// </summary>
public sealed record DvdMenuOverlay(
    int Stream,
    double Start,
    double? End,
    bool Forced,
    int X,
    int Y,
    int Width,
    int Height,
    IReadOnlyList<int> Colours,
    IReadOnlyList<int> Contrasts,
    string Pixels);
