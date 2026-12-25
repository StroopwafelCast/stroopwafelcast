# Video conversion

Browsers can play only some types of video. StroopwafelCast converts the other types while you watch. It uses NVIDIA,
Intel or AMD graphics, or the processor. It converts only the parts that the browser cannot play.

- **No conversion:** H.264 video with AAC or MP3 sound in MP4, and VP9 or AV1 in WebM. Also HEVC or AV1, if the browser
  and the device can decode them.
- **New container:** the video and sound stay the same, but the container changes (MKV, AVI, TS). This needs almost no
  processor time.
- **Sound conversion:** AC-3, E-AC-3, DTS and TrueHD become stereo AAC. The picture does not change. This also needs
  little processor time.
- **Picture conversion** to H.264: this is the heavy type. StroopwafelCast does it for:
  - Video that the browser cannot decode (MPEG-2, VC-1, HEVC on older browsers).
  - A picture subtitle (Blu-ray or DVD) on an iPhone, where it becomes part of the picture. On other devices, the player
    draws it.
  - A smaller size from the Quality menu.
  - Interlaced video (TV recordings, DVDs).
  - HDR on a screen that cannot show it. The conversion changes HDR to normal colours.

## NVIDIA

The card converts several movies at the same time, much faster than they play. The processor stays free.

1. Install the NVIDIA driver on the computer.
2. Install the
   [NVIDIA Container Toolkit](https://docs.nvidia.com/datacenter/cloud-native/container-toolkit/latest/install-guide.html).
3. In `compose.yaml`, remove the `#` in front of the `deploy:` block.
4. Run `docker compose up -d`.

Immediately after the start, the log shows if the card works: "Transcodes use NVENC on …", or "No NVIDIA encoder (…)".
Administration → System → **Status** also shows it. On TrueNAS, see [TrueNAS SCALE](truenas.md).

## Intel

On a Synology NAS, the [package](synology.md) uses the graphics without extra steps. For Docker on a NAS, see
[Intel graphics](synology.md#intel-graphics).

Most Intel processors have built-in graphics. These graphics, and Intel Arc cards, convert several movies at the same
time, also in 4K HDR. You do not need to install drivers, because StroopwafelCast includes them.

1. In `compose.yaml`, remove the `#` in front of `devices:` and in front of the `/dev/dri` line.
2. Run `docker compose up -d`.

Immediately after the start, the log shows if the graphics work: "Transcodes use VAAPI on Intel graphics (…)".
Administration → System → **Status** also shows it.

On some small processors, for example in a NAS, the graphics also convert the colours of HDR movies. This is much faster
there, but very bright colours can look a little different. StroopwafelCast measures at the start which of the two to use.
If the computer was busy at that moment, the result can be wrong. To choose yourself, go to Administration → System →
**Transcoding** → **HDR conversion**:

- **Automatic** shows what StroopwafelCast uses now: the processor or the graphics.
- **Processor (better colours):** choose this if HDR movies play well.
- **Graphics (faster):** choose this if HDR movies stop to buffer.

HLG and some Dolby Vision movies always use the processor for the colours, so they can still be too slow.

> [!NOTE]
> This works only on Linux at this time. On Windows, StroopwafelCast converts on NVIDIA or the processor.

## AMD

AMD graphics work the same way as Intel graphics. Use a Radeon card, or a Ryzen processor with Radeon graphics.
In `compose.yaml`, remove the `#` in front of `devices:` and in front of the `/dev/dri` line. The log then says
"Transcodes use VAAPI on AMD Radeon …".

> [!WARNING]
> Nobody has tested AMD graphics yet. If the log shows AMD but videos do not play, choose **Processor** (see below).
> Then [open an issue](https://github.com/StroopwafelCast/stroopwafelcast/issues) with the log.

## More than one

If the computer has an NVIDIA card and Intel or AMD graphics, StroopwafelCast uses the NVIDIA card. To change this, go
to Administration → System → **Transcoding** and use the menu **Hardware**. Choose Automatic, the card, the
graphics, or Processor. The change applies to the next video.

## Without any

Without a graphics card, the processor converts the video. It converts a maximum of two movies at the same time, at a
maximum of 1080p. A recent desktop processor is fast enough. A small NAS processor can be too slow for a 4K or HEVC movie.
A [Raspberry Pi 4](install.md#raspberry-pi) is only fast enough for 480p.

To change the maximum number, go to Administration → System → **Transcoding**.

When all conversions are in use, the next person gets "Too many videos are being converted". This person must wait until
one conversion stops.
