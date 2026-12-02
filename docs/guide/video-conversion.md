# Video conversion

Browsers play only some kinds of video. StroopwafelCast converts the rest while you watch, on an NVIDIA graphics card
or the processor, and only as much as it has to.

- **Played as it is:** H.264 video with AAC or MP3 sound in MP4, VP9 or AV1 in WebM, and HEVC or AV1 where the
  browser and the device can decode them.
- **Repackaged:** the same video and sound in another container (MKV, AVI, TS). That costs almost nothing.
- **Sound converted:** AC-3, E-AC-3, DTS and TrueHD become stereo AAC; the picture is copied. Also cheap.
- **Picture converted** to H.264: video the browser can't decode (MPEG-2, VC-1, HEVC on older browsers), a
  picture subtitle (Blu-ray and DVD subtitles are drawn into the picture), a smaller size from the Quality menu,
  interlaced video (TV recordings, DVDs), and HDR on a screen that can't show it (it's turned into normal colours).
  This is the heavy kind.

## With an NVIDIA graphics card

The card converts several films at once, many times faster than they play, while the processor stays free.

1. Install the NVIDIA driver on the computer and the
   [NVIDIA Container Toolkit](https://docs.nvidia.com/datacenter/cloud-native/container-toolkit/latest/install-guide.html).
2. In `compose.yaml`, remove the `#` in front of the `deploy:` block, and `docker compose up -d`.

The log says right after starting whether the card works: "Transcodes use NVENC on …", or "No NVIDIA encoder (…)".
Administration → System → **Status** shows it too. On TrueNAS, see [TrueNAS SCALE](truenas.md).

## Without one

The processor does it, at most two films at a time and at most at 1080p. A recent desktop processor keeps up easily;
on a small NAS processor a 4K or HEVC film may not. Intel and AMD graphics aren't used yet.

When every conversion is in use, the next person gets "Too many videos are being converted" until one stops. A
paused film gives its conversion up after a few minutes and picks up where it was when you press play.
