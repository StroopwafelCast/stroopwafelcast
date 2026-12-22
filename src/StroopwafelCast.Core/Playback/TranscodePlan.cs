using System.Globalization;
using System.Text.RegularExpressions;
using StroopwafelCast.Core.Probing;

namespace StroopwafelCast.Core.Playback;

/// <summary>
/// A picture subtitle drawn into the video: an embedded stream of input 0, or a sidecar file read as a second input,
/// with the frame size it was authored on (PGS: its presentation size; DVD: its canvas). <paramref name="SidecarStart"/>
/// is the sidecar's first timestamp in seconds: ffmpeg measures an input's times and seeks from its first timestamp,
/// so a sidecar input is seeked and offset with that in mind (see <see cref="TranscodePlan.Arguments"/>).
/// </summary>
/// <param name="DiscSubpicture">
/// A DVD title's physical subpicture stream, carried in the disc pipe itself (<c>0:s:0</c>) with
/// <paramref name="Palette"/> (16 "rrggbb": ffmpeg's dvdsub decoder gets none from a pipe).
/// </param>
public sealed record BurnIn(
    int? StreamIndex, string? SidecarPath, int CanvasWidth, int CanvasHeight, double SidecarStart = 0, int? DiscSubpicture = null,
    IReadOnlyList<string>? Palette = null);

/// <summary>
/// How to transcode: the box the picture must fit in (the device's screen for Auto, or the Quality menu's choice;
/// never upscaled; orientation-free), the menu's height when the user chose one (lower bitrate caps), and an optional
/// subtitle to burn in.
/// </summary>
public sealed record TranscodeRequest(int BoxWidth, int BoxHeight, int? QualityHeight, BurnIn? Burn);

/// <summary>What a transcode produces, for the response headers, the player's info line and the log.</summary>
public sealed record TranscodeOutput(int Width, int Height, int MaxrateKbps, bool GpuDecode, TranscodeEncoder Encoder, string Summary);

/// <summary>
/// Turns a source and a <see cref="TranscodeRequest"/> into ffmpeg arguments: H.264 in fragmented MP4, starting with
/// an IDR frame exactly at the requested time. On NVENC everything after decoding stays on the GPU (CUDA filters,
/// no copies through system memory); NVDEC decodes what Turing can, anything else is decoded in software and uploaded
/// in the same graph (so ffmpeg's own silent software fallback, e.g. for H.264 High 10, also works). VAAPI (Intel, AMD)
/// has the same shape with VAAPI filters, except HDR: tonemap_vaapi crushed the shadows, so the scaled 10-bit frames
/// come down for the CPU's tonemapx and go back up for the encoder (docs/transcoding.md).
/// </summary>
public static partial class TranscodePlan
{
    /// <summary>The CPU path stops at 1080p: libx264 needs about 9 cores for one 1080p stream already.</summary>
    public const int CpuMaxWidth = 1920, CpuMaxHeight = 1080;

    /// <summary>Video codecs and pixel formats the Turing NVDEC decodes (H.264 only 8-bit 4:2:0; HEVC not 4:2:2; no AV1).</summary>
    public static bool NvdecDecodes(ProbeStream video)
    {
        var pix = video.PixelFormat ?? "yuv420p";
        bool Is420(bool highBitDepth) => pix is "yuv420p" or "yuvj420p" || (highBitDepth && pix is "yuv420p10le" or "yuv420p12le");
        return video.Codec switch
        {
            "h264" => Is420(false) && (video.BitDepth ?? 8) == 8,
            "hevc" => Is420(true) || pix.StartsWith("yuv444p", StringComparison.Ordinal),
            "vp9" => Is420(true),
            "vc1" or "wmv3" or "mpeg1video" or "mpeg2video" or "mpeg4" or "vp8" => Is420(false),
            _ => false,
        };
    }

