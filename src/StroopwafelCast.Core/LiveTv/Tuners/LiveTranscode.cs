using System.Globalization;
using StroopwafelCast.Core.Playback;
using StroopwafelCast.Core.Probing;

namespace StroopwafelCast.Core.LiveTv.Tuners;

/// <summary>
/// What ffmpeg reads: its input options ending with <c>-i …</c>, the <c>-map</c> of the picture and the sound, and
/// whether the picture is copied as it is. <paramref name="TeletextMap"/>: teletext to copy to stdout
/// (<see cref="Hls.LiveSubtitles"/>).
/// </summary>
public sealed record LiveTranscodeInput(IReadOnlyList<string> InputArgs, string VideoMap, string AudioMap, bool Copy, string? TeletextMap = null);

/// <summary>
/// ffmpeg arguments for one live channel: a transport stream on stdin (a tuner's service, an HTTP MPEG-TS stream) or
/// an input ffmpeg opens itself (HLS) → H.264 + AAC as HLS (MPEG-TS segments) in a folder, a sliding window of
/// <paramref name="windowSegments"/>. H.264 every browser plays (8-bit 4:2:0, progressive, up to 1080p) is copied
/// (<see cref="CanCopy"/>); anything else is transcoded with M6's helpers: NVDEC where Turing decodes the codec, CUDA
/// filters, NVENC (or VAAPI on Intel/AMD, the same shape, HDR tone-mapped on the CPU in between); deinterlaced at field rate only when the probe says interlaced (on progressive video that would
/// double the frame rate and halve the bitrate cap); keyframes by time. The CPU path stops at 720p and never doubles
/// the frame rate (libx264 manages one 1080p50 stream at 1.7× on this machine, not two). The sound is always AAC:
/// AC-3, E-AC-3, MP2 and LATM are never trusted in a browser.
/// </summary>
public static class LiveTranscode
{
    public const int SegmentSeconds = 2;
    public const int CpuMaxWidth = 1280, CpuMaxHeight = 720;

    /// <summary>A transport stream on stdin. Default probing waits 5 s (7 with a listed PID that never gets packets); the stream is known from our probe.</summary>
    public static readonly IReadOnlyList<string> PipedInput =
        ["-analyzeduration", "500000", "-probesize", "1000000", "-fpsprobesize", "0", "-f", "mpegts", "-i", "pipe:0"];

    /// <summary>
    /// The channel's teletext as it is, on stdout, for <see cref="Hls.LiveSubtitles"/>. When the broadcast's clock jumps
    /// more than 10 s, ffmpeg corrects all times from the next picture or sound on, so a few teletext packets before it
    /// still have the new clock. Those would push the times of all later ones forward: the filter gives them the time of
    /// the one before. A pause in the teletext looks the same at first, so times that go on normally for a second count again.
    /// </summary>
    private static IEnumerable<string> TeletextOutput(string map) =>
        ["-map", map, "-c:s", "copy", "-bsf:s", $"setts=ts='{TeletextTimes}'",
            .. SameStart, "-f", "mpegts", "-flush_packets", "1", "pipe:1"];

    /// <summary>Register 0 holds the first time after a jump.</summary>
    private const string TeletextTimes =
        "if(eq(N,0)+lte(abs(PTS-PREV_OUTPTS)*TB,10),PTS,"
        + "if(gt(abs(PTS-PREV_INPTS)*TB,10),st(0,PTS)*0+PREV_OUTPTS+1,"
        + "if(gt((PTS-ld(0))*TB,1),PTS,PREV_OUTPTS+1)))";

    /// <summary>
    /// ffmpeg moves an output whose first time is below zero (a picture with B-frames, text sent before the picture), and
    /// only that one. Starting both at 10 s keeps the segments and the teletext on one clock.
    /// </summary>
    private static readonly string[] SameStart = ["-output_ts_offset", "10"];

    public static bool IsInterlaced(ProbeStream video) => video.FieldOrder is "tt" or "bb" or "tb" or "bt";

