using StroopwafelCast.Core.LiveTv.Tuners;
using StroopwafelCast.Core.Playback;
using StroopwafelCast.Core.Probing;

namespace StroopwafelCast.Tests.LiveTv.Tuners;

public sealed class LiveTranscodeTests
{
    private static ProbeStream Video(string codec, int width, int height, string fieldOrder = "progressive", string pix = "yuv420p",
        string? sar = null, double fps = 50) =>
        new(0, "video", codec, null, null, null, false, false, null, null, width, height, pix.Contains("10") ? 10 : 8, pix, null,
            FrameRate: fps, FieldOrder: fieldOrder, SampleAspectRatio: sar);

    private static readonly ProbeStream Stereo = new(1, "audio", "aac_latm", null, "dut", null, false, false, 2, "stereo", null, null, null, null, null);

    private static (List<string> Args, TranscodeOutput Output) Plan(ProbeStream video, TranscodeEncoder encoder = TranscodeEncoder.Nvenc, bool append = false,
        IReadOnlyList<string>? input = null)
    {
        var source = new LiveTranscodeInput(input ?? LiveTranscode.PipedInput, LiveTranscode.Pid(0x100), LiveTranscode.Pid(0x101), LiveTranscode.CanCopy(video));
        var args = LiveTranscode.Arguments(source, video, Stereo, new TranscodeCapability(encoder, null, 1), 8000, "/cache/tuner/x", "abcd1234", 900, append, out var output);
        return (args, output);
    }

    private static string After(List<string> args, string flag) => args[args.IndexOf(flag) + 1];

    [Fact]
    public void Dvb_t2_hevc_1080p50_stays_on_the_gpu_without_deinterlacing()
    {
        var (args, output) = Plan(Video("hevc", 1920, 1080));
        Assert.Contains("-hwaccel", args);
        Assert.Equal("pipe:0", After(args, "-i"));
        Assert.Equal("500000", After(args, "-analyzeduration"));
        Assert.Equal("0", After(args, "-fpsprobesize"));
        Assert.Equal(["0:i:256", "0:i:257"], args.Select((a, i) => (a, i)).Where(x => x.a == "-map").Select(x => args[x.i + 1]));
        var filters = After(args, "-vf");
        Assert.DoesNotContain("bwdif", filters); // would double 50p to a declared 100 fps and halve the bitrate cap
        Assert.Contains("scale_cuda=w=1920:h=1080:format=nv12:reset_sar=1", filters);
        Assert.Equal("h264_nvenc", After(args, "-c:v"));
        Assert.Equal("8000k", After(args, "-maxrate"));
        Assert.Equal("expr:gte(t,n_forced*2)", After(args, "-force_key_frames"));
        Assert.Equal("900", After(args, "-hls_list_size"));
        Assert.Equal("/cache/tuner/x/abcd1234-%d.ts", After(args, "-hls_segment_filename"));
        Assert.Equal("/cache/tuner/x/index.m3u8", args[^1]);
        Assert.DoesNotContain("append_list", After(args, "-hls_flags"));
        Assert.Equal((1920, 1080, "HEVC 1920×1080 → H.264 1920×1080"), (output.Width, output.Height, output.Summary));
    }

    [Theory]
    [InlineData("hevc")]
    [InlineData("h264")] // copied
    public void Teletext_goes_to_stdout_beside_the_segments(string codec)
    {
        var video = Video(codec, 1280, 720);
        var source = new LiveTranscodeInput(LiveTranscode.PipedInput, LiveTranscode.Pid(0x100), LiveTranscode.Pid(0x101), LiveTranscode.CanCopy(video), LiveTranscode.Pid(0x102));
        var args = LiveTranscode.Arguments(source, video, Stereo, new TranscodeCapability(TranscodeEncoder.Cpu, null, 1), 8000, "/cache/x", "abcd1234", 900, false, out _);
        var stdout = args.IndexOf("pipe:1");
        Assert.Equal(["-map", "0:i:258", "-c:s", "copy"], args.GetRange(args.IndexOf("-map"), 4));
        Assert.InRange(stdout, args.IndexOf("-i"), args.IndexOf("0:i:256")); // an output of its own, before the segments'
        Assert.Contains("-sn", args.Skip(stdout)); // never in the segments
        Assert.Equal(2, args.Count(a => a == "-output_ts_offset")); // both, so they stay on one clock
        Assert.Equal("/cache/x/index.m3u8", args[^1]);
        Assert.DoesNotContain("pipe:1", Plan(video).Args);
        Assert.DoesNotContain("-output_ts_offset", Plan(video).Args);
    }

