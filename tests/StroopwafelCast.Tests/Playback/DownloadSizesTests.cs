using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Playback;
using StroopwafelCast.Core.Probing;
using StroopwafelCast.Tests.Support;

namespace StroopwafelCast.Tests.Playback;

public sealed class DownloadSizesTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("download-sizes-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static ProbeStream Video(string codec, int width = 1920, int height = 1080, double fps = 24) =>
        new(0, "video", codec, null, null, null, true, false, null, null, width, height, 8, "yuv420p", null, null, fps);

    private static ProbeStream Audio(int index, string codec, int channels = 6) =>
        new(index, "audio", codec, null, "eng", null, index == 1, false, channels, null, null, null, null, null, null);

    private const double Hour = 3600;

    private static SizeInputs File(ProbeStream video, IReadOnlyList<ProbeStream> audio, Dictionary<int, long> rates, long bytes = 0) =>
        new(Hour, bytes, video, audio, rates);

    private static readonly Func<ProbeStream, bool> CopyAll = _ => false;

    private DownloadSizes Sizes() => new(new FfmpegLocator(null), new StroopwafelCastPaths(_dir), new CapturingLogger<DownloadSizes>());

    [Fact]
    public void A_lean_hevc_source_predicts_its_own_bitrate_scaled_not_the_cap()
    {
        // 1 Mbit/s HEVC at 1080p: H.264 needs 1.6 times as much, and 720p keeps (0.44)^0.75 of it: about 0.87 Mbit/s.
        var file = File(Video("hevc"), [Audio(1, "aac", 2)], new() { [0] = 1_000_000, [1] = 128_000 });
        var bytes = DownloadSizes.Predict(file, 720, TranscodeEncoder.Nvenc, CopyAll, 1);
        var video = 1_000_000 * 1.6 * Math.Pow(1280 * 720 / (1920.0 * 1080), 0.75) * Hour / 8;
        Assert.Equal((long)((video + 128_000 * Hour / 8) * DownloadSizes.Overhead), bytes);
        // Far below the 5 Mbit/s cap the sheet showed before (2.3 GB an hour).
        Assert.InRange(bytes, 400_000_000, 500_000_000);
    }

    [Fact]
    public void A_rich_source_predicts_what_a_constant_quality_encode_usually_takes()
    {
        // A 30 Mbit/s H.264 disc copy: scaled it would hit the cap, but CQ 23 at 720p takes about 2.2 Mbit/s.
        var file = File(Video("h264"), [], new() { [0] = 30_000_000 });
        var video = DownloadSizes.RawVideoBytes(file, 720, TranscodeEncoder.Nvenc);
        Assert.Equal(DownloadSizes.TypicalKbps(1280, 720, 24) * 1000 * Hour / 8, video, 1);
        Assert.InRange(DownloadSizes.TypicalKbps(1280, 720, 24), 2000, 2400);
    }

    [Fact]
    public void Copied_tracks_keep_their_bitrate_and_converted_ones_get_aac()
    {
        var file = File(Video("h264"), [Audio(1, "eac3"), Audio(2, "dts")], new() { [0] = 4_000_000, [1] = 640_000, [2] = 1_509_000 });
        var bytes = DownloadSizes.AudioBytes(file, a => a.Codec == "dts");
        Assert.Equal((long)((640_000 + 192_000) * Hour / 8), bytes);
    }

    [Fact]
    public void Without_stated_bitrates_the_video_is_what_the_file_size_leaves_after_the_audio()
    {
        // 2 GB an hour: 4.44 Mbit/s, less a Dolby Digital 5.1 track's usual 448 kbit/s.
        var file = File(Video("h264"), [Audio(1, "ac3")], [], bytes: 2_000_000_000);
        Assert.Equal((long)(2_000_000_000L * 8 / Hour - 448_000), DownloadSizes.SourceVideoBps(file));
        Assert.Equal((long)((DownloadSizes.SourceVideoBps(file) + 448_000) * Hour / 8 * DownloadSizes.Overhead), DownloadSizes.PredictCopy(file, CopyAll));
    }

    [Fact]
    public void A_correction_never_takes_the_video_past_the_sizes_cap()
    {
        var file = File(Video("h264"), [], new() { [0] = 30_000_000 });
        var bytes = DownloadSizes.Predict(file, 480, TranscodeEncoder.Nvenc, CopyAll, correction: 10);
        Assert.Equal((long)(2_000_000 * Hour / 8 * DownloadSizes.Overhead), bytes);
    }

    [Fact]
    public void On_the_cpu_a_1440p_download_is_made_at_1080p()
    {
        Assert.Equal((1920, 1080), DownloadSizes.OutputSize(Video("hevc", 3840, 2160), 1440, TranscodeEncoder.Cpu));
        Assert.Equal((2560, 1440), DownloadSizes.OutputSize(Video("hevc", 3840, 2160), 1440, TranscodeEncoder.Nvenc));
    }

    [Fact]
    public void Finished_conversions_correct_later_predictions_once_there_are_enough()
    {
        var file = File(Video("hevc"), [Audio(1, "aac", 2)], new() { [0] = 1_000_000, [1] = 128_000 });
        var sizes = Sizes();
        var predictedVideo = DownloadSizes.RawVideoBytes(file, 720, TranscodeEncoder.Nvenc);
        var audio = DownloadSizes.AudioBytes(file, CopyAll);
        long Made(double ratio) => (long)((predictedVideo * ratio + audio) * DownloadSizes.Overhead);

        sizes.Learn(file, 720, TranscodeEncoder.Nvenc, CopyAll, Made(1.4));
        sizes.Learn(file, 720, TranscodeEncoder.Nvenc, CopyAll, Made(1.6));
        Assert.Equal(1, sizes.Correction(TranscodeEncoder.Nvenc, "hevc"));
        sizes.Learn(file, 720, TranscodeEncoder.Nvenc, CopyAll, Made(1.5));
        Assert.Equal(1.5, sizes.Correction(TranscodeEncoder.Nvenc, "hevc"), 2);

        // Another codec on the same encoder borrows from everything it made; another encoder starts from nothing.
        Assert.Equal(1.5, sizes.Correction(TranscodeEncoder.Nvenc, "h264"), 2);
        Assert.Equal(1, sizes.Correction(TranscodeEncoder.Cpu, "hevc"));

        // Kept in the data folder for the next start.
        Assert.Equal(1.5, Sizes().Correction(TranscodeEncoder.Nvenc, "hevc"), 2);
    }

    [Fact]
    public void Only_the_last_conversions_count()
    {
        var file = File(Video("h264"), [], new() { [0] = 2_000_000 });
        var sizes = Sizes();
        var predicted = DownloadSizes.RawVideoBytes(file, 720, TranscodeEncoder.Vaapi);
        for (var i = 0; i < DownloadSizes.Kept; i++) sizes.Learn(file, 720, TranscodeEncoder.Vaapi, CopyAll, (long)(predicted * 0.5 * DownloadSizes.Overhead));
        for (var i = 0; i < DownloadSizes.Kept / 2 + 1; i++)
            sizes.Learn(file, 720, TranscodeEncoder.Vaapi, CopyAll, (long)(predicted * 0.8 * DownloadSizes.Overhead));
        Assert.Equal(0.8, sizes.Correction(TranscodeEncoder.Vaapi, "h264"), 2);
    }

    [Fact]
    public void Stream_bitrates_come_from_an_mp4_or_a_matroska_tag()
    {
        var rates = DownloadSizes.ParseRates("""
            {"streams": [
              {"index": 0, "codec_type": "video", "bit_rate": "766962", "tags": {}},
              {"index": 1, "codec_type": "audio", "tags": {"BPS": "640000"}},
              {"index": 2, "codec_type": "audio", "tags": {"BPS-eng": "192000"}},
              {"index": 3, "codec_type": "subtitle", "tags": {}}
            ]}
            """);
        Assert.Equal(new Dictionary<int, long> { [0] = 766_962, [1] = 640_000, [2] = 192_000 }, rates);
        Assert.Empty(DownloadSizes.ParseRates("not json"));
    }

    [Fact]
    public void A_track_the_phone_cant_play_or_an_mp4_cant_hold_is_converted()
    {
        var converts = DownloadSizes.Converts(["aac", "ac3"]);
        Assert.False(converts(Audio(1, "ac3")));
        Assert.True(converts(Audio(1, "eac3")));
        Assert.True(converts(Audio(1, "truehd")));
        Assert.False(DownloadSizes.Converts(null)(Audio(1, "eac3")));
    }
}
