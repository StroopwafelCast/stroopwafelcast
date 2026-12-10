using StroopwafelCast.Core.Playback;

namespace StroopwafelCast.Tests.Playback;

public sealed class EpisodeSequenceTests
{
    private static readonly DateTime T = new(2026, 11, 1, 20, 0, 0, DateTimeKind.Utc);

    private static EpisodeRef E(int season, int? episode, bool played = false, DateTime? at = null, int? end = null, bool file = true, string title = "") =>
        new(Guid.NewGuid(), season, episode, end, title, played, at ?? (played ? T : null), file);

    [Fact]
    public void Next_up_is_after_the_last_played_episode()
    {
        var e1 = E(1, 1, true, T); var e2 = E(1, 2, true, T.AddDays(1)); var e3 = E(1, 3); var e4 = E(1, 4);
        Assert.Equal(e3.Id, EpisodeSequence.NextUp(EpisodeSequence.Sort([e4, e3, e2, e1]))?.Id);
    }

    [Fact]
    public void A_whole_show_marked_played_at_once_has_nothing_next_and_ties_go_to_the_later_episode()
    {
        var s1 = Enumerable.Range(1, 3).Select(n => E(1, n, true, T)).ToList();
        Assert.Null(EpisodeSequence.NextUp(EpisodeSequence.Sort(s1)));
        var e4 = E(1, 4);
        Assert.Equal(e4.Id, EpisodeSequence.NextUp(EpisodeSequence.Sort([.. s1, e4]))?.Id);
    }

    [Fact]
    public void Next_crosses_seasons_skips_specials_missing_files_and_what_a_double_episode_covered()
    {
        var a = E(1, 1, true, T, end: 2); // S01E01–E02 in one file
        var dup = E(1, 2);                // a separate E02 too
        var missing = E(1, 3, file: false);
        var special = E(0, 1);
        var next = E(2, 1);
        var sorted = EpisodeSequence.Sort([next, special, missing, dup, a]);
        Assert.Equal(next.Id, EpisodeSequence.NextUp(sorted)?.Id);
        Assert.Equal(next.Id, EpisodeSequence.After(sorted, a)?.Id);
    }

    [Fact]
    public void Unnumbered_episodes_come_after_the_numbered_ones_of_their_season()
    {
        var e16 = E(5, 16, true, T); var movie = E(5, null, title: "the harbour special"); var s6 = E(6, 1);
        var sorted = EpisodeSequence.Sort([s6, movie, e16]);
        Assert.Equal(movie.Id, EpisodeSequence.After(sorted, e16)?.Id);
        Assert.Equal(s6.Id, EpisodeSequence.After(sorted, movie)?.Id);
    }

    [Fact]
    public void Specials_play_on_to_the_next_special()
    {
        var sp1 = E(0, 1); var sp2 = E(0, 2); var e1 = E(1, 1);
        var sorted = EpisodeSequence.Sort([e1, sp2, sp1]);
        Assert.Equal(sp2.Id, EpisodeSequence.After(sorted, sp1)?.Id);
        Assert.Null(EpisodeSequence.After(sorted, sp2));
    }

    [Fact]
    public void A_shows_play_button_plays_next_up_then_the_first_unplayed_then_the_first()
    {
        var e1 = E(1, 1); var e2 = E(1, 2);
        Assert.Equal(e1.Id, EpisodeSequence.PlayNext(EpisodeSequence.Sort([e2, e1]))?.Id);
        var w1 = E(1, 1, true, T); var w2 = E(1, 2, true, T);
        Assert.Equal(w1.Id, EpisodeSequence.PlayNext(EpisodeSequence.Sort([w2, w1]))?.Id); // all watched: from the start
    }
}