    /// <summary>
    /// Whether a VAAPI device decodes this video, by what vainfo listed (<see cref="TranscodeHardware.VainfoDecodes"/>);
    /// 4:2:0 only. Must be right: asking VAAPI for a codec the chip lacks (AV1 on a UHD 630) fails the transcode.
    /// </summary>
    public static bool VaapiDecodes(ProbeStream video, IReadOnlySet<string> decodes)
    {
        var pix = video.PixelFormat ?? "yuv420p";
        var eight = pix is "yuv420p" or "yuvj420p" && (video.BitDepth ?? 8) == 8;
        var ten = pix is "yuv420p10le";
        return video.Codec switch
        {
            "h264" => eight && decodes.Contains("h264"),
            "hevc" => (eight && decodes.Contains("hevc")) || (ten && decodes.Contains("hevc10")),
            "vp9" => (eight && decodes.Contains("vp9")) || (ten && decodes.Contains("vp910")),
            "av1" => (eight || ten) && decodes.Contains("av1"),
            "mpeg2video" => eight && decodes.Contains("mpeg2video"),
            "vc1" or "wmv3" => eight && decodes.Contains("vc1"),
            "vp8" => eight && decodes.Contains("vp8"),
            _ => false,
        };
    }

    /// <summary>
    /// The HDR filters on VAAPI: scale in 10-bit on the GPU, then down to the CPU for tonemapx (bt2390, as on NVIDIA: the
    /// colours are better than tonemap_vaapi's), then up again for the encoder. 4K HDR → 1080p ran 3.1× real time on a UHD
    /// 630. Where that copy is too slow (<see cref="VaapiDevice.HdrOnChip"/>), HDR10 stays on the chip. HLG and Dolby Vision
    /// without HDR10 don't: tonemap_vaapi only knows HDR10.
    /// </summary>
    public static string VaapiHdrChain(VaapiDevice device, ProbeStream video, int width, int height) =>
        device.HdrOnChip && video.ColorTransfer == "smpte2084" && video.DvProfile != 5 ? VaapiHdrOnChip(width, height) :
        $"scale_vaapi=w={width}:h={height}:format=p010,hwdownload,format=p010le,tonemapx=tonemap=bt2390:p=bt709:t=bt709:m=bt709:format=nv12,hwupload";

    /// <summary>
    /// HDR10 to SDR on the chip. Alone, tonemap_vaapi is far too dark: 100 nits came out at 129, not 170. Brightness 16
    /// before it gives 173, and black stays black (a chart on Gemini Lake, docs/transcoding.md).
    /// </summary>
    public static string VaapiHdrOnChip(int width, int height) =>
        $"scale_vaapi=w={width}:h={height}:format=p010,procamp_vaapi=b=16,tonemap_vaapi=format=nv12:p=bt709:t=bt709:m=bt709";

    /// <summary>
    /// h264_vaapi with what the device took in detection: QVBR (quality 23 under the cap, like NVENC's CQ 23) or plain VBR
    /// (two thirds of the cap), the low-power entrypoint where that's the one that encodes.
    /// </summary>
    public static List<string> VaapiEncoder(VaapiDevice device, int maxrateKbps)
    {
        var args = new List<string> { "-c:v", "h264_vaapi" };
        if (device.LowPower) args.AddRange(["-low_power", "1"]);
        args.AddRange(device.Qvbr
            ? ["-rc_mode", "QVBR", "-global_quality", "23", "-b:v", $"{maxrateKbps}k"]
            : ["-rc_mode", "VBR", "-b:v", $"{maxrateKbps * 2 / 3}k"]);
        args.AddRange(["-maxrate", $"{maxrateKbps}k", "-bufsize", $"{maxrateKbps * 2}k", "-bf", "0", "-profile:v", "high"]);
        return args;
    }

    /// <summary>Rotation on VAAPI, as the file says (<c>-noautorotate</c>).</summary>
    public static string[] VaapiRotation(int? rotation) => rotation switch
    {
        90 => ["transpose_vaapi=dir=clock"],
        270 => ["transpose_vaapi=dir=cclock"],
        180 => ["transpose_vaapi=dir=reversal"],
        _ => [],
    };