    [Fact]
    public void Interlaced_video_is_deinterlaced_at_field_rate_and_anamorphic_sd_gets_square_pixels()
    {
        var (args, output) = Plan(Video("mpeg2video", 720, 576, "tt", sar: "64:45", fps: 25));
        Assert.Contains("bwdif_cuda=1:-1:1", After(args, "-vf"));
        Assert.Equal((1024, 576), (output.Width, output.Height));
        Assert.EndsWith("576i → H.264 1024×576", output.Summary);
    }

    [Fact]
    public void The_cpu_stops_at_720p_and_never_doubles_the_frame_rate()
    {
        var (args, output) = Plan(Video("h264", 1920, 1080, "tb"), TranscodeEncoder.Cpu);
        Assert.DoesNotContain("-hwaccel", args);
        var filters = After(args, "-vf");
        Assert.StartsWith("bwdif=0:-1:1,scale=1280:720", filters);
        Assert.Equal("libx264", After(args, "-c:v"));
        Assert.Equal((1280, 720), (output.Width, output.Height));
    }

    [Fact]
    public void H264_high_10_is_decoded_in_software_into_the_same_gpu_graph()
    {
        var (args, _) = Plan(Video("h264", 1920, 1080, pix: "yuv420p10le"));
        Assert.DoesNotContain("-hwaccel", args);
        Assert.StartsWith("format=nv12|p010le|cuda,hwupload", After(args, "-vf"));
    }

    [Fact]
    public void Progressive_h264_up_to_1080p_is_copied_without_a_gpu_and_its_sound_still_becomes_aac()
    {
        var (args, output) = Plan(Video("h264", 1280, 720));
        Assert.Equal("copy", After(args, "-c:v"));
        Assert.DoesNotContain("-vf", args);
        Assert.DoesNotContain("-hwaccel", args);
        Assert.DoesNotContain("-init_hw_device", args);
        Assert.DoesNotContain("-force_key_frames", args);
        Assert.Equal("aac", After(args, "-c:a"));
        Assert.Equal(["0:i:256", "0:i:257"], args.Select((a, i) => (a, i)).Where(x => x.a == "-map").Select(x => args[x.i + 1]));
        Assert.Equal("/cache/tuner/x/index.m3u8", args[^1]);
        Assert.Equal("H.264 1280×720 copied", output.Summary);
    }

    [Theory]
    [InlineData("h264", 1920, 1080, "tt", "yuv420p", 50)] // interlaced: browsers would show combing
    [InlineData("h264", 1920, 1080, "progressive", "yuv420p10le", 50)] // High 10
    [InlineData("h264", 1920, 1080, "progressive", "yuv422p", 50)] // 4:2:2
    [InlineData("h264", 3840, 2160, "progressive", "yuv420p", 50)] // larger than 1080p
    [InlineData("h264", 1280, 720, "progressive", "yuv420p", 100)] // more than 60 fps
    [InlineData("hevc", 1280, 720, "progressive", "yuv420p", 50)]
    [InlineData("mpeg2video", 720, 576, "progressive", "yuv420p", 25)]
    public void Anything_else_is_transcoded(string codec, int width, int height, string fieldOrder, string pix, double fps)
    {
        Assert.False(LiveTranscode.CanCopy(Video(codec, width, height, fieldOrder, pix, fps: fps)));
        Assert.NotEqual("copy", After(Plan(Video(codec, width, height, fieldOrder, pix, fps: fps)).Args, "-c:v"));
    }

    [Fact]
    public void An_input_ffmpeg_opens_itself_comes_after_the_decoder_options()
    {
        string[] hls = ["-protocol_whitelist", "file,http,https,tcp,tls,crypto,data", "-i", "/cache/live/x/source.m3u8"];
        var (args, _) = Plan(Video("hevc", 1920, 1080), input: hls);
        Assert.Equal("/cache/live/x/source.m3u8", After(args, "-i"));
        Assert.True(args.IndexOf("-hwaccel") < args.IndexOf("-protocol_whitelist"));
        Assert.True(args.IndexOf("-i") < args.IndexOf("-map"));
        Assert.DoesNotContain("pipe:0", args);
    }

    [Fact]
    public void A_restart_continues_the_playlist()
    {
        var (args, _) = Plan(Video("hevc", 1920, 1080), append: true);
        Assert.Contains("append_list", After(args, "-hls_flags"));
    }
}
