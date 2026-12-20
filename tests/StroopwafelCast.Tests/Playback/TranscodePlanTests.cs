using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Playback;
using StroopwafelCast.Core.Probing;

namespace StroopwafelCast.Tests.Playback;

public sealed class TranscodePlanTests
{
    private static ProbeStream Video(string codec = "hevc", int width = 1920, int height = 1040, string pix = "yuv420p10le", int bitDepth = 10,
        string? transfer = null, int? dv = null, string? field = "progressive", string? sar = null, int? rotation = null, double fps = 23.976) =>
        new(0, "video", codec, null, null, null, true, false, null, null, width, height, bitDepth, pix, transfer, null, fps, null, dv, field, sar, rotation);

    private static readonly ProbeStream Audio = new(1, "audio", "ac3", null, "eng", null, true, false, 6, "5.1", null, null, null, null, null);

    private static RemuxRequest Request(ProbeStream video, TranscodeRequest transcode, double start = 0) =>
        new(new PlaybackSource(new MediaFile { RelativePath = "film.mkv" }, "/media/film.mkv", [video, Audio]), start, Audio, true, transcode);

    private static (List<string> Args, TranscodeOutput Output) Plan(ProbeStream video, TranscodeRequest transcode, TranscodeEncoder encoder = TranscodeEncoder.Nvenc, double start = 0)
    {
        var args = TranscodePlan.Arguments(Request(video, transcode, start), new TranscodeCapability(encoder, null, 1), out var output);
        return (args, output);
    }

    private static string Graph(List<string> args) => args[args.IndexOf("-filter_complex") + 1];

    private static readonly TranscodeRequest Auto1080 = new(1920, 1080, null, null);

    [Fact]
    public void Hevc_10_bit_stays_on_the_gpu_from_decode_to_encode()
    {
        var (args, output) = Plan(Video(), Auto1080, start: 1800.5);

        Assert.Equal(["-init_hw_device", "cuda=cu:0", "-filter_hw_device", "cu", "-hwaccel", "cuda", "-hwaccel_output_format", "cuda", "-threads", "1", "-ss", "1800.5"],
            args.Skip(4).Take(12));
        Assert.Equal("[0:0]format=nv12|p010le|cuda,hwupload,scale_cuda=w=1920:h=1040:format=nv12:reset_sar=1[v]", Graph(args));
        Assert.Contains("h264_nvenc", args);
        Assert.Equal("48", args[args.IndexOf("-g") + 1]); // 2 s at 23.976
        Assert.Equal("12000k", args[args.IndexOf("-maxrate") + 1]);
        Assert.Equal("24000k", args[args.IndexOf("-bufsize") + 1]);
        Assert.Equal(["-map", "[v]", "-map", "0:1"], args.Skip(args.IndexOf("-filter_complex") + 2).Take(4));
        Assert.Equal("pipe:1", args[^1]);
        Assert.Equal((1920, 1040, true), (output.Width, output.Height, output.GpuDecode));
        Assert.Equal("HEVC 10-bit 1920×1040 → H.264 1920×1040", output.Summary);
    }

    [Theory]
    [InlineData("h264", "yuv420p", 8, true)]
    [InlineData("h264", "yuv420p10le", 10, false)] // High 10: Turing can't, decoded in software and uploaded
    [InlineData("hevc", "yuv422p10le", 10, false)]
    [InlineData("hevc", "yuv444p", 8, true)]
    [InlineData("av1", "yuv420p", 8, false)]
    [InlineData("mpeg4", "yuv420p", 8, true)]
    [InlineData("vc1", "yuv420p", 8, true)]
    [InlineData("mpeg2video", "yuv422p", 8, false)]
    [InlineData("msmpeg4v3", "yuv420p", 8, false)]
    public void Nvdec_decodes_what_turing_can_and_the_rest_is_uploaded(string codec, string pix, int depth, bool gpu)
    {
        var (args, output) = Plan(Video(codec, pix: pix, bitDepth: depth), Auto1080);
        Assert.Equal(gpu, output.GpuDecode);
        Assert.Equal(gpu, args.Contains("-hwaccel"));
        Assert.StartsWith("[0:0]format=nv12|p010le|cuda,hwupload,", Graph(args)); // the same graph either way
    }