    public static bool IsHdr(ProbeStream video) =>
        video.ColorTransfer is "smpte2084" or "arib-std-b67" || video.DvProfile is not null;

    /// <summary>The picture as shown: square pixels (anamorphic DVD 720×576 at 64:45 → 1024×576), turned as the file says.</summary>
    public static (int Width, int Height) DisplaySize(ProbeStream video)
    {
        double width = video.Width ?? 0, height = video.Height ?? 0;
        if (Sar(video.SampleAspectRatio) is { } sar) width *= sar;
        return video.Rotation is 90 or 270 ? (Even(height), Even(width)) : (Even(width), Even(height));
    }

    /// <summary>
    /// Fits a picture into a box without upscaling, long side to long side (a portrait phone video in a landscape
    /// box keeps its size), even dimensions.
    /// </summary>
    public static (int Width, int Height) Fit(int width, int height, int boxWidth, int boxHeight)
    {
        if (width <= 0 || height <= 0) return (Math.Max(2, Even(width)), Math.Max(2, Even(height)));
        double longSide = Math.Max(width, height), shortSide = Math.Min(width, height);
        double boxLong = Math.Max(boxWidth, boxHeight), boxShort = Math.Min(boxWidth, boxHeight);
        var scale = Math.Min(1, Math.Min(boxLong / longSide, boxShort / shortSide));
        return (Math.Max(2, Even(width * scale)), Math.Max(2, Even(height * scale)));
    }

    /// <summary>The Quality menu's sizes (and a download's): the box a height fits the picture into, or null for another height.</summary>
    public static (int Width, int Height)? QualityBox(int height) => height switch
    {
        1440 => (2560, 1440),
        1080 => (1920, 1080),
        720 => (1280, 720),
        480 => (854, 480),
        _ => null,
    };

    /// <summary>The bitrate cap: by pixel count for Auto (quality first: CQ 23 decides, this only caps), fixed for the Quality menu.</summary>
    public static int MaxrateKbps(int width, int height, int? qualityHeight) => qualityHeight switch
    {
        >= 1440 => 16_000,
        >= 1080 => 10_000,
        >= 720 => 5_000,
        > 0 => 2_000,
        _ => ((long)width * height) switch
        {
            > 4_500_000 => 40_000,
            > 2_300_000 => 20_000,
            > 1_000_000 => 12_000,
            > 450_000 => 6_000,
            _ => 3_000,
        },
    };

    /// <summary>
    /// Where burned-in subtitles go: a canvas taller than the (cropped) picture means the film was cut out of that frame,
    /// so the picture is padded back to it (black bars, as authored) and subtitles land where they were placed; any other
    /// canvas is scaled onto the picture. A DVD canvas as wide as the stored video shares its pixel aspect.
    /// </summary>
    public static (int Height, int Top) PadFor(ProbeStream video, BurnIn burn, int outWidth, int outHeight)
    {
        double canvasAspect = burn.CanvasWidth / (double)Math.Max(1, burn.CanvasHeight);
        if (burn.CanvasWidth == video.Width && Sar(video.SampleAspectRatio) is { } sar) canvasAspect *= sar;
        var pictureAspect = outWidth / (double)outHeight;
        if (canvasAspect >= pictureAspect * 0.98) return (outHeight, 0);
        var padded = Even(outWidth / canvasAspect);
        return (padded, Even((padded - outHeight) / 2.0));
    }

