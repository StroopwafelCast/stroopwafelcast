using StroopwafelCast.Core.Segments;

namespace StroopwafelCast.Tests.Segments;

public sealed class SceneSnapTests
{
    /// <summary>A cut whose next frame looks like <paramref name="look"/> (the same number in every episode: the same frame).</summary>
    private static SceneCut Cut(double time, double look) => new(time, [look, 128, 128, 40]);

    private static SceneCuts Cuts(double from, double to, params SceneCut[] cuts) => new([[from, to]], cuts);

    /// <summary>Pegozit Bizwiw S02E03's shape: the animation 10–20 s, the theme's shared sound 14.6–25.6 s.</summary>
    private static readonly SegmentRange Sound = new(14.6, 25.6);

    [Fact]
    public void The_edges_move_to_the_cuts_every_partner_has_at_the_same_place()
    {
        // 10 s into the animation (the same frame everywhere), 20 s out of it into each episode's own scene; 3 s and 25 s
        // are cuts in this episode alone.
        var own = Cuts(8, 32, Cut(3, 50), Cut(10, 90), Cut(20, 30), Cut(25, 70));
        var partners = new List<(SceneCuts, double)>
        {
            (Cuts(108, 132, Cut(110, 92), Cut(120.04, 150), Cut(123.4, 60)), 100),
            (Cuts(58, 82, Cut(60.1, 89), Cut(70, 200), Cut(77.9, 10)), 50),
        };
        Assert.Equal(new SegmentRange(10, 20), SceneSnap.Snap(Sound, own, partners, end: true, 10, 180));
    }

    [Fact]
    public void The_pictures_are_lined_up_by_the_frames_they_share_when_the_music_sits_elsewhere()
    {
        // Pegozit Bizwiw S02E03: its theme plays ~6 s later against the animation (9.8–19.8 s) than in the others, so the
        // sound's offset puts the animation's cuts 5.7 s off theirs; the animation's first frame lines them up.
        var own = Cuts(8, 32, Cut(9.8, 110), Cut(19.8, 132), Cut(23.2, 80));
        var partners = new List<(SceneCuts, double)>
        {
            (Cuts(150, 180, Cut(152.8, 76), Cut(165.29, 110), Cut(175.3, 102)), 149.8), // pictures at +155.49
            (Cuts(-70, -45, Cut(-66.08, 110), Cut(-56.07, 72)), -70.5), // pictures at -75.88
        };
        Assert.Equal(new SegmentRange(9.8, 19.8), SceneSnap.Snap(new SegmentRange(14.6, 25.6), own, partners, end: true, 10, 180));
    }

    [Fact]
    public void A_cut_into_a_shot_every_episode_has_isnt_the_end()
    {
        // Beecw Digu's shape: the sound ends at 85.5 s; at 81 s the opening cuts to its closing logo (the same frame in
        // every episode), which fades out with no cut. The end stays where the sound says.
        var sound = new SegmentRange(1, 85.5);
        var own = Cuts(79, 92, Cut(81, 120));
        var partners = new List<(SceneCuts, double)> { (Cuts(179, 192, Cut(181, 121)), 100), (Cuts(379, 392, Cut(381.1, 119)), 300) };
        Assert.Equal(sound, SceneSnap.Snap(sound, own, partners, end: true, 10, 180));
    }

    [Fact]
    public void The_start_doesnt_move_far_into_what_the_sound_found()
    {
        // The opening fades in at 1 s; its first cut is at 2.8 s, inside it.
        var sound = new SegmentRange(1, 85.5);
        var own = Cuts(0, 7.5, Cut(2.8, 90));
        var partners = new List<(SceneCuts, double)> { (Cuts(100, 107.5, Cut(102.8, 90)), 100), (Cuts(300, 307.5, Cut(302.8, 90)), 300) };
        Assert.Equal(sound, SceneSnap.Snap(sound, own, partners, end: false, 10, 180));
    }

    [Fact]
    public void Without_shared_cuts_the_sounds_edges_stay()
    {
        var own = Cuts(8, 32, Cut(10, 90), Cut(20, 30));
        // No cuts there in one partner (a fade), or only one partner read that far.
        Assert.Equal(Sound, SceneSnap.Snap(Sound, own, [(Cuts(108, 132, Cut(110, 90), Cut(120, 150)), 100), (Cuts(58, 82), 50)], true, 10, 180));
        Assert.Equal(Sound, SceneSnap.Snap(Sound, own, [(Cuts(108, 132, Cut(110, 90), Cut(120, 150)), 100), (SceneCuts.None, 50)], true, 10, 180));
        // A cut too far from the edge doesn't count.
        var far = Cuts(0, 40, Cut(2, 90), Cut(33, 30));
        Assert.Equal(Sound, SceneSnap.Snap(Sound, far,
            [(Cuts(100, 140, Cut(102, 90), Cut(133, 150)), 100), (Cuts(50, 90, Cut(52, 90), Cut(83, 200)), 50)], true, 10, 180));
    }

    [Fact]
    public void An_intro_that_would_be_too_short_stays_as_the_sound_found_it()
    {
        var own = Cuts(8, 32, Cut(14, 90), Cut(19.8, 30)); // shared cuts that would make it 5.8 s
        var partners = new List<(SceneCuts, double)>
        {
            (Cuts(108, 132, Cut(114, 90), Cut(119.8, 150)), 100), (Cuts(58, 82, Cut(64, 90), Cut(69.8, 200)), 50),
        };
        Assert.Equal(Sound, SceneSnap.Snap(Sound, own, partners, end: true, 10, 180));
    }

    [Fact]
    public void Credits_move_only_their_start()
    {
        var credits = new SegmentRange(1300, 1340);
        var own = Cuts(1293, 1307, Cut(1297.5, 16));
        var partners = new List<(SceneCuts, double)> { (Cuts(1193, 1207, Cut(1197.5, 16)), -100), (Cuts(1393, 1407, Cut(1397.6, 16)), 100) };
        Assert.Equal(new SegmentRange(1297.5, 1340), SceneSnap.Snap(credits, own, partners, end: false, 10, double.MaxValue));
    }

    [Fact]
    public void The_stretches_to_read_cover_both_edges_merged_when_they_meet()
    {
        Assert.Equal([[8.1, 32.1]], SceneSnap.Needed(Sound, end: true, duration: 1800));
        Assert.Equal([[203.5, 216.5], [283.5, 296.5]], SceneSnap.Needed(new SegmentRange(210, 290), end: true, duration: 1800));
        Assert.Equal([[1293.5, 1300]], SceneSnap.Needed(new SegmentRange(1300, 1340), end: false, duration: 1300));

        var cuts = SceneCuts.None.With([10, 20], [Cut(12, 1)]).With([18, 30], [Cut(25, 2), Cut(12, 1)]);
        Assert.Equal([[10.0, 30.0]], cuts.Ranges);
        Assert.Equal([12.0, 25.0], cuts.Cuts.Select(c => c.Time));
        Assert.True(cuts.Covers([11.0, 29.0]));
        Assert.False(cuts.Covers([5.0, 15.0]));
    }
}
