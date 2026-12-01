/**
 * Dev only (`npm run dev`, `dev:lan`): what this device's browser says it can play, and what the player planned and
 * what failed, written by the dev server to `data/tv-input.log` (through the TV input log's endpoint,
 * `vite-tv-log.ts`). Made for the Xbox app (2026-11-30: HEVC was transcoded there, and the player's status line
 * doesn't say whether the browser said no or the original failed), useful on any TV. Production builds drop it.
 */

const session = `media-${Math.random().toString(36).slice(2, 6)}`

export function devReport(type: string, fields: Record<string, unknown>) {
  if (!import.meta.env.DEV) return
  const event = {
    at: Date.now(),
    t: Math.round(performance.now()),
    type,
    ...fields,
  }
  void fetch("/__tvlog", {
    method: "POST",
    body: JSON.stringify({ session, events: [event] }),
    keepalive: true,
  }).catch(() => {})
}

/** One codec string per question: Main and Main10 HEVC as `hvc1` and `hev1`, with H.264 as the control. */
const VIDEO: [string, string][] = [
  ["H.264 High", 'video/mp4; codecs="avc1.640028"'],
  ["HEVC Main hvc1", 'video/mp4; codecs="hvc1.1.6.L120.90"'],
  ["HEVC Main hev1", 'video/mp4; codecs="hev1.1.6.L120.90"'],
  ["HEVC Main10 hvc1", 'video/mp4; codecs="hvc1.2.4.L120.90"'],
  ["HEVC Main10 hev1 4K", 'video/mp4; codecs="hev1.2.4.L153.90"'],
  ["AV1 8-bit", 'video/mp4; codecs="av01.0.08M.08"'],
  ["AV1 10-bit", 'video/mp4; codecs="av01.0.08M.10"'],
  ["VP9", 'video/webm; codecs="vp09.00.40.08"'],
]

async function decoding(type: "file" | "media-source", contentType: string) {
  if (!navigator.mediaCapabilities) return "no mediaCapabilities"
  try {
    const r = await navigator.mediaCapabilities.decodingInfo({
      type,
      video: {
        contentType,
        width: 1920,
        height: 1080,
        bitrate: 8_000_000,
        framerate: 24,
      },
    })
    return `supported=${r.supported} smooth=${r.smooth} powerEfficient=${r.powerEfficient}`
  } catch (e) {
    return `error ${e instanceof Error ? e.message : String(e)}`
  }
}

/** Once at start: the device, then a line per codec. */
export async function reportMediaSupport() {
  if (!import.meta.env.DEV) return
  devReport("device", {
    ua: navigator.userAgent,
    hdrScreen: window.matchMedia?.("(dynamic-range: high)").matches ?? false,
    screen: `${screen.width}x${screen.height}@${devicePixelRatio}`,
    viewport: `${innerWidth}x${innerHeight}`,
    mse: !!window.MediaSource,
  })
  const video = document.createElement("video")
  for (const [name, type] of VIDEO) {
    devReport("codec", {
      name,
      type,
      canPlayType: video.canPlayType(type) || "no",
      mse: window.MediaSource?.isTypeSupported(type) ?? "no MediaSource",
      file: await decoding("file", type),
      mediaSource: await decoding("media-source", type),
    })
  }
}