    public static List<string> Arguments(RemuxRequest request, TranscodeCapability hardware, out TranscodeOutput output)
    {
        var t = request.Transcode ?? throw new ArgumentException("Not a transcode.", nameof(request));
        var video = request.Source.Video ?? throw new RemuxException("The file has no video stream.");
        var vaapi = hardware.Encoder == TranscodeEncoder.Vaapi ? hardware.Vaapi : null;
        var encoder = hardware.Encoder == TranscodeEncoder.Nvenc ? TranscodeEncoder.Nvenc : vaapi is not null ? TranscodeEncoder.Vaapi : TranscodeEncoder.Cpu;
        var cuda = encoder == TranscodeEncoder.Nvenc;
        var gpu = encoder != TranscodeEncoder.Cpu;
        var gpuDecode = cuda ? NvdecDecodes(video) : vaapi is not null && VaapiDecodes(video, vaapi.Decodes);
        var hdr = IsHdr(video);

        var (displayWidth, displayHeight) = DisplaySize(video);
        int boxWidth = t.BoxWidth, boxHeight = t.BoxHeight;
        if (!gpu) (boxWidth, boxHeight) = (Math.Min(boxWidth, CpuMaxWidth), Math.Min(boxHeight, CpuMaxHeight));
        var (width, height) = Fit(displayWidth, displayHeight, boxWidth, boxHeight);
        var (frameHeight, padTop) = t.Burn is { } burn ? PadFor(video, burn, width, height) : (height, 0);
        var maxrate = MaxrateKbps(width, frameHeight, t.QualityHeight);
        var gop = Math.Max(12, (int)Math.Round((video.FrameRate is > 0 and < 121 ? video.FrameRate.Value : 25) * 2));

        var args = new List<string> { "-nostdin", "-hide_banner", "-v", "error" };
        if (cuda) args.AddRange(["-init_hw_device", "cuda=cu:0", "-filter_hw_device", "cu"]);
        // One thread: the GPU decodes, and ffmpeg keeps a decoded picture in video memory for each thread (264 MB for 4K).
        if (cuda && gpuDecode) args.AddRange(["-hwaccel", "cuda", "-hwaccel_output_format", "cuda", "-threads", "1"]);
        if (vaapi is not null) args.AddRange(["-init_hw_device", $"vaapi=va:{vaapi.Path}", "-filter_hw_device", "va"]);
        if (vaapi is not null && gpuDecode) args.AddRange(["-hwaccel", "vaapi", "-hwaccel_output_format", "vaapi", "-hwaccel_device", "va"]);
        var disc = request.Source.Piped;
        if (request.Source.Bluray is not null)
        {
            // As a disc title below: from the picture at or before the start, trimmed at the output.
            args.Add("-noautorotate");
            if (t.Burn is { } inPipe) args.AddRange(["-canvas_size", $"{inPipe.CanvasWidth}x{inPipe.CanvasHeight}"]);
            args.AddRange(Remuxer.BlurayInput(request));
            if (request.DiscSkip > 0.001) args.AddRange(["-ss", request.DiscSkip.ToString("0.###", CultureInfo.InvariantCulture)]);
        }
        else if (disc)
        {
            // A disc title comes through stdin from the VOBU at or before the start (DvdTitleStream). ffmpeg can't seek a
            // pipe, and an input -ss there misplaced the start by seconds, so the trim is an output option: decode from the
            // VOBU, drop what comes before the start (under a second).
            args.Add("-noautorotate");
            if (t.Burn is { DiscSubpicture: not null } discBurn)
            {
                args.AddRange(["-canvas_size", $"{discBurn.CanvasWidth}x{discBurn.CanvasHeight}"]);
                if (discBurn.Palette is { Count: 16 } palette) args.AddRange(["-palette", string.Join(',', palette)]);
            }
            // A download's pipe has every audio stream, each mapped by id: ffmpeg reads further to find them all.
            args.AddRange(request.Whole is null
                ? ["-analyzeduration", "1000000", "-probesize", "2000000", "-f", "mpeg", "-i", "pipe:0"]
                : ["-analyzeduration", "30000000", "-probesize", "50000000", "-f", "mpeg", "-i", "pipe:0"]);
            if (request.DiscSkip > 0.001) args.AddRange(["-ss", request.DiscSkip.ToString("0.###", CultureInfo.InvariantCulture)]);
        }
        else
        {
            var seek = request.Start > 0 ? request.Start.ToString("0.###", CultureInfo.InvariantCulture) : null;
            if (seek is not null) args.AddRange(["-ss", seek]);
            args.Add("-noautorotate"); // turned explicitly below, on the GPU too
            args.AddRange(["-i", "file:" + request.Source.FullPath]);
            if (t.Burn is { } subtitles) args.AddRange(SubtitleInput(request, subtitles));
        }
        // The disc pipe holds only the picture, the chosen sound (and subtitles to draw in), in the order ffmpeg finds them.
        var videoInput = disc ? "0:v:0" : $"0:{video.Index}";
        var audioInput = disc ? "0:a:0" : $"0:{request.Audio.Index}";

        var chain = new List<string>();
        if (vaapi is not null)
        {
            // The same graph for frames VAAPI decoded and frames decoded in software (uploaded here).
            chain.Add("format=nv12|p010le|vaapi");
            chain.Add("hwupload");
            if (MayBeInterlaced(video)) chain.Add("deinterlace_vaapi=rate=frame:auto=1"); // only frames flagged interlaced
            chain.AddRange(VaapiRotation(video.Rotation));
            chain.Add(hdr ? VaapiHdrChain(vaapi, video, width, height) : $"scale_vaapi=w={width}:h={height}:format=nv12");
            chain.Add("setsar=1");
            if (frameHeight != height) chain.Add($"pad_vaapi=w={width}:h={frameHeight}:x=0:y={padTop},setsar=1");
        }
        else if (cuda)
        {
            chain.Add("format=nv12|p010le|cuda");
            chain.Add("hwupload");
            if (MayBeInterlaced(video)) chain.Add("bwdif_cuda=0:-1:1"); // only frames flagged interlaced
            chain.AddRange(video.Rotation switch
            {
                90 => ["transpose_cuda=dir=clock"],
                270 => ["transpose_cuda=dir=cclock"],
                180 => ["transpose_cuda=dir=clock", "transpose_cuda=dir=clock"],
                _ => [],
            });
            if (hdr)
            {
                // Scale while still 10-bit, then tone-map to 8-bit SDR (Dolby Vision metadata applied too).
                chain.Add($"scale_cuda=w={width}:h={height}:format=p010le:reset_sar=1");
                chain.Add("tonemap_cuda=format=nv12:tonemap=bt2390:p=bt709:t=bt709:m=bt709");
            }
            else chain.Add($"scale_cuda=w={width}:h={height}:format=nv12:reset_sar=1");
            // pad_cuda changes the pixel aspect to keep the old picture's shape; the bars are real pixels here.
            if (frameHeight != height) chain.Add($"pad_cuda=w={width}:h={frameHeight}:x=0:y={padTop},setsar=1");
        }
        else
        {
            if (MayBeInterlaced(video)) chain.Add("bwdif=0:-1:1");
            chain.AddRange(video.Rotation switch
            {
                90 => ["transpose=clock"],
                270 => ["transpose=cclock"],
                180 => ["hflip", "vflip"],
                _ => [],
            });
            chain.Add($"scale={width}:{height}:flags=bicubic");
            chain.Add("setsar=1");
            chain.Add(hdr ? "tonemapx=tonemap=bt2390:p=bt709:t=bt709:m=bt709:format=yuv420p" : "format=yuv420p");
            if (frameHeight != height) chain.Add($"pad={width}:{frameHeight}:0:{padTop}");
        }

        string graph;
        if (t.Burn is { } b)
        {
            var subtitle = disc ? "0:s:0" : b.StreamIndex is { } index ? $"1:{index}" : "1:0";
            var picture = $"[{videoInput}]{string.Join(',', chain)}[base]";
            graph = encoder switch
            {
                TranscodeEncoder.Nvenc => $"{picture};[{subtitle}]scale={width}:{frameHeight},format=yuva420p,hwupload[sub];[base][sub]overlay_cuda=eof_action=pass[v]",
                TranscodeEncoder.Vaapi => $"{picture};[{subtitle}]scale={width}:{frameHeight},format=yuva420p,hwupload[sub];[base][sub]overlay_vaapi=eof_action=pass[v]",
                _ => $"{picture};[{subtitle}]scale={width}:{frameHeight}[sub];[base][sub]overlay=eof_action=pass,format=yuv420p[v]",
            };
        }
        else graph = $"[{videoInput}]{string.Join(',', chain)}[v]";
        args.AddRange(["-filter_complex", graph, "-map", "[v]", .. Remuxer.AudioMaps(request, audioInput)]);

        var rate = $"{maxrate}k";
        var buffer = $"{maxrate * 2}k";
        // No B-frames: with them the first picture comes a few frames after the start (the encoder's reordering
        // delay), and a browser asked to show the start of a replaced stream finds no picture there and waits forever.
        // Costs ~10-15 % bitrate at the same quality; also a little faster.
        if (vaapi is not null) args.AddRange([.. VaapiEncoder(vaapi, maxrate), "-g", gop.ToString(CultureInfo.InvariantCulture)]);
        else args.AddRange(cuda
            ? ["-c:v", "h264_nvenc", "-preset", "p4", "-tune", "hq", "-rc", "vbr", "-cq", "23", "-b:v", "0", "-maxrate", rate, "-bufsize", buffer,
                "-bf", "0", "-spatial-aq", "1", "-profile:v", "high", "-g", gop.ToString(CultureInfo.InvariantCulture)]
            : ["-c:v", "libx264", "-preset", "veryfast", "-crf", "22", "-maxrate", rate, "-bufsize", buffer,
                "-bf", "0", "-profile:v", "high", "-g", gop.ToString(CultureInfo.InvariantCulture)]);
        // The audio is always converted: a copied track starts at the source keyframe before the start (copies aren't
        // trimmed), and the output would follow it, putting picture and subtitles a second or so late.
        Remuxer.AddAudioAndOutput(args, request with { ConvertAudio = true });

        output = new TranscodeOutput(width, frameHeight, maxrate, gpuDecode, encoder,
            $"{Name(video)} {video.Width}×{video.Height} → H.264 {width}×{frameHeight}");
        return args;
    }