    /// <summary>
    /// H.264 every browser decodes as it is: 8-bit 4:2:0, progressive (TS often says "unknown": taken as progressive,
    /// as for transcodes), not HDR or turned, up to 1080p and 60 fps.
    /// </summary>
    public static bool CanCopy(ProbeStream video) =>
        video.Codec == "h264"
        && video.PixelFormat is null or "yuv420p" or "yuvj420p"
        && (video.BitDepth ?? 8) == 8
        && !IsInterlaced(video)
        && !TranscodePlan.IsHdr(video)
        && video.Rotation is null or 0
        && video.Width is > 0 and <= 1920 && video.Height is > 0 and <= 1080
        && (video.FrameRate ?? 0) <= 61;

    public static List<string> Arguments(LiveTranscodeInput input, ProbeStream video, ProbeStream audio, TranscodeCapability hardware, int maxrateKbps,
        string folder, string prefix, int windowSegments, bool append, out TranscodeOutput output)
    {
        var vaapi = hardware.Encoder == TranscodeEncoder.Vaapi ? hardware.Vaapi : null;
        var encoder = hardware.Encoder == TranscodeEncoder.Nvenc ? TranscodeEncoder.Nvenc : vaapi is not null ? TranscodeEncoder.Vaapi : TranscodeEncoder.Cpu;
        var args = new List<string> { "-nostdin", "-hide_banner", "-v", "error" };
        if (input.Copy)
        {
            args.AddRange(["-fflags", "+genpts+discardcorrupt"]);
            args.AddRange(input.InputArgs);
            if (input.TeletextMap is { } teletext) args.AddRange(TeletextOutput(teletext));
            args.AddRange(["-map", input.VideoMap, "-map", input.AudioMap, "-c:v", "copy"]);
            var (w, h) = TranscodePlan.DisplaySize(video);
            output = new TranscodeOutput(w, h, 0, false, encoder, $"{TranscodePlan.Name(video)} {video.Width}×{video.Height} copied");
        }
        else
        {
            var cuda = encoder == TranscodeEncoder.Nvenc;
            var gpu = encoder != TranscodeEncoder.Cpu;
            var gpuDecode = cuda ? TranscodePlan.NvdecDecodes(video) : vaapi is not null && TranscodePlan.VaapiDecodes(video, vaapi.Decodes);
            var hdr = TranscodePlan.IsHdr(video);
            var interlaced = IsInterlaced(video);
            var (displayWidth, displayHeight) = TranscodePlan.DisplaySize(video);
            var (width, height) = gpu
                ? TranscodePlan.Fit(displayWidth, displayHeight, 1920, 1080)
                : TranscodePlan.Fit(displayWidth, displayHeight, CpuMaxWidth, CpuMaxHeight);
            var maxrate = Math.Min(maxrateKbps, TranscodePlan.MaxrateKbps(width, height, null));

            if (cuda) args.AddRange(["-init_hw_device", "cuda=cu:0", "-filter_hw_device", "cu"]);
            if (cuda && gpuDecode) args.AddRange(["-hwaccel", "cuda", "-hwaccel_output_format", "cuda"]);
            if (vaapi is not null) args.AddRange(["-init_hw_device", $"vaapi=va:{vaapi.Path}", "-filter_hw_device", "va"]);
            if (vaapi is not null && gpuDecode) args.AddRange(["-hwaccel", "vaapi", "-hwaccel_output_format", "vaapi", "-hwaccel_device", "va"]);
            args.AddRange(["-fflags", "+genpts+discardcorrupt"]);
            args.AddRange(input.InputArgs);

            var chain = new List<string>();
            if (vaapi is not null)
            {
                chain.Add("format=nv12|p010le|vaapi");
                chain.Add("hwupload");
                if (interlaced) chain.Add("deinterlace_vaapi=rate=field"); // 1080i50 → 50p
                chain.Add(hdr ? TranscodePlan.VaapiHdrChain(vaapi, video, width, height) : $"scale_vaapi=w={width}:h={height}:format=nv12");
                chain.Add("setsar=1");
            }
            else if (cuda)
            {
                chain.Add("format=nv12|p010le|cuda");
                chain.Add("hwupload");
                if (interlaced) chain.Add("bwdif_cuda=1:-1:1"); // 1080i50 → 50p
                if (hdr)
                {
                    chain.Add($"scale_cuda=w={width}:h={height}:format=p010le:reset_sar=1");
                    chain.Add("tonemap_cuda=format=nv12:tonemap=bt2390:p=bt709:t=bt709:m=bt709");
                }
                else chain.Add($"scale_cuda=w={width}:h={height}:format=nv12:reset_sar=1");
                chain.Add("setsar=1");
            }
            else
            {
                if (interlaced) chain.Add("bwdif=0:-1:1");
                chain.Add($"scale={width}:{height}:flags=bicubic");
                chain.Add("setsar=1");
                chain.Add(hdr ? "tonemapx=tonemap=bt2390:p=bt709:t=bt709:m=bt709:format=yuv420p" : "format=yuv420p");
            }
            if (input.TeletextMap is { } teletext) args.AddRange(TeletextOutput(teletext));
            args.AddRange(["-map", input.VideoMap, "-map", input.AudioMap, "-vf", string.Join(',', chain)]);

            var rate = $"{maxrate}k";
            var buffer = $"{maxrate * 2}k";
            var keyframes = $"expr:gte(t,n_forced*{SegmentSeconds})";
            if (vaapi is not null)
                args.AddRange([.. TranscodePlan.VaapiEncoder(vaapi, maxrate), "-g", "600", "-force_key_frames", keyframes]);
            else args.AddRange(cuda
                ? ["-c:v", "h264_nvenc", "-preset", "p4", "-tune", "hq", "-rc", "vbr", "-cq", "23", "-b:v", "0", "-maxrate", rate, "-bufsize", buffer,
                    "-bf", "0", "-spatial-aq", "1", "-profile:v", "high", "-g", "600", "-forced-idr", "1", "-force_key_frames", keyframes]
                : ["-c:v", "libx264", "-preset", "veryfast", "-crf", "22", "-maxrate", rate, "-bufsize", buffer,
                    "-bf", "0", "-profile:v", "high", "-g", "600", "-force_key_frames", keyframes]);
            output = new TranscodeOutput(width, height, maxrate, gpuDecode, encoder,
                $"{TranscodePlan.Name(video)} {video.Width}×{video.Height}{(interlaced ? "i" : "")} → H.264 {width}×{height}");
        }
        args.AddRange(audio.Channels == 1 ? ["-c:a", "aac", "-b:a", "128k", "-ac", "1"] : ["-c:a", "aac", "-b:a", "192k", "-ac", "2"]);
        args.AddRange(["-ar", "48000", "-sn", "-dn", "-map_metadata", "-1", "-max_muxing_queue_size", "4096"]);

        var flags = "delete_segments+independent_segments+program_date_time+temp_file";
        // A restart continues the same playlist: ffmpeg reads it, keeps the media sequence and marks a discontinuity.
        if (append) flags += "+append_list";
        if (input.TeletextMap is not null) args.AddRange(SameStart);
        args.AddRange(["-f", "hls", "-hls_time", SegmentSeconds.ToString(CultureInfo.InvariantCulture),
            "-hls_list_size", windowSegments.ToString(CultureInfo.InvariantCulture), "-hls_delete_threshold", "8",
            "-hls_flags", flags, "-hls_segment_type", "mpegts",
            "-hls_segment_filename", Path.Combine(folder, prefix + "-%d.ts"),
            "-progress", "pipe:2", "-stats_period", "5",
            Path.Combine(folder, PlaylistName)]);
        return args;
    }

    public const string PlaylistName = "index.m3u8";

    /// <summary>The <c>-map</c> of a transport stream's PID.</summary>
    public static string Pid(int pid) => "0:i:" + pid.ToString(CultureInfo.InvariantCulture);
}
