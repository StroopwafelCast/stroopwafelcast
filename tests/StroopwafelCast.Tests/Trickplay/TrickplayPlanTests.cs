using StroopwafelCast.Core.Probing;
using StroopwafelCast.Core.Trickplay;

namespace StroopwafelCast.Tests.Trickplay;

public sealed class TrickplayPlanTests
{
    private static ProbeStream Video(int width, int height, string? sar = null, int? rotation = null, string? field = null,
        string? transfer = null, int? dv = null, int index = 0) =>
        new(index, "video", "hevc", null, null, null, true, false, null, null, width, height, 8, "yuv420p", transfer,
            DvProfile: dv, FieldOrder: field, SampleAspectRatio: sar, Rotation: rotation);

    [Theory]
    [InlineData(1920, 1080, null, null, 320, 180)]
    [InlineData(1920, 804, null, null, 320, 134)] // scope
    [InlineData(720, 576, "64:45", null, 320, 180)] // an anamorphic PAL DVD shows at 1024 × 576
    [InlineData(720, 480, "8:9", null, 320, 240)] // a 4:3 NTSC DVD
    [InlineData(1920, 1080, null, 90, 180, 320)] // a phone video held upright
    [InlineData(160, 90, null, null, 320, 180)] // small pictures are scaled up to the size
    public void A_thumbnail_has_the_pictures_shape_its_long_side_the_size(int width, int height, string? sar, int? rotation,
        int thumbWidth, int thumbHeight) =>
        Assert.Equal((thumbWidth, thumbHeight), TrickplayPlan.Size(Video(width, height, sar, rotation), 320));

    [Fact]
    public void Only_interlaced_video_takes_one_field_and_only_HDR_is_tone_mapped()
    {
        var plain = TrickplayPlan.Filters(Video(1920, 1080, field: "progressive"), 320, 180);
        Assert.Equal("scale=320:180:flags=lanczos,setsar=1,format=rgba", plain);
        Assert.StartsWith("field=top,", TrickplayPlan.Filters(Video(720, 576, field: "tt"), 320, 180));
        Assert.StartsWith("field=top,", TrickplayPlan.Filters(Video(720, 576, field: "bb"), 320, 180));
        Assert.DoesNotContain("field", TrickplayPlan.Filters(Video(720, 576, field: "unknown"), 320, 180));
        Assert.Contains("tonemapx=", TrickplayPlan.Filters(Video(3840, 2160, transfer: "smpte2084"), 320, 180));
        Assert.Contains("tonemapx=", TrickplayPlan.Filters(Video(3840, 2160, transfer: "arib-std-b67"), 320, 180));
        Assert.Contains("tonemapx=", TrickplayPlan.Filters(Video(3840, 2160, dv: 5), 320, 180));
        Assert.EndsWith(",format=rgba", TrickplayPlan.Filters(Video(3840, 2160, dv: 5), 320, 180));
    }

    [Theory]
    [InlineData(40, 10, 4)]
    [InlineData(41, 10, 5)]
    [InlineData(5, 10, 1)]
    [InlineData(0, 10, 0)]
    [InlineData(6190.2, 10, 620)]
    public void One_thumbnail_per_interval_the_last_covering_the_end(double duration, double interval, int count) =>
        Assert.Equal(count, TrickplayPlan.Count(duration, interval));

    [Theory]
    [InlineData(0, 40, 5)] // the middle of its interval, not the black first frame
    [InlineData(3, 40, 35)]
    [InlineData(3, 34, 33)] // at most a second before the end
    [InlineData(0, 0.5, 0)]
    public void A_thumbnail_shows_the_middle_of_its_interval(int index, double duration, double at) =>
        Assert.Equal(at, TrickplayPlan.PointAt(index, 10, duration));

    [Fact]
    public void Sheets_hold_a_hundred_the_last_the_rest()
    {
        Assert.Equal(100, TrickplayPlan.TilesIn(0, 250));
        Assert.Equal(50, TrickplayPlan.TilesIn(2, 250));
        Assert.Equal(0, TrickplayPlan.TilesIn(3, 250));
    }