    /// <summary>
    /// Whether some pictures may need deinterlacing. Newer codecs never say "progressive" (ffprobe: unknown), and a
    /// deinterlacer they don't need holds 264 MB of video memory for 4K.
    /// </summary>
    public static bool MayBeInterlaced(ProbeStream video) =>
        video.FieldOrder is "tt" or "bb" or "tb" or "bt" ||
        video.FieldOrder != "progressive" && video.Codec is not ("hevc" or "av1" or "vp9" or "vp8");

    /// <summary>How far before the start the subtitles are read, so one already on screen there shows at once.</summary>
    public const double SubtitleLead = 10;

    /// <summary>
    /// The subtitles as their own input (the film again for an embedded track, else the sidecar file), read from
    /// <see cref="SubtitleLead"/> seconds before the start: ffmpeg only draws a subtitle from its own event, so one
    /// that began before a seek point would otherwise stay away until the next. ffmpeg starts an input at its first
    /// timestamp (a sidecar's first subtitle; the film's start for embedded tracks, already what -ss counts from) and
    /// seeks from there, so the input is seeked and offset to make subtitle time T play at T - start, like the video.
    /// </summary>
    private static List<string> SubtitleInput(RemuxRequest request, BurnIn burn)
    {
        var first = burn.StreamIndex is null ? burn.SidecarStart : 0;
        var from = request.Start - Math.Min(request.Start, SubtitleLead);
        var seek = Math.Max(0, from - first);
        var offset = seek + first - request.Start;
        var args = new List<string>();
        if (seek > 0.0005) args.AddRange(["-ss", seek.ToString("0.###", CultureInfo.InvariantCulture)]);
        if (Math.Abs(offset) > 0.0005) args.AddRange(["-itsoffset", offset.ToString("0.###", CultureInfo.InvariantCulture)]);
        args.AddRange(["-canvas_size", $"{burn.CanvasWidth}x{burn.CanvasHeight}", "-i", "file:" + (burn.SidecarPath ?? request.Source.FullPath)]);
        return args;
    }

