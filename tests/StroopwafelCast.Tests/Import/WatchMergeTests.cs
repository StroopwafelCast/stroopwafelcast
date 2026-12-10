using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Import;

namespace StroopwafelCast.Tests.Import;

public sealed class WatchMergeTests
{
    private static readonly DateTime Now = new(2026, 11, 14, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime May = new(2026, 5, 1, 20, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime June = new(2026, 6, 1, 20, 0, 0, DateTimeKind.Utc);

    private static UserDataState? Merge(UserDataState? ours, WatchData theirs, ItemKind kind = ItemKind.Movie) => WatchMerge.Merge(ours, theirs, kind, Now);

    [Fact]
    public void Theirs_arrives_whole_when_we_have_nothing()
    {
        var merged = Merge(null, new WatchData(true, 3, May, 0, true));
        Assert.Equal(new UserDataState(true, 3, May, 0, true), merged);
        Assert.Equal(MergeChange.Played, WatchMerge.Classify(null, merged));
    }

    [Fact]
    public void Played_and_favourite_are_ours_or_theirs_counts_the_higher_and_last_played_the_later()
    {
        var ours = new UserDataState(true, 5, June, 0, true);
        Assert.Null(Merge(ours, new WatchData(false, 2, May, 0, false))); // nothing lost, nothing new

        var merged = Merge(new UserDataState(false, 1, May, 0, false), new WatchData(true, 2, June, 0, true));
        Assert.Equal(new UserDataState(true, 2, June, 0, true), merged);
    }

    [Fact]
    public void Their_resume_point_counts_only_when_they_played_it_later()
    {
        var ours = new UserDataState(false, 0, June, 600, false);
        Assert.Null(Merge(ours, new WatchData(false, 0, May, 900, false)));

        var later = Merge(new UserDataState(false, 0, May, 600, false), new WatchData(false, 0, June, 900, false));
        Assert.Equal(900, later!.PositionTicks);
        Assert.Equal(MergeChange.Resume, WatchMerge.Classify(new UserDataState(false, 0, May, 600, false), later));

        // Finished there later: our resume point goes.
        var finished = Merge(new UserDataState(false, 0, May, 600, false), new WatchData(true, 1, June, 0, false));
        Assert.Equal(new UserDataState(true, 1, June, 0, false), finished);
    }

    [Fact]
    public void Played_with_a_resume_point_is_a_rewatch_and_stays_both()
    {
        var merged = Merge(null, new WatchData(true, 2, June, 900, false));
        Assert.Equal(new UserDataState(true, 2, June, 900, false), merged);
    }

    [Fact]
    public void An_import_never_unfavourites_or_unplays()
    {
        var ours = new UserDataState(true, 1, June, 0, true);
        Assert.Null(Merge(ours, new WatchData(false, 0, null, 0, false)));
    }

    [Fact]
    public void Played_there_without_a_date_is_dated_now_so_next_up_counts_it()
    {
        var merged = Merge(null, new WatchData(true, 0, null, 0, false));
        Assert.Equal(new UserDataState(true, 1, Now, 0, false), merged);
    }

    [Fact]
    public void Shows_only_take_the_favourite()
    {
        var merged = Merge(null, new WatchData(true, 4, June, 0, true), ItemKind.Series);
        Assert.Equal(new UserDataState(false, 0, null, 0, true), merged);
        Assert.Null(Merge(null, new WatchData(true, 4, June, 0, false), ItemKind.Series));
    }

    [Fact]
    public void A_second_import_changes_nothing()
    {
        var cases = new (UserDataState? Ours, WatchData Theirs)[]
        {
            (null, new WatchData(true, 3, May, 0, true)),
            (new UserDataState(false, 0, May, 600, false), new WatchData(false, 1, June, 900, false)),
            (new UserDataState(true, 1, June, 300, false), new WatchData(true, 2, May, 0, true)),
            (null, new WatchData(true, 0, null, 0, false)),
            (new UserDataState(false, 0, null, 0, true), new WatchData(false, 0, null, 500, false)),
        };
        foreach (var (ours, theirs) in cases)
        {
            var once = Merge(ours, theirs) ?? ours;
            Assert.Null(WatchMerge.Merge(once, theirs, ItemKind.Movie, Now.AddDays(1)));
        }
    }

    [Fact]
    public void Several_items_there_for_one_here_combine()
    {
        var combined = WatchMerge.Combine([new WatchData(false, 1, June, 900, false), new WatchData(true, 2, May, 0, true)]);
        Assert.Equal(new WatchData(true, 2, June, 900, true), combined);
    }
}