    [Theory]
    [InlineData(3, 0)] // 30–40 s: the first minute's, at 30 s
    [InlineData(9, 1)] // 90–100 s
    [InlineData(2, null)]
    [InlineData(4, null)]
    [InlineData(12, 2)] // 120–130 s: the last minute is cut short, its thumbnail is at 129 s
    public void The_second_round_uses_the_first_rounds_thumbnails(int index, int? first) =>
        Assert.Equal(first, TrickplayPlan.FromFirstRound(index, 10, 60, 130));

    [Fact]
    public void One_keyframe_at_the_moment_as_raw_RGBA()
    {
        var args = TrickplayPlan.Arguments("/films/A: B.mkv", Video(1920, 1080, index: 2), 12.5, "f");
        Assert.Equal(["-noaccurate_seek", "-ss", "12.5", "-skip_frame", "nokey", "-threads", "1", "-flags", "low_delay", "-i", "file:/films/A: B.mkv"], args[4..15]);
        Assert.Equal(["-map", "0:2", "-frames:v", "1"], args[15..19]);
        Assert.Contains("passthrough", args);
        Assert.Equal(["-vf", "f", "-f", "rawvideo", "-pix_fmt", "rgba", "pipe:1"], args[^7..]);
        Assert.DoesNotContain("-probesize", args);
    }

    [Fact]
    public void Matroska_and_MP4_open_without_reading_into_the_file()
    {
        Assert.True(TrickplayPlan.QuickOpen("mkv") && TrickplayPlan.QuickOpen("mp4") && TrickplayPlan.QuickOpen("webm") && TrickplayPlan.QuickOpen("mov"));
        Assert.False(TrickplayPlan.QuickOpen("ts") || TrickplayPlan.QuickOpen("avi") || TrickplayPlan.QuickOpen("mpeg") || TrickplayPlan.QuickOpen(null));
        var args = TrickplayPlan.Arguments("/films/a.mkv", Video(1920, 1080), 12.5, "f", quick: true);
        var at = args.IndexOf("-i");
        Assert.Equal(["-probesize", "32768", "-analyzeduration", "0"], args[(at - 4)..at]);
    }

    [Fact]
    public void One_ffmpeg_copies_the_keyframe_out_and_another_decodes_it()
    {
        var copy = TrickplayPlan.CopyArguments("/films/A: B.mkv", Video(1920, 1080, index: 2), 12.5);
        Assert.Equal(["-noaccurate_seek", "-ss", "12.5"], copy[4..7]);
        Assert.Equal(["-i", "file:/films/A: B.mkv", "-map", "0:2", "-c", "copy", "-frames:v", "1"], copy[11..19]);
        Assert.Equal(["-f", "matroska", "pipe:1"], copy[^3..]);
        var frame = TrickplayPlan.FrameArguments("f");
        Assert.DoesNotContain("-ss", frame);
        Assert.Equal(["-vf", "f", "-f", "rawvideo", "-pix_fmt", "rgba", "pipe:1"], frame[^7..]);
    }

    [Theory]
    [InlineData("mkv", null, true)]
    [InlineData("mp4", 0, true)]
    [InlineData("mp4", 90, false)] // the copy may lose the turn
    [InlineData("ts", null, false)]
    [InlineData(null, null, false)]
    public void A_keyframe_is_taken_alone_where_the_header_tells_enough(string? container, int? rotation, bool alone) =>
        Assert.Equal(alone, TrickplayPlan.OneFrame(container, Video(1920, 1080, rotation: rotation)));

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 1)]
    [InlineData(4, 2)]
    [InlineData(12, 4)]
    public void Half_the_cores_make_thumbnails_at_most_four(int cores, int atOnce) => Assert.Equal(atOnce, TrickplayPlan.AtOnce(cores));

    [Fact]
    public void A_disc_title_comes_in_on_stdin_as_a_program_stream()
    {
        var args = TrickplayPlan.DiscArguments("f");
        var at = args.IndexOf("-i");
        Assert.Equal(["-f", "mpeg", "-i", "pipe:0"], args[(at - 2)..(at + 2)]);
        Assert.Equal(["-map", "0:v:0", "-frames:v", "1"], args[(at + 2)..(at + 6)]);
        Assert.Contains("nokey", args);
        Assert.DoesNotContain("-ss", args); // the disc reader starts at the moment's VOBU
        Assert.Equal(["-vf", "f", "-f", "rawvideo", "-pix_fmt", "rgba", "pipe:1"], args[^7..]);
    }
}
