namespace StroopwafelCast.Core.Recordings;

/// <summary>
/// A recording as conflicts see it: what it needs (<paramref name="Resource"/>, a tuner device or a playlist, of which
/// <paramref name="Capacity"/> can be used at once) and its share of it (<paramref name="Unit"/>: a multiplex for a
/// tuner, a channel for a playlist; recordings of one unit share).
/// </summary>
public sealed record ConflictItem(Guid Id, DateTime Start, DateTime End, string Resource, string Unit, int Capacity);

/// <summary>Recordings that won't all fit: more multiplexes on a tuner device, or channels on a playlist, at once than it has room for.</summary>
public static class RecordingConflicts
{
    public static HashSet<Guid> Find(IReadOnlyList<ConflictItem> items)
    {
        var conflicts = new HashSet<Guid>();
        foreach (var group in items.GroupBy(i => i.Resource))
        {
            var list = group.ToList();
            var capacity = list.Min(i => i.Capacity);
            // Only the moments something starts matter: the count of units only grows then.
            foreach (var moment in list.Select(i => i.Start).Distinct())
            {
                var active = list.Where(i => i.Start <= moment && moment < i.End).ToList();
                if (active.Select(i => i.Unit).Distinct().Count() <= capacity) continue;
                foreach (var item in active) conflicts.Add(item.Id);
            }
        }
        return conflicts;
    }
}
