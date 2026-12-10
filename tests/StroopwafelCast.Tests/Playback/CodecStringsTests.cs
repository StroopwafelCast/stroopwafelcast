using System.Text.Json;
using StroopwafelCast.Core.Playback;
using StroopwafelCast.Core.Probing;

namespace StroopwafelCast.Tests.Playback;

public sealed class CodecStringsTests
{
    private static ProbeStream Video(string codec, string? profile, int? level, int height = 1080, int depth = 8) =>
        new(0, "video", codec, profile, null, null, false, false, null, null, 1920, height, depth, null, null, level);

    private static ProbeStream Audio(string codec, string? profile = null) =>
        new(1, "audio", codec, profile, null, null, true, false, 2, "stereo", null, null, null, null, null);

    [Theory]
    [InlineData("h264", "High", 41, 1080, 8, "avc1.640029")]
    [InlineData("h264", "High", 40, 1080, 8, "avc1.640028")]
    [InlineData("h264", "Main", 31, 720, 8, "avc1.4D001F")]
    [InlineData("h264", "Constrained Baseline", 30, 480, 8, "avc1.42E01E")]
    [InlineData("h264", "High 10", 51, 2160, 10, "avc1.6E0033")]
    [InlineData("h264", "High", null, 2160, 8, "avc1.640033")] // probed before M4: level from the resolution
    [InlineData("hevc", "Main 10", 153, 2160, 10, "hvc1.2.4.L153.B0")]
    [InlineData("hevc", "Main", null, 1080, 8, "hvc1.1.6.L120.B0")]
    [InlineData("vp9", "Profile 0", -99, 1080, 8, "vp09.00.40.08")]
    [InlineData("av1", "Main", 8, 1080, 8, "av01.0.08M.08")]
    [InlineData("av1", "Main", null, 2160, 10, "av01.0.12M.10")]
    public void Video_codec_strings(string codec, string profile, int? level, int height, int depth, string expected) =>
        Assert.Equal(expected, CodecStrings.Video(Video(codec, profile, level, height, depth)));

    [Theory]
    [InlineData("aac", "LC", "mp4a.40.2", true)]
    [InlineData("aac", "HE-AAC", "mp4a.40.5", true)]
    [InlineData("mp3", null, "mp4a.6B", true)]
    [InlineData("opus", null, "opus", true)]
    [InlineData("ac3", null, "ac-3", false)]
    [InlineData("eac3", null, "ec-3", false)]
    [InlineData("dts", "DTS-HD MA", "dtsc", false)]
    [InlineData("truehd", null, "mlpa", false)]
    public void Audio_codec_strings(string codec, string? profile, string expected, bool safe)
    {
        Assert.Equal(expected, CodecStrings.Audio(Audio(codec, profile)));
        Assert.Equal(safe, CodecStrings.IsBrowserSafeAudio(codec));
    }

    [Fact]
    public void Streams_probed_before_M4_still_read()
    {
        const string old = """[{"Index":0,"Type":"video","Codec":"h264","Profile":"High","Language":null,"Title":null,"Default":true,"Forced":false,"Channels":null,"ChannelLayout":null,"Width":1920,"Height":1080,"BitDepth":8,"PixelFormat":"yuv420p","ColorTransfer":null}]""";
        var stream = Assert.Single(JsonSerializer.Deserialize<List<ProbeStream>>(old)!);
        Assert.Equal("h264", stream.Codec);
        Assert.Null(stream.Level);
        Assert.Null(stream.FrameRate);
    }

    [Fact]
    public void Probe_reads_level_frame_rate_tag_start_time_and_dolby_vision()
    {
        const string json = """
            {"streams": [{"index": 0, "codec_type": "video", "codec_name": "hevc", "profile": "Main 10", "level": 153, "width": 3840, "height": 2160,
                          "pix_fmt": "yuv420p10le", "avg_frame_rate": "24000/1001", "codec_tag_string": "[0][0][0][0]",
                          "side_data_list": [{"side_data_type": "DOVI configuration record", "dv_profile": 5}]},
                         {"index": 1, "codec_type": "video", "codec_name": "mjpeg", "disposition": {"attached_pic": 1}},
                         {"index": 2, "codec_type": "audio", "codec_name": "eac3", "channels": 6}],
             "format": {"format_name": "matroska,webm", "duration": "100.5", "start_time": "0.042000"}}
            """;
        var result = FfprobeService.Parse(json);
        var video = result.Video!;
        Assert.Equal(153, video.Level);
        Assert.Equal(23.976, video.FrameRate);
        Assert.Null(video.CodecTag);
        Assert.Equal(5, video.DvProfile);
        Assert.Equal(0.042, result.StartTime);
        Assert.DoesNotContain(result.Streams, s => s.Codec == "mjpeg"); // cover art isn't a stream to play
    }
}
