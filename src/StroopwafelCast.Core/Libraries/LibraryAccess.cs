namespace StroopwafelCast.Core.Libraries;

/// <summary>
/// What one person sees and plays: their libraries, Live TV (with its recordings) and Radio. The database context of
/// their requests carries it (<see cref="Data.StroopwafelCastDbContext.Access"/>), and its query filters apply it.
/// </summary>
/// <param name="Libraries">The libraries they have, or null for all of them (also ones added later).</param>
public sealed record LibraryAccess(IReadOnlyList<Guid>? Libraries, bool LiveTv, bool Radio)
{
    /// <summary>Administrators and the server's own work (scans, metadata, recording).</summary>
    public static LibraryAccess Everything { get; } = new(null, true, true);

    /// <summary>A request nobody is signed in to.</summary>
    public static LibraryAccess Nothing { get; } = new([], false, false);

    public bool IsEverything => Libraries is null && LiveTv && Radio;
}