    [Fact]
    public void Hdr_and_dolby_vision_are_scaled_in_10_bit_then_tone_mapped()
    {
        foreach (var video in new[] { Video(width: 3840, height: 2080, transfer: "smpte2084"), Video(width: 3840, height: 2080, transfer: "smpte2084", dv: 8) })
        {
            var (args, output) = Plan(video, Auto1080);
            Assert.EndsWith(
                "scale_cuda=w=1920:h=1040:format=p010le:reset_sar=1,tonemap_cuda=format=nv12:tonemap=bt2390:p=bt709:t=bt709:m=bt709[v]", Graph(args));
            Assert.Equal((1920, 1040), (output.Width, output.Height));
        }
        Assert.Equal("HEVC 10-bit Dolby Vision 8 3840×2080 → H.264 1920×1040", Plan(Video(width: 3840, height: 2080, transfer: "smpte2084", dv: 8), Auto1080).Output.Summary);
    }

    [Fact]
    public void Anamorphic_interlaced_and_rotated_pictures_come_out_square_upright_and_progressive()
    {
        var dvd = Plan(Video("mpeg2video", 720, 576, "yuv420p", 8, field: "tt", sar: "64:45", fps: 25), Auto1080);
        Assert.Equal("[0:0]format=nv12|p010le|cuda,hwupload,bwdif_cuda=0:-1:1,scale_cuda=w=1024:h=576:format=nv12:reset_sar=1[v]", Graph(dvd.Args));
        Assert.Equal("50", dvd.Args[dvd.Args.IndexOf("-g") + 1]);

        var avi = Plan(Video("mpeg4", 720, 528, "yuv420p", 8, field: "unknown"), Auto1080);
        Assert.Contains("bwdif_cuda=0:-1:1", Graph(avi.Args)); // unknown: only frames flagged interlaced
        var hevc = Plan(Video(width: 3840, height: 2160, field: "unknown"), Auto1080);
        Assert.DoesNotContain("bwdif", Graph(hevc.Args)); // it never says "progressive", and the step holds a lot of video memory

        var phone = Plan(Video("h264", 1920, 1080, "yuv420p", 8, rotation: 90), Auto1080);
        Assert.Contains("-noautorotate", phone.Args);
        Assert.Contains("transpose_cuda=dir=clock,scale_cuda=w=1080:h=1920", Graph(phone.Args)); // a portrait box fits a portrait video
        Assert.Equal((1080, 1920), (phone.Output.Width, phone.Output.Height));
    }

    [Theory]
    [InlineData(1920, 800, 1920, 1080, 1920, 800)]   // never upscaled, wide film untouched in its box
    [InlineData(1920, 800, 1280, 720, 1280, 534)]    // 720p of a wide film
    [InlineData(3840, 2160, 1920, 1080, 1920, 1080)]
    [InlineData(1080, 1920, 1920, 1080, 1080, 1920)] // portrait video, landscape box: long side to long side
    [InlineData(720, 528, 854, 480, 654, 480)]
    public void Pictures_fit_their_box_without_upscaling(int w, int h, int boxW, int boxH, int outW, int outH) =>
        Assert.Equal((outW, outH), TranscodePlan.Fit(w, h, boxW, boxH));

    [Theory]
    [InlineData(3840, 2080, null, 40_000)]
    [InlineData(2560, 1440, null, 20_000)]
    [InlineData(1920, 800, null, 12_000)]
    [InlineData(1280, 720, null, 6_000)]
    [InlineData(720, 528, null, 3_000)]
    [InlineData(2560, 1440, 1440, 16_000)]
    [InlineData(1920, 1080, 1080, 10_000)]
    [InlineData(1280, 534, 720, 5_000)]
    [InlineData(854, 480, 480, 2_000)]
    public void Bitrate_caps_follow_the_picture_or_the_menu(int w, int h, int? quality, int kbps) =>
        Assert.Equal(kbps, TranscodePlan.MaxrateKbps(w, h, quality));

