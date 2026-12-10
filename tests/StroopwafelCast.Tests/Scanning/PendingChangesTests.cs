using StroopwafelCast.Core.Scanning;

namespace StroopwafelCast.Tests.Scanning;

/// <summary>When a watched library's changes have settled: quiet, and nothing that was added still growing.</summary>
public sealed class PendingChangesTests
{
    private static readonly WatchTiming Timing = new(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(30));
    private static readonly DateTime T0 = new(2026, 11, 11, 20, 0, 0, DateTimeKind.Utc);

    private readonly Dictionary<string, Fingerprint> _disk = [];

    private Fingerprint? Look(string path) => _disk.TryGetValue(path, out var f) ? f : null;

    private static DateTime At(double seconds) => T0.AddSeconds(seconds);

    /// <summary>Checks once a second from <paramref name="from"/> to <paramref name="to"/>; returns the first second it was ready.</summary>
    private double? ReadyBetween(PendingChanges changes, double from, double to, Action<double>? eachSecond = null)
    {
        for (var s = from; s <= to; s++)
        {
            eachSecond?.Invoke(s);
            if (changes.Check(At(s), Look, Timing)) return s;
        }
        return null;
    }

    [Fact]
    public void A_file_moved_in_is_ready_once_it_is_quiet()
    {
        _disk["/films/A (2020)/A.mkv"] = new(4_000_000_000, 1, 1);
        var changes = new PendingChanges(At(0));
        changes.Seen(At(0), "/films/A (2020)/A.mkv");

        // Sampled from the first check on and never changed: the quiet time is all it waits.
        Assert.Equal(10, ReadyBetween(changes, 1, 60));
    }

    [Fact]
    public void A_copy_that_keeps_growing_without_events_holds_the_scan()
    {
        // A writer whose writes don't reach us as events: only the size says the copy is still running.
        var path = "/series/Show/Season 1/Show S01E01.mkv";
        _disk[path] = new(0, 0, 1);
        var changes = new PendingChanges(At(0));
        changes.Seen(At(0), path);

        // Grows every second for 30 s (each check sees a new size); then it's done.
        var ready = ReadyBetween(changes, 1, 60, s =>
        {
            if (s <= 30) _disk[path] = new((long)s * 100_000_000, (long)s, 1);
        });

        // Unchanged since the check at 30 s: ready 5 s later, never while it grew.
        Assert.Equal(35, ready);
    }

    [Fact]
    public void A_short_stall_in_a_copy_is_not_the_end()
    {
        var path = "/films/B (2021)/B.mkv";
        _disk[path] = new(1, 1, 1);
        var changes = new PendingChanges(At(0));
        changes.Seen(At(0), path);

        // Grows until 12 s, stalls 4 s (under Settle), grows again until 20 s.
        var ready = ReadyBetween(changes, 1, 60, s =>
        {
            if (s is <= 12 or (> 16 and <= 20)) _disk[path] = new((long)s, (long)s, 1);
        });

        Assert.Equal(25, ready);
    }

    [Fact]
    public void Events_keep_it_waiting_until_they_stop()
    {
        var changes = new PendingChanges(At(0));
        // A season copied file after file: a new episode every 30 s for 10 minutes, each written all the way through.
        var ready = ReadyBetween(changes, 0, 700, s =>
        {
            if (s > 600) return;
            var episode = $"/series/Show/Season 1/E{(int)(s / 30) + 1:00}.mkv";
            _disk[episode] = new((long)s, (long)s, 1);
            changes.Seen(At(s), episode);
        });

        Assert.Equal(610, ready);
        Assert.Equal(0, changes.Changing);
    }

    [Fact]
    public void A_library_that_never_settles_is_scanned_after_the_maximum_wait()
    {
        var changes = new PendingChanges(At(0));
        var ready = ReadyBetween(changes, 0, 3600, s => changes.Seen(At(s), "/films/Download (2024)/Download.mkv"));
        Assert.Equal(30 * 60, ready);
    }

    [Fact]
    public void Deleted_and_renamed_paths_stop_counting()
    {
        _disk["/films/C (2022)/C.mkv.part"] = new(1, 1, 1);
        var changes = new PendingChanges(At(0));
        changes.Seen(At(0), "/films/C (2022)/C.mkv.part");
        changes.Seen(At(0), "/films/Gone (2000)/Gone.mkv"); // deleted before the first check: no fingerprint

        _disk.Remove("/films/C (2022)/C.mkv.part");
        _disk["/films/C (2022)/C.mkv"] = new(2, 2, 1);
        changes.Seen(At(1), "/films/C (2022)/C.mkv", oldPath: "/films/C (2022)/C.mkv.part");

        Assert.Equal(11, ReadyBetween(changes, 2, 60));
    }

    [Fact]
    public void A_folder_moved_in_counts_its_files()
    {
        var root = Path.Combine(Path.GetTempPath(), "stroopwafelcast-tests-media", Guid.NewGuid().ToString("N"));
        try
        {
            var season = Path.Combine(root, "Show", "Season 1");
            Directory.CreateDirectory(season);
            File.WriteAllText(Path.Combine(season, "E01.mkv"), "12345");
            var before = Fingerprint.Of(Path.Combine(root, "Show"));
            File.AppendAllText(Path.Combine(season, "E01.mkv"), "678");
            var after = Fingerprint.Of(Path.Combine(root, "Show"));

            Assert.Equal((5, 1), (before!.Value.Size, before.Value.Files));
            Assert.Equal((8, 1), (after!.Value.Size, after.Value.Files));
            Assert.Null(Fingerprint.Of(Path.Combine(root, "Nothing here")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("/media/Films/New (2020)/New (2020).mkv", true)]
    [InlineData("/media/Films/New (2020)", true)]
    [InlineData("/media/Films/New (2020)/movie.nfo", true)]
    [InlineData("/media/Films/New (2020)/.ignore", true)] // tells the scanner to leave the folder out
    [InlineData("/media/Films/New (2020)/New (2020).mkv.part", false)]
    [InlineData("/media/Films/New (2020)/New (2020).mkv.!qB", false)]
    [InlineData("/media/Films/New (2020)/.New (2020).mkv.Xa9f3k", false)] // rsync's temporary copy
    [InlineData("/media/Films/.DS_Store", false)]
    [InlineData("/media/Films/.Trash-1000/files/Old.mkv", false)]
    [InlineData("/media/Films/@eaDir/New (2020).mkv/SYNOPHOTO_THUMB_M.jpg", false)]
    [InlineData("/media/Films/New (2020)/Thumbs.db", false)]
    [InlineData("/media/Films/stroopwafelcast-data/cache/x.jpg", false)]
    [InlineData("/media/Films", false)]
    [InlineData("/media/Other/New.mkv", false)]
    public void Only_changes_the_scanner_would_see_count(string path, bool relevant) =>
        Assert.Equal(relevant, LibraryWatcher.IsRelevant("/media/Films", path, "/media/Films/stroopwafelcast-data"));
}
