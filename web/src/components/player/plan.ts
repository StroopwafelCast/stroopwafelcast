import type { Schemas } from "@/api/client"
import { devReport } from "@/lib/dev-media-report"

export type PlaybackInfo = Schemas["PlaybackInfo"]
export type Method = "direct" | "remux" | "audio" | "transcode"

/** The player's Quality menu: Auto, or a box the picture is transcoded into. */
export type Quality = "auto" | "1440" | "1080" | "720" | "480"

/** The box of each choice (wide films come out less tall: 1920×800 at 720p is 1280×534). */
export const QUALITY_BOXES: Record<
  Exclude<Quality, "auto">,
  [number, number]
> = {
  "1440": [2560, 1440],
  "1080": [1920, 1080],
  "720": [1280, 720],
  "480": [854, 480],
}

/** The choices smaller than the source (only those mean anything), largest first. */
export function qualityChoices(info: PlaybackInfo): Exclude<Quality, "auto">[] {
  return (["1440", "1080", "720", "480"] as const).filter((q) =>
    smallerThanSource(info, q)
  )
}

function smallerThanSource(info: PlaybackInfo, q: Exclude<Quality, "auto">) {
  const [w, h] = QUALITY_BOXES[q]
  const width = info.video?.width ?? 0
  const height = info.video?.height ?? 0
  return Math.max(width, height) > w || Math.min(width, height) > h
}

/**
 * Auto's box: the screen in device pixels, landscape, rounded up to 720p/1080p/1440p/2160p. It only sizes a transcode
 * that happens anyway (a 4K film on a 1080p screen transcodes at 1080p); it never forces one by itself.
 */
export function autoBox() {
  const long = Math.max(screen.width, screen.height) * (devicePixelRatio || 1)
  const short = Math.min(screen.width, screen.height) * (devicePixelRatio || 1)
  const tiers: [number, number][] = [
    [1280, 720],
    [1920, 1080],
    [2560, 1440],
    [3840, 2160],
  ]
  const [w, h] =
    tiers.find(([w, h]) => w >= long - 8 && h >= short - 8) ??
    tiers[tiers.length - 1]
  return `${w}x${h}`
}

/** The ways to play a file in this browser, best first; empty with a reason when none can work. */
export type Plan = { methods: Method[]; reason?: string }

const video = () => document.createElement("video")

/** canPlayType says "" (no), "maybe" or "probably". */
const can = (type: string) => video().canPlayType(type) !== ""

/**
 * Whether this browser decodes the video. H.264, VP9 and friends: canPlayType with the full codec string. HEVC and
 * AV1 depend on hardware, so mediaCapabilities (which knows) decides; it can still be wrong, which the player's
 * runtime checks catch.
 */
async function videoSupported(v: NonNullable<PlaybackInfo["video"]>) {
  if (!v.codecString) return false
  if (v.dvProfile === 5) return false // Dolby Vision 5: wrong colours without a Dolby decoder
  const contentType = `video/mp4; codecs="${v.codecString}"`
  if (
    (v.codec === "hevc" || v.codec === "av1") &&
    navigator.mediaCapabilities
  ) {
    try {
      const result = await navigator.mediaCapabilities.decodingInfo({
        type: "file",
        video: {
          contentType,
          width: v.width ?? 1920,
          height: v.height ?? 1080,
          bitrate: v.bitrate ?? 8_000_000,
          framerate: v.frameRate ?? 24,
        },
      })
      return result.supported
    } catch {
      return can(contentType)
    }
  }
  return can(contentType)
}

export function audioSupported(a: PlaybackInfo["audio"][number]) {
  return (
    a.browserSafe &&
    !!a.codecString &&
    can(`audio/mp4; codecs="${a.codecString}"`)
  )
}

function containerSupported(
  info: PlaybackInfo,
  audio?: PlaybackInfo["audio"][number]
) {
  const codecs = [info.video?.codecString, audio?.codecString]
    .filter(Boolean)
    .join(", ")
  switch (info.container) {
    case "mp4":
    case "mov":
      return true // the codecs were checked as MP4 already
    case "webm":
      return can(`video/webm; codecs="${codecs}"`)
    case "mkv":
      return can(`video/x-matroska; codecs="${codecs}"`)
    default:
      return false
  }
}