    [Fact]
    public void A_chosen_quality_uses_its_box_and_cap()
    {
        var (args, output) = Plan(Video(width: 1920, height: 800), new TranscodeRequest(1280, 720, 720, null));
        Assert.Equal((1280, 534), (output.Width, output.Height));
        Assert.Equal("5000k", args[args.IndexOf("-maxrate") + 1]);
    }

    [Fact]
    public void Pgs_on_a_cropped_film_pads_the_picture_back_to_the_canvas()
    {
        var burn = new BurnIn(3, null, 1920, 1080);
        var (args, output) = Plan(Video(width: 1920, height: 800), new TranscodeRequest(1920, 1080, null, burn), start: 600);

        // The film again as the subtitles' own input, read from 10 s earlier and offset back: a subtitle already on
        // screen at 600 s shows at once.
        Assert.Equal(["-i", "file:/media/film.mkv", "-ss", "590", "-itsoffset", "-10", "-canvas_size", "1920x1080", "-i", "file:/media/film.mkv"],
            args.Skip(args.IndexOf("-noautorotate") + 1).Take(10));
        Assert.Equal(
            "[0:0]format=nv12|p010le|cuda,hwupload,scale_cuda=w=1920:h=800:format=nv12:reset_sar=1,pad_cuda=w=1920:h=1080:x=0:y=140,setsar=1[base];" +
            "[1:3]scale=1920:1080,format=yuva420p,hwupload[sub];[base][sub]overlay_cuda=eof_action=pass[v]", Graph(args));
        Assert.Equal((1920, 1080), (output.Width, output.Height));
        Assert.Equal("12000k", args[args.IndexOf("-maxrate") + 1]);
    }

    [Fact]
    public void A_canvas_matching_the_picture_is_scaled_onto_it()
    {
        // DVD subtitles over the anamorphic DVD itself: same storage size, so the same pixel aspect: no padding.
        var dvd = Video("mpeg2video", 720, 576, "yuv420p", 8, sar: "64:45", fps: 25);
        var (args, output) = Plan(dvd, new TranscodeRequest(1920, 1080, null, new BurnIn(2, null, 720, 576)));
        Assert.Contains("[1:2]scale=1024:576,format=yuva420p,hwupload[sub]", Graph(args));
        Assert.DoesNotContain("pad_cuda", Graph(args));
        Assert.Equal((1024, 576), (output.Width, output.Height));

        // A DVD canvas over a DVD cropped to 720×436 (same SAR): padded back to 576 lines' worth.
        var cropped = Video("h264", 720, 436, "yuv420p", 8, sar: "64:45");
        var (_, padded) = Plan(cropped, new TranscodeRequest(1920, 1080, null, new BurnIn(2, null, 720, 576)));
        Assert.Equal((1024, 576), (padded.Width, padded.Height));
    }

    [Fact]
    public void A_sidecar_is_a_second_input_seeking_with_the_first()
    {
        // ffmpeg measures the sidecar from its first subtitle (38.122 s). Read from 10 s before 75 s: seek 26.878 into it,
        // and offset back so its time T plays at T - 75.
        var (args, _) = Plan(Video(), new TranscodeRequest(1920, 1080, null, new BurnIn(null, "/media/film.nl.sup", 1920, 1080, 38.122)), start: 75);
        var second = args.LastIndexOf("-i");
        Assert.Equal(["-ss", "26.878", "-itsoffset", "-10", "-canvas_size", "1920x1080", "-i", "file:/media/film.nl.sup"], args.Skip(second - 6).Take(8));
        // Before its first subtitle: no seek, delayed by the difference.
        var (early, _) = Plan(Video(), new TranscodeRequest(1920, 1080, null, new BurnIn(null, "/media/film.nl.sup", 1920, 1080, 38.122)), start: 10);
        Assert.Equal(["-itsoffset", "28.122", "-canvas_size", "1920x1080", "-i", "file:/media/film.nl.sup"], early.Skip(early.LastIndexOf("-i") - 4).Take(6));
        Assert.Contains("pad_cuda=w=1920:h=1080:x=0:y=20,setsar=1[base];[1:0]scale=1920:1080,format=yuva420p,hwupload[sub]", Graph(args)); // 1040 lines under a 1080 canvas
    }