    /// <summary>"HEVC 10-bit", "MPEG-4", "H.264": for the log and the player's info line.</summary>
    public static string Name(ProbeStream video)
    {
        var name = video.Codec switch
        {
            "hevc" => "HEVC",
            "h264" => "H.264",
            "mpeg4" => "MPEG-4",
            "mpeg2video" => "MPEG-2",
            "mpeg1video" => "MPEG-1",
            "vc1" or "wmv3" => "VC-1",
            "av1" => "AV1",
            "vp9" => "VP9",
            "vp8" => "VP8",
            { } other => other.ToUpperInvariant(),
            null => "Video",
        };
        if (video.BitDepth is > 8) name += $" {video.BitDepth}-bit";
        if (video.DvProfile is { } dv) name += $" Dolby Vision {dv}";
        else if (video.ColorTransfer == "smpte2084") name += " HDR10";
        else if (video.ColorTransfer == "arib-std-b67") name += " HLG";
        return name;
    }

    private static double? Sar(string? sar)
    {
        if (sar?.Split(':') is not [var n, var d]) return null;
        if (!double.TryParse(n, NumberStyles.Float, CultureInfo.InvariantCulture, out var num)
            || !double.TryParse(d, NumberStyles.Float, CultureInfo.InvariantCulture, out var den) || num <= 0 || den <= 0) return null;
        var value = num / den;
        return Math.Abs(value - 1) < 0.01 ? null : value;
    }

