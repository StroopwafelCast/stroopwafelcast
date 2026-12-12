using System.Globalization;
using StroopwafelCast.Core.Segments;

namespace StroopwafelCast.Tests.Segments;

/// <summary>Keyframes of the last minutes of real episodes on the dev share (minute:second=percent dark), as blackframe read them.</summary>
public sealed class DarkCreditsTests
{
    private static List<DarkSample> Samples(string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .Select(s =>
        {
            var (time, black) = (s.Split('=')[0], s.Split('=')[1]);
            var parts = time.Split(':');
            return new DarkSample(int.Parse(parts[0], CultureInfo.InvariantCulture) * 60 + double.Parse(parts[1], CultureInfo.InvariantCulture),
                int.Parse(black, CultureInfo.InvariantCulture));
        })
        .OrderBy(s => s.Time).ToList();

    /// <summary>Pegozit Bizwiw S02E01: a different song each episode, so only the dark frames tell (from 28:21; a flash at 29:23).</summary>
    private const string PegozitBizwiw =
        "26:10=13 26:03=9 26:12=20 26:25=1 26:14=1 26:28=4 26:30=5 26:43=20 26:33=23 26:51=7 27:04=3 26:54=38 27:06=13 27:14=15 " +
        "27:08=30 27:19=9 27:21=5 27:23=4 27:25=17 27:37=1 27:28=47 27:52=10 27:42=12 27:59=7 28:12=8 28:02=13 28:14=2 28:16=13 " +
        "28:18=12 28:42=98 28:21=98 29:10=85 28:52=93 29:20=87 29:23=0 29:24=80 29:25=89 29:26=100 29:30=0";

    /// <summary>Jkdpw S01E03: the shared sound says 41:43.7; a single black frame at 40:18 before, a logo at 42:42 after.</summary>
    private const string Jkdpw =
        "40:12=17 40:14=4 40:16=15 40:18=100 40:28=11 40:20=49 40:29=15 40:30=12 40:32=6 40:33=13 40:35=13 40:40=12 40:41=7 " +
        "40:42=15 40:44=13 40:47=15 40:48=12 40:49=17 40:52=15 40:55=2 40:56=11 41:00=21 41:03=3 41:04=11 41:07=0 41:08=14 41:10=2 " +
        "41:33=5 41:12=0 41:44=100 41:55=95 41:45=98 42:16=92 42:06=96 42:26=91 42:39=92 42:29=89 42:42=0 42:45=100";

    /// <summary>Nanedip S02E01: the shared sound says 43:22.6; dimmer scenes before, closing logos after.</summary>
    private const string Nanedip =
        "40:40=16 40:59=100 41:02=20 41:05=21 41:08=27 41:10=27 41:28=47 41:12=70 41:32=71 41:36=52 41:50=21 42:01=69 41:55=17 " +
        "42:09=50 42:18=60 42:11=55 42:31=72 42:22=54 42:41=64 42:45=46 42:54=61 42:48=62 43:01=13 43:05=62 43:06=18 43:09=18 " +
        "43:11=66 43:12=49 43:14=61 43:15=49 43:27=98 43:17=70 43:48=91 43:37=90 43:54=87 43:55=30 43:56=49 43:58=31 44:01=100";

    [Theory]
    [InlineData(PegozitBizwiw, 1772.4, 28 * 60 + 21)]
    [InlineData(Jkdpw, 2567.5, 41 * 60 + 44)]
    [InlineData(Nanedip, 2642.3, 43 * 60 + 27)]
    public void The_final_run_of_dark_keyframes_is_the_credits(string samples, double duration, double expected) =>
        Assert.Equal(expected, DarkCredits.Find(Samples(samples), duration));

    [Fact]
    public void A_black_frame_at_the_end_or_a_dark_scene_earlier_isnt()
    {
        Assert.Null(DarkCredits.Find(Samples("40:00=10 40:30=12 41:00=5 41:30=100"), 41 * 60 + 31)); // one black frame
        Assert.Null(DarkCredits.Find(Samples("30:00=95 30:05=96 30:10=97 30:15=98 30:20=99 31:00=10 41:00=5"), 41 * 60 + 10)); // long before the end
        Assert.Null(DarkCredits.Find(Samples("41:00=90 41:05=91 41:10=10"), 41 * 60 + 10)); // too short
        Assert.Null(DarkCredits.Find([], 600));
    }

    /// <summary>
    /// Pnezoz-Zoej S01E01: the credits roll from 42:10 to the end over the episode's own music; the episodes share only
    /// their last two and a half minutes (the sound says 44:24.4), the studio logo flashing brighter from 44:22.
    /// </summary>
    private const string PnezozZoej1 =
        "41:50.5=18 41:52.5=22 41:54.5=0 41:56.5=4 41:58.5=0 42:00.5=7 42:02.5=0 42:04.5=0 42:06.5=0 42:08.5=0 " +
        "42:10.5=100 42:12.5=98 42:14.5=96 42:16.5=96 42:18.5=98 42:20.5=98 42:22.5=98 42:24.5=94 42:26.5=94 42:28.5=96 " +
        "42:30.5=98 42:32.6=98 42:34.6=98 42:36.6=98 42:38.6=98 42:40.6=95 42:42.6=98 42:44.6=98 42:46.6=98 42:48.6=98 " +
        "42:50.6=98 42:52.6=98 42:54.6=98 42:56.6=98 42:58.6=96 43:00.6=98 43:02.6=98 43:04.6=98 43:06.6=95 43:08.6=95 " +
        "43:10.6=96 43:12.6=95 43:14.6=95 43:16.6=98 43:18.6=89 43:20.6=89 43:22.6=91 43:24.6=95 43:26.6=95 43:28.6=91 " +
        "43:30.6=94 43:32.6=93 43:34.6=93 43:36.6=93 43:38.6=93 43:40.6=94 43:42.6=96 43:44.6=88 43:46.6=91 43:48.6=91 " +
        "43:50.6=91 43:52.6=93 43:54.6=92 43:56.6=91 43:58.6=91 44:00.6=92 44:02.6=92 44:04.6=90 44:06.6=97 44:08.6=92 " +
        "44:10.6=92 44:12.7=88 44:14.7=91 44:16.7=96 44:18.7=96 44:20.7=93 44:22.7=80";

    /// <summary>Pnezoz-Zoej S01E03: the last shot, a dark close-up, ends at 42:31 (79–89 %); the sound says 44:45.1.</summary>
    private const string PnezozZoej3 =
        "42:16.5=81 42:18.5=88 42:20.5=89 42:22.5=89 42:24.5=79 42:26.5=80 42:28.5=88 42:30.5=71 42:32.6=100 42:34.6=98 " +
        "42:36.6=96 42:38.6=96 42:40.6=98 42:42.6=98 42:44.6=98 42:46.6=94 42:48.6=94 42:50.6=98 42:52.6=98 42:54.6=98 " +
        "42:56.6=98 42:58.6=98 43:00.6=95 43:02.6=98 43:04.6=98 43:06.6=98 43:08.6=98 43:10.6=98 43:12.6=98 43:14.6=98 " +
        "43:16.6=98 43:18.6=96 43:20.6=98 43:22.6=98 43:24.6=98 43:26.6=94 43:28.6=94 43:30.6=94 43:32.6=94 43:34.6=94 " +
        "43:36.6=98 43:38.6=90 43:40.6=90 43:42.6=91 43:44.6=95 43:46.6=95 43:48.6=91 43:50.6=94 43:52.6=94 43:54.6=93 " +
        "43:56.6=94 43:58.6=93 44:00.6=94 44:02.6=94 44:04.6=96 44:06.6=88 44:08.6=91 44:10.6=91 44:12.7=93 44:14.7=93 " +
        "44:16.7=92 44:18.7=91 44:20.7=92 44:22.7=92 44:24.7=92 44:26.7=90 44:28.7=97 44:30.7=92 44:32.7=89 44:34.7=91 " +
        "44:36.7=91 44:38.7=96 44:40.7=95 44:42.7=93 44:44.7=80";

    /// <summary>Pnezoz-Zoej S01E06: the credits from 37:40; the sound says 39:54.5.</summary>
    private const string PnezozZoej6 =
        "37:26.2=39 37:28.2=40 37:30.2=55 37:32.2=54 37:34.3=48 37:36.3=58 37:38.3=61 37:40.3=100 37:42.3=96 37:44.3=98 " +
        "37:46.3=98 37:48.3=98 37:50.3=98 37:52.3=98 37:54.3=97 37:56.3=97 37:58.3=97 38:00.3=98 38:02.3=98 38:04.3=98 " +
        "38:06.3=99 38:08.3=99 38:10.3=95 38:12.3=98 38:14.3=98 38:16.3=98 38:18.3=98 38:20.3=98 38:22.3=98 38:24.3=98 " +
        "38:26.3=98 38:28.3=96 38:30.3=98 38:32.3=98 38:34.3=98 38:36.3=95 38:38.3=95 38:40.3=98 38:42.3=90 38:44.3=91 " +
        "38:46.3=91 38:48.3=95 38:50.3=95 38:52.3=91 38:54.3=94 38:56.3=94 38:58.3=93 39:00.3=94 39:02.3=93 39:04.3=94 " +
        "39:06.3=94 39:08.3=96 39:10.3=88 39:12.3=91 39:14.4=91 39:16.4=91 39:18.4=93 39:20.4=92 39:22.4=91 39:24.4=92 " +
        "39:26.4=92 39:28.4=92 39:30.4=90 39:32.4=97 39:34.4=92 39:36.4=92 39:38.4=89 39:40.4=91 39:42.4=95 39:44.4=91 " +
        "39:46.4=91 39:48.4=90 39:50.4=97 39:52.4=80 39:54.4=89";

    /// <summary>Dwamtogdj S01E02: the last shot fades out from 61:56, black from 62:00, "Directed by" at 62:16 (the sound: 62:15.3).</summary>
    private const string Dwamtogdj =
        "61:40.6=77 61:41.5=65 61:42.4=11 61:43.5=98 61:44.5=72 61:45.4=47 61:46.2=10 61:47.3=71 61:48.3=80 61:48.9=54 " +
        "61:49.5=55 61:50.5=42 61:51.5=78 61:52.5=81 61:53.5=82 61:54.5=78 61:55.1=74 61:55.6=10 61:56.7=92 61:57.7=76 " +
        "61:58.7=84 61:59.7=97 62:00.7=99 62:01.7=99 62:02.7=99 62:03.7=100 62:04.7=100 62:05.7=100 62:06.7=100 " +
        "62:07.7=100 62:08.7=100 62:09.7=100 62:10.7=100 62:11.7=100 62:12.7=100 62:13.7=100 62:14.3=100 62:14.8=99";

    /// <summary>
    /// Vosvi Lusc S01E06: a card over black at 38:30, then the last scene (38:45–39:10) without a keyframe, the credits
    /// from 39:15 (the sound: 39:11.2).
    /// </summary>
    private const string VosviKing = "38:00.9=50 38:11.3=67 38:21.8=57 38:32.2=97 39:03.5=98";

    [Theory]
    [InlineData(PnezozZoej1, 44 * 60 + 24.4, 42 * 60 + 10.5)]
    [InlineData(PnezozZoej3, 44 * 60 + 45.1, 42 * 60 + 32.6)]
    [InlineData(PnezozZoej6, 39 * 60 + 54.5, 37 * 60 + 40.3)]
    public void Credits_that_roll_long_before_the_shared_sound_start_where_the_dark_keyframes_do(string samples, double sound,
        double expected) => Assert.Equal(expected, DarkCredits.Lead(Samples(samples), sound));

    [Theory]
    [InlineData(Dwamtogdj, 62 * 60 + 15.3)] // a fade-out: 19 s
    [InlineData(VosviKing, 39 * 60 + 11.2)] // 31 s without a keyframe
    [InlineData(Jkdpw, 41 * 60 + 43.7)]
    [InlineData(Nanedip, 43 * 60 + 22.6)]
    [InlineData("22:02.4=0 22:07.9=0 22:09.7=0 22:11.3=0 22:13.1=0 22:18.7=98 22:20.4=97 22:22.1=97 22:25.4=96", 22 * 60 + 26.7)] // The Watrhikg S01E02: 8 s
    public void A_short_dark_lead_or_one_with_unknown_gaps_leaves_the_sound_s_start(string samples, double sound) =>
        Assert.Null(DarkCredits.Lead(Samples(samples), sound));
}
