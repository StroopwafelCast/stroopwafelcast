namespace StroopwafelCast.Core.Discs;

/// <summary>A title of a disc besides the film: its number in the disc's title table, its PGC, length and chapters.</summary>
public sealed record DvdExtra(int Number, DvdTitleRef Title, double Duration, int Chapters);

/// <summary>
/// A disc's other titles, for the item page (DVDs don't name their titles, so they're told apart by length): every title
/// in the title table but the main one, at least <c>minSeconds</c> long (warnings, logos and menus' links are shorter),
/// leaving out the ones that are mostly the film (another cut, the film with another sound, "play all") and listing
/// titles with the same cells once.
/// </summary>
public static class DvdExtras
{
    public static List<DvdExtra> Of(DvdDisc disc, double minSeconds)
    {
        var extras = new List<DvdExtra>();
        var main = DvdProbe.MainTitle(disc);
        var film = main is { } m ? Ranges(disc.TitleSet(m.Vts).Pgcs[m.Pgcn - 1]) : [];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var t = 1; t <= disc.Vmg.Titles.Count; t++)
        {
            if (disc.TitlePgc(t) is not { } found) continue;
            var title = new DvdTitleRef(found.Vts.Number, found.Pgcn);
            if (title == main) continue;
            var length = disc.TitleLength(t);
            if (length < minSeconds) continue;
            var ranges = Ranges(found.Pgc);
            if (!seen.Add($"{title.Vts}:{string.Join(',', ranges.Select(r => r.First))}")) continue;
            if (main is { } mm && mm.Vts == title.Vts)
            {
                var own = ranges.Sum(r => r.Last - r.First + 1);
                var shared = ranges.Sum(r => film.Sum(f => Math.Max(0, Math.Min(r.Last, f.Last) - Math.Max(r.First, f.First) + 1)));
                if (own > 0 && shared * 2 > own) continue;
            }
            var entry = disc.Vmg.Titles[t - 1];
            var chapters = entry.VtsTitle >= 1 && entry.VtsTitle <= found.Vts.Parts.Count ? found.Vts.Parts[entry.VtsTitle - 1].Count : 0;
            extras.Add(new DvdExtra(t, title, Math.Round(length, 1), chapters));
        }
        return extras;
    }

    /// <summary>The sectors a PGC plays (its first angle).</summary>
    private static List<(long First, long Last)> Ranges(DvdPgc pgc) =>
        DvdCellReader.CellsOf(pgc, 1).Select(c => (c.Cell.FirstSector, c.Cell.LastSector)).ToList();
}