    private static int Even(double value) => (int)Math.Round(value / 2, MidpointRounding.AwayFromZero) * 2;

    // ---- Subtitle canvases ---------------------------------------------------------------------------

    /// <summary>
    /// A PGS presentation size from its first segments: in a <c>.sup</c> file each segment starts with "PG", a 4-byte
    /// PTS and DTS; in a Matroska packet the segments come bare. The Presentation Composition Segment (0x16) starts
    /// with the width and height.
    /// </summary>
    public static (int Width, int Height)? PgsCanvas(ReadOnlySpan<byte> data)
    {
        var at = 0;
        while (at + 3 <= data.Length)
        {
            if (data[at] == (byte)'P' && at + 1 < data.Length && data[at + 1] == (byte)'G') at += 10;
            if (at + 3 > data.Length) return null;
            var type = data[at];
            var length = (data[at + 1] << 8) | data[at + 2];
            if (type == 0x16 && at + 7 <= data.Length)
            {
                var width = (data[at + 3] << 8) | data[at + 4];
                var height = (data[at + 5] << 8) | data[at + 6];
                return width > 0 && height > 0 ? (width, height) : null;
            }
            if (type is < 0x14 or > 0x80) return null; // not a PGS segment
            at += 3 + length;
        }
        return null;
    }

    [GeneratedRegex(@"^\s*size:\s*(\d+)\s*x\s*(\d+)", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex IdxSize();

    [GeneratedRegex(@"^\s*timestamp:\s*(\d+):(\d+):(\d+):(\d+)", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex IdxTimestamp();

    /// <summary>A <c>.sup</c> file's first presentation time in seconds (the "PG" header's 90 kHz PTS).</summary>
    public static double SupStart(ReadOnlySpan<byte> data) =>
        data.Length >= 6 && data[0] == (byte)'P' && data[1] == (byte)'G'
            ? ((uint)data[2] << 24 | (uint)data[3] << 16 | (uint)data[4] << 8 | data[5]) / 90_000.0
            : 0;

    /// <summary>A VobSub <c>.idx</c> file's first "timestamp: 00:00:38:122".</summary>
    public static double IdxStart(string idx) =>
        IdxTimestamp().Match(idx) is { Success: true } m
            ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * 3600 + int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) * 60
              + int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture) + int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture) / 1000.0
            : 0;

    /// <summary>A VobSub <c>.idx</c> file's "size: 720x576" line.</summary>
    public static (int Width, int Height)? IdxCanvas(string idx) =>
        IdxSize().Match(idx) is { Success: true } m
            ? (int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture))
            : null;
}
