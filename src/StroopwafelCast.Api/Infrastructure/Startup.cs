namespace StroopwafelCast.Api.Infrastructure;

internal static class Startup
{
    /// <summary>
    /// How long scans and the background jobs wait after a start: the first pages open without them in the way, and
    /// <see cref="LibraryHealthService"/> has checked the folders, so a share that isn't mounted yet is skipped.
    /// </summary>
    public static readonly TimeSpan JobsDelay = TimeSpan.FromSeconds(15);
}
