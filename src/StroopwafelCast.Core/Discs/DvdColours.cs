namespace StroopwafelCast.Core.Discs;

public static class DvdColours
{
    /// <summary>A palette entry (0x00YYCrCb, ITU-R BT.601 studio range) as "rrggbb".</summary>
    public static string Rgb(uint ycrcb)
    {
        double y = (ycrcb >> 16) & 0xFF, cr = (ycrcb >> 8) & 0xFF, cb = ycrcb & 0xFF;
        static int Clamp(double v) => (int)Math.Clamp(Math.Round(v), 0, 255);
        var r = Clamp(1.164 * (y - 16) + 1.596 * (cr - 128));
        var g = Clamp(1.164 * (y - 16) - 0.813 * (cr - 128) - 0.391 * (cb - 128));
        var b = Clamp(1.164 * (y - 16) + 2.018 * (cb - 128));
        return $"{r:x2}{g:x2}{b:x2}";
    }

    /// <summary>
    /// The physical subpicture stream (0–31) of logical stream <paramref name="logical"/> for this picture: the 16:9
    /// one for a widescreen title, else the 4:3 one. Null when the PGC doesn't offer it.
    /// </summary>
    public static int? Physical(DvdPgc pgc, DvdVideoAttributes video, int logical) =>
        logical >= 0 && logical < pgc.SubpictureStreams.Count && pgc.SubpictureStreams[logical] is { } s
            ? (video.Widescreen ? s.Wide : s.Normal)
            : null;
}
