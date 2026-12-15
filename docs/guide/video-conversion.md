# Video conversion

Browsers play only some kinds of video. StroopwafelCast converts the rest while you watch, on NVIDIA, Intel or AMD
graphics or the processor, and only as much as it has to.

- **Played as it is:** H.264 video with AAC or MP3 sound in MP4, VP9 or AV1 in WebM, and HEVC or AV1 where the
  browser and the device can decode them.
- **Repackaged:** the same video and sound in another container (MKV, AVI, TS). That costs almost nothing.
- **Sound converted:** AC-3, E-AC-3, DTS and TrueHD become stereo AAC; the picture is copied. Also cheap.
- **Picture converted** to H.264: video the browser can't decode (MPEG-2, VC-1, HEVC on older browsers), a
  picture subtitle on an iPhone (Blu-ray and DVD subtitles are drawn into the picture there; elsewhere the player
  draws them), a smaller size from the Quality menu,
  interlaced video (TV recordings, DVDs), and HDR on a screen that can't show it (it's turned into normal colours).
  This is the heavy kind.

## NVIDIA

The card converts several films at once, many times faster than they play, while the processor stays free.

1. Install the NVIDIA driver on the computer and the
   [NVIDIA Container Toolkit](https://docs.nvidia.com/datacenter/cloud-native/container-toolkit/latest/install-guide.html).
2. In `compose.yaml`, remove the `#` in front of the `deploy:` block, and `docker compose up -d`.

The log says right after starting whether the card works: "Transcodes use NVENC on …", or "No NVIDIA encoder (…)".
Administration → System → **Status** shows it too. On TrueNAS, see [TrueNAS SCALE](truenas.md).

## Intel

The graphics built into most Intel processors (and Intel Arc cards) convert several films at once, 4K HDR too.
Nothing needs installing: the drivers come with StroopwafelCast.

1. In `compose.yaml`, remove the `#` in front of `devices:` and in front of the `/dev/dri` line, and
   `docker compose up -d`.

The log says right after starting whether it works: "Transcodes use VAAPI on Intel graphics (…)". Administration →
System → **Status** shows it too.

> [!NOTE]
> Linux only for now: on Windows, StroopwafelCast converts on NVIDIA or the processor.

## AMD

AMD graphics (built into Ryzen processors with Radeon graphics, or a Radeon card) work the same way as Intel: remove
the `#` in front of `devices:` and in front of the `/dev/dri` line in `compose.yaml`. The log then says "Transcodes use
VAAPI on AMD Radeon …".

> [!WARNING]
> AMD hasn't been tried yet. If the log says it's used but videos don't play, choose **Processor** (see below) and
> [open an issue](https://github.com/StroopwafelCast/stroopwafelcast/issues) with the log.

## More than one

With an NVIDIA card and Intel or AMD graphics, StroopwafelCast uses the NVIDIA card. To use another, pick it next to
**Transcoding** in Administration → System → **Status**: Automatic, the card, the graphics, or Processor. The change
applies to the next video.

## Without any

The processor does it, at most two films at a time and at most at 1080p. A recent desktop processor keeps up easily;
on a small NAS processor a 4K or HEVC film may not.

When every conversion is in use, the next person gets "Too many videos are being converted" until one stops.
