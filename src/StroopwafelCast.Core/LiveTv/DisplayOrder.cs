namespace StroopwafelCast.Core.LiveTv;

/// <summary>
/// The admin's order of channels and stations (drag and drop). A move says "put this one after that one" (or first),
/// so it means the same in a filtered list; the whole order is then written as 1..n.
/// </summary>
public static class DisplayOrder
{
    /// <summary>
    /// <paramref name="current"/> (the list as shown, all of it) with <paramref name="id"/> moved right after
    /// <paramref name="after"/>, or to the front when that's null. Null when either isn't in the list.
    /// </summary>
    public static List<Guid>? Move(IReadOnlyList<Guid> current, Guid id, Guid? after)
    {
        if (!current.Contains(id)) return null;
        if (after == id) return current.ToList();
        var order = current.Where(x => x != id).ToList();
        var index = 0;
        if (after is { } a)
        {
            index = order.IndexOf(a) + 1;
            if (index == 0) return null;
        }
        order.Insert(index, id);
        return order;
    }
}
