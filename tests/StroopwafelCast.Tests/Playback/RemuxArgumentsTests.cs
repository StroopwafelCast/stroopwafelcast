using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Playback;
using StroopwafelCast.Core.Probing;

namespace StroopwafelCast.Tests.Playback;

public sealed class RemuxArgumentsTests
{
    private static readonly ProbeStream Audio = new(1, "audio", "ac3", null, "eng", null, true, false, 6, "5.1", null, null, null, null, null);

    private static List<string> Args(string container, int? videoDelay, double start)
    {
        var video = new ProbeStream(0, "video", "h264", "High", null, null, true, false, null, null, 1920, 1080, 8, "yuv420p", null, VideoDelay: videoDelay);
        var file = new MediaFile { RelativePath = $"film.{container}", Container = container };
        var args = Remuxer.Arguments(new RemuxRequest(new PlaybackSource(file, $"/media/film.{container}", [video, Audio]), start, Audio, ConvertAudio: true));
        return args.Take(args.IndexOf("-i")).Skip(4).ToList();
    }

    [Fact]
    public void An_mkv_with_b_frames_is_asked_for_later_so_ffmpeg_stepping_back_lands_on_the_keyframe()
    {
        // ffmpeg seeks to 30.161434 - 0.130434 = 30.031 (the keyframe at 30.03), and the offset puts the clock back there.
        Assert.Equal(["-ss", "30.161434", "-itsoffset", "0.130434"], Args("mkv", 2, 30.03));
        Assert.Equal(["-ss", "30.161434", "-itsoffset", "0.130434"], Args("webm", 1, 30.03));
    }

    [Fact]
    public void Other_files_seek_just_past_the_keyframe()
    {
        Assert.Equal(["-ss", "30.031"], Args("mp4", 2, 30.03)); // MP4 seeks by presentation time: no step back
        Assert.Equal(["-ss", "30.031"], Args("mkv", 0, 30.03)); // no B-frames: no step back
        Assert.Equal(["-ss", "30.031"], Args("ts", 2, 30.03)); // seeks by decode time: stepping back is right
        Assert.Empty(Args("mkv", 2, 0));
    }

    [Fact]
    public void Aac_copied_from_mpeg_ts_is_turned_into_mp4_audio_and_the_header_waits_for_it()
    {
        var video = new ProbeStream(0, "video", "h264", "Main", null, null, true, false, null, null, 1920, 1080, 8, "yuv420p", null);
        var aac = new ProbeStream(1, "audio", "aac", "LC", null, null, true, false, 2, "stereo", null, null, null, null, null);
        List<string> For(string container, bool convert) =>
            Remuxer.Arguments(new RemuxRequest(new PlaybackSource(new MediaFile { RelativePath = $"a.{container}", Container = container },
                $"/media/a.{container}", [video, aac]), 0, aac, convert));

        var ts = For("ts", convert: false);
        Assert.Equal("aac_adtstoasc", ts[ts.IndexOf("-bsf:a") + 1]);
        Assert.EndsWith("+delay_moov", ts[ts.IndexOf("-movflags") + 1]);
        // MP4 and MKV keep AAC as MP4 wants it already; converted audio is AAC from ffmpeg's own encoder.
        Assert.DoesNotContain("-bsf:a", For("mkv", convert: false));
        Assert.DoesNotContain("-bsf:a", For("ts", convert: true));
        Assert.Equal("frag_keyframe+empty_moov+default_base_moof", For("mp4", convert: false)[For("mp4", convert: false).IndexOf("-movflags") + 1]);
    }
}