    [Fact]
    public void The_cpu_path_uses_software_filters_and_stops_at_1080p()
    {
        var (args, output) = Plan(Video(width: 3840, height: 2080, transfer: "smpte2084"), new TranscodeRequest(3840, 2160, null, new BurnIn(4, null, 1920, 1080)),
            TranscodeEncoder.Cpu);
        Assert.DoesNotContain("-hwaccel", args);
        Assert.DoesNotContain("-init_hw_device", args);
        Assert.Equal(
            "[0:0]scale=1920:1040:flags=bicubic,setsar=1,tonemapx=tonemap=bt2390:p=bt709:t=bt709:m=bt709:format=yuv420p,pad=1920:1080:0:20[base];" +
            "[1:4]scale=1920:1080[sub];[base][sub]overlay=eof_action=pass,format=yuv420p[v]", Graph(args));
        Assert.Equal(["-c:v", "libx264", "-preset", "veryfast", "-crf", "22"], args.Skip(args.IndexOf("-c:v")).Take(6));
        Assert.Equal((1920, 1080, TranscodeEncoder.Cpu), (output.Width, output.Height, output.Encoder));
    }

    [Fact]
    public void Pgs_and_idx_canvases_are_read_from_their_first_bytes()
    {
        // A Matroska packet starts with the bare Presentation Composition Segment: 1920×1080.
        Assert.Equal((1920, 1080), TranscodePlan.PgsCanvas(Convert.FromHexString("16001307800438100000800000010000000002a1")));
        // A .sup file wraps each segment in "PG", PTS and DTS.
        Assert.Equal((1280, 720), TranscodePlan.PgsCanvas([.. "PG"u8, 0, 0, 0, 0, 0, 0, 0, 0, 0x16, 0, 0x13, 0x05, 0x00, 0x02, 0xD0]));
        Assert.Null(TranscodePlan.PgsCanvas("not a subtitle"u8));
        Assert.Equal((720, 576), TranscodePlan.IdxCanvas("# VobSub index file, v7\nsize: 720x576\norg: 0, 0\n"));
        Assert.Equal(38.122, TranscodePlan.IdxStart("size: 720x576\nid: nl, index: 0\ntimestamp: 00:00:38:122, filepos: 000000000\n"), 3);
        Assert.Equal(1.0, TranscodePlan.SupStart([.. "PG"u8, 0, 1, 0x5F, 0x90, 0, 0, 0, 0, 0x16]), 3); // 90000 ticks
        Assert.Null(TranscodePlan.IdxCanvas("# nothing"));
    }

    [Fact]
    public void The_audio_is_always_converted_so_the_output_starts_exactly_at_the_start()
    {
        var copy = new RemuxRequest(new PlaybackSource(new MediaFile { RelativePath = "film.mkv" }, "/media/film.mkv", [Video(), Audio]), 42, Audio, false, Auto1080);
        var args = TranscodePlan.Arguments(copy, new TranscodeCapability(TranscodeEncoder.Nvenc, null, 1), out _);
        Assert.Equal(["-c:a", "aac"], args.Skip(args.IndexOf("-c:a")).Take(2));
    }

    [Fact]
    public void Gpu_busy_errors_are_told_apart()
    {
        Assert.True(Remuxer.IsGpuBusy("[h264_nvenc @ 0x5] OpenEncodeSessionEx failed: incompatible client key (21): (no details)"));
        Assert.True(Remuxer.IsGpuBusy("CUDA_ERROR_OUT_OF_MEMORY: out of memory"));
        Assert.False(Remuxer.IsGpuBusy("Impossible to convert between the formats supported by the filter"));
    }
}