const VIDEO_NAMES: Record<string, string> = {
  hevc: "HEVC",
  h264: "H.264",
  av1: "AV1",
  vp9: "VP9",
  mpeg4: "MPEG-4",
  mpeg2video: "MPEG-2",
  vc1: "VC-1",
}

/** "HEVC 10-bit", "MPEG-4". */
/** HDR10, HLG or Dolby Vision. */
export function isHdr(v: PlaybackInfo["video"]) {
  return !!v && (v.hdr !== null || v.dvProfile != null)
}

/**
 * Whether HDR video shows as it should here: on a screen that says it can show HDR, or in Apple's WebKit (Safari, every
 * iPhone browser), which tone-maps HDR to the screen itself. Elsewhere (Firefox and Chrome on Linux, an SDR screen on
 * Windows) the picture comes out grey and flat, so HDR is transcoded: the server tone-maps it to SDR.
 */
function showsHdr() {
  if (navigator.vendor === "Apple Computer, Inc.") return true
  return window.matchMedia?.("(dynamic-range: high)").matches ?? false
}

export function videoName(v: PlaybackInfo["video"]) {
  if (!v) return "this"
  const name = VIDEO_NAMES[v.codec] ?? v.codec.toUpperCase()
  return v.bitDepth && v.bitDepth > 8 ? `${name} ${v.bitDepth}-bit` : name
}

/**
 * Direct play needs the container, the video and the default audio track to work as they are (a browser can't pick
 * another track). Otherwise the video is copied into fragmented MP4 with the chosen audio copied (remux) or converted
 * to AAC (audio). AC-3, E-AC-3, DTS and TrueHD are never trusted: they play silently in Chrome and Firefox.
 * Transcoding (the video re-encoded to H.264) is what's left when the browser can't decode the video, what a burned-in
 * picture subtitle or a smaller quality needs, the first thing to try for HDR on a screen that can't show it (see
 * showsHdr) and for interlaced video (browsers show the fields combed; the transcode deinterlaces), the original
 * staying as a fallback, and the last thing to try when everything else failed (a browser can claim HEVC and then show
 * no picture).
 */
async function plannedMethods(
  info: PlaybackInfo,
  audioIndex: number | null,
  { quality, burn }: { quality: Quality; burn: string | null }
): Promise<Plan> {
  const transcodeOnly = (): Plan =>
    info.canTranscode
      ? { methods: ["transcode"] }
      : {
          methods: [],
          reason:
            "This needs transcoding, and the server has no ffmpeg to do it.",
        }
  if (burn !== null) return transcodeOnly()
  if (quality !== "auto" && smallerThanSource(info, quality))
    return transcodeOnly()
  if (info.video && !(await videoSupported(info.video)))
    return info.canTranscode
      ? { methods: ["transcode"] }
      : {
          methods: [],
          reason: `This browser can't play ${videoName(info.video)} video, and the server has no ffmpeg to transcode it.`,
        }
  const audio =
    info.audio.find((a) => a.index === audioIndex) ??
    info.audio.find((a) => a.isDefault)
  if (!audio) return { methods: containerSupported(info) ? ["direct"] : [] }

  const methods: Method[] = []
  const audioOk = audioSupported(audio)
  if (audioOk && audio.isDefault && containerSupported(info, audio))
    methods.push("direct")
  if (audioOk && audio.copyable) methods.push("remux")
  methods.push("audio")
  if (info.canTranscode && info.video) {
    if ((isHdr(info.video) && !showsHdr()) || info.video.interlaced)
      methods.unshift("transcode")
    else methods.push("transcode")
  }
  return { methods }
}

/** The plan (see plannedMethods); in dev, also what was checked, for `data/tv-input.log` (`dev-media-report.ts`). */
export async function planFor(
  info: PlaybackInfo,
  audioIndex: number | null,
  options: { quality: Quality; burn: string | null }
): Promise<Plan> {
  const plan = await plannedMethods(info, audioIndex, options)
  if (import.meta.env.DEV)
    devReport("plan", {
      item: info.itemId,
      container: info.container,
      video: info.video?.codecString,
      videoSupported: info.video ? await videoSupported(info.video) : undefined,
      hdr: isHdr(info.video),
      hdrScreen: showsHdr(),
      quality: options.quality,
      methods: plan.methods.join(","),
      reason: plan.reason,
    })
  return plan
}
