using StroopwafelCast.Core.Segments;

namespace StroopwafelCast.Tests.Segments;

public sealed class SegmentPlanTests
{
    [Fact]
    public void The_head_is_a_quarter_up_to_ten_minutes_and_the_tail_a_quarter_up_to_five()
    {
        Assert.Equal(600, SegmentPlan.HeadSeconds(2600));
        Assert.Equal(330, SegmentPlan.HeadSeconds(1320));
        Assert.Equal(2300, SegmentPlan.TailStart(2600));
        Assert.Equal(1020, SegmentPlan.TailStart(1320));
        Assert.Equal(90, SegmentPlan.TailStart(120));
    }

    [Fact]
    public void A_fingerprint_reads_only_the_sound_from_where_it_starts()
    {
        Assert.Equal(
            ["-nostdin", "-hide_banner", "-v", "error", "-t", "600", "-i", "file:/m/a b.mkv", "-map", "0:1", "-vn", "-sn", "-dn",
                "-ac", "2", "-f", "chromaprint", "-fp_format", "raw", "pipe:1"],
            SegmentPlan.Fingerprint("/m/a b.mkv", 1, 0, 600, quick: false));
        var tail = SegmentPlan.Fingerprint("/m/a.mkv", 2, 2300.5, 299.5, quick: true);
        Assert.Equal(["-probesize", "32768", "-analyzeduration", "0", "-ss", "2300.5", "-t", "299.5"], tail[4..12]);
    }

    [Fact]
    public void Darkness_decodes_keyframes_alone_and_logs_each()
    {
        var args = SegmentPlan.Darkness("/m/a.mkv", 0, 2300, quick: false);
        Assert.Equal(["-skip_frame", "nokey", "-ss", "2300", "-i", "file:/m/a.mkv", "-map", "0:0"], args[5..13]);
        Assert.Contains("scale=160:-2,blackframe=amount=0:threshold=24", args);
    }

    [Fact]
    public void Scene_cuts_decode_every_frame_of_a_stretch_and_are_read_back()
    {
        var args = SegmentPlan.SceneCuts("/m/a.mkv", 0, 190.5, 13, quick: false);
        Assert.Equal(["-ss", "190.5", "-t", "13", "-i", "file:/m/a.mkv", "-map", "0:0"], args[5..13]);
        Assert.DoesNotContain("-skip_frame", args);
        Assert.Contains("scale=160:-2,format=yuv420p,select='gt(scene,0.3)',showinfo", args);
        const string log = """
            [Parsed_showinfo_2 @ 0x7d1f] config in time_base: 1/1000, frame_rate: 24/1
            [Parsed_showinfo_2 @ 0x7d1f] n:   1 pts:   9500 pts_time:9.5     duration:     41 duration_time:0.041   fmt:yuv420p cl:unspecified sar:1/1 s:160x90 i:P iskey:0 type:P checksum:B6D578E9 plane_checksum:[32112DF1 90D14DBC 2A45FD2D] mean:[16 128 128] stdev:[0.0 0.0 0.0]
            [Parsed_showinfo_2 @ 0x7d1f] n:   0 pts:   3000 pts_time:3       duration:     41 duration_time:0.041   fmt:yuv420p cl:unspecified sar:1/1 s:160x90 i:P iskey:0 type:P checksum:B6D578E9 plane_checksum:[32112DF1 90D14DBC 2A45FD2D] mean:[96 133 127] stdev:[61.5 47.3 49.8]
            """;
        var cuts = SegmentPlan.ParseCuts(log, 190.5);
        Assert.Equal([193.5, 200.0], cuts.Select(c => c.Time));
        Assert.Equal([96, 133, 127, 61.5], cuts[0].Look);
    }

    [Fact]
    public void Points_and_the_dark_log_are_read_back()
    {
        Assert.Equal([1u, 0xdeadbeef], SegmentPlan.Points([1, 0, 0, 0, 0xef, 0xbe, 0xad, 0xde, 7]));
        const string log = """
            [Parsed_blackframe_1 @ 0x5d] frame:3 pblack:98 pts:2400 t:4.000000 type:I last_keyframe:3
            [Parsed_blackframe_1 @ 0x5d] frame:1 pblack:12 pts:1200 t:2.000000 type:I last_keyframe:1
            [Parsed_blackframe_1 @ 0x5d] frame:0 pblack:0 pts:-600 t:-1.000000 type:I last_keyframe:0
            """;
        Assert.Equal([new DarkSample(2302, 12), new DarkSample(2304, 98)], SegmentPlan.ParseDark(log, 2300));
    }
}
