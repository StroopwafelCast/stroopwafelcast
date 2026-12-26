import {
  QUALITY_BOXES,
  qualityChoices,
  type PlaybackInfo,
  type Quality,
} from "./plan"

/**
 * Auto that follows the connection. YouTube and Netflix pick each next segment from a ladder of pre-encoded
 * qualities; StroopwafelCast has no ladder (one encode per viewer is what a home GPU can afford), so Auto starts another
 * stream at another size when the connection calls for it, like Plex, but measured continuously from the stream's own
 * parts with the rules the big players use: an estimate that drops fast and rises slowly (two time-weighted averages,
 * the lower one, like hls.js), a safety margin, down at once on a stall and up only slowly. The player appends the
 * next stream where the buffer ends, so a switch has no pause (see player.tsx, splice). A level at which the device
 * drops too many frames is barred for the film (`DroppedFrames`), whatever the connection allows.
 *
 * Where a film starts: the original, unless the speed says it won't fit (`startLevel`). The speed is this device's
 * last measured one **on this network** (`readRemembered`: a phone measured on home Wi-Fi says nothing about it on
 * 4G), or, when that's missing, old or says "lower" (`needsSpeedTest`), a short speed test before the film starts
 * (speed-test.ts).
 */

/** A rung: what Auto plays by itself ("auto") or a converted size, with the bitrate it needs (bits per second). */
export type Level = { quality: Quality; bitrate: number }

/** Each size's bitrate cap on the server (TranscodePlan.MaxrateKbps for the Quality menu). */
const SIZE_BITRATES: Record<Exclude<Quality, "auto">, number> = {
  "1440": 16_000_000,
  "1080": 10_000_000,
  "720": 5_000_000,
  "480": 2_000_000,
}

/** Peaks above a file's average bitrate (a Blu-ray rip can double it for a scene). */
const PEAK_FACTOR = 1.3

/** Only a level whose bitrate is within this share of the measured speed is chosen (hls.js uses 0.7–0.95). */
export const SAFETY = 0.7

/** Below this much buffered ahead, a connection that delivers less than RATIO_LOW × real time is too slow. */
export const LOW_BUFFER_SECONDS = 8
export const RATIO_LOW = 1.1

/** Up only to a level within this share of the measured speed (more margin than down: a wrong step up stalls). */
export const UP_SAFETY = 0.6
/** Up only while at least this much is buffered ahead (the connection keeps the buffer full). */
export const FULL_AHEAD = 15

/**
 * The ladder for a file, best first: what Auto plays by itself, then the converted sizes smaller than the film
 * (sizes that aren't smaller mean nothing) and no larger than `screen` (Auto's box: a 1440p picture on a 1080p screen
 * costs more than 1080p and shows nothing more). `autoBitrate` is what Auto's own stream needs: measured when known.
 */
export function ladder(
  info: PlaybackInfo,
  autoBitrate?: number,
  screen?: readonly [number, number]
): Level[] {
  const original = (info.video?.bitrate ?? 0) * PEAK_FACTOR
  const levels: Level[] = [
    { quality: "auto", bitrate: autoBitrate ?? (original || Infinity) },
  ]
  // Every smaller size is a transcode: without ffmpeg on the server there's nothing to switch to.
  if (!info.canTranscode) return levels
  for (const q of qualityChoices(info)) {
    const [w, h] = QUALITY_BOXES[q]
    if (screen && (w > screen[0] || h > screen[1])) continue
    const bitrate = SIZE_BITRATES[q]
    // A size that needs as much as Auto's own stream saves nothing.
    if (bitrate < levels[0].bitrate) levels.push({ quality: q, bitrate })
  }
  return levels
}

/**
 * The level to drop to from `current`: the best one within SAFETY × `bandwidth`, and always at least one step down
 * (a stall says the current one doesn't fit, whatever the estimate says). Null when there's nothing lower.
 */
export function lowerLevel(
  levels: Level[],
  current: Quality,
  bandwidth: number | null
): Level | null {
  const at = Math.max(
    0,
    levels.findIndex((l) => l.quality === current)
  )
  const lower = levels.slice(at + 1)
  if (lower.length === 0) return null
  if (bandwidth === null) return lower[0]
  return (
    lower.find((l) => l.bitrate <= SAFETY * bandwidth) ??
    lower[lower.length - 1]
  )
}

/**
 * The level to climb to from `current`: the best one above it within UP_SAFETY × `bandwidth`, below `barred` (a level
 * this device dropped frames at: it and everything above it are out for the film). Null when none fits.
 */
export function higherLevel(
  levels: Level[],
  current: Quality,
  bandwidth: number | null,
  barred: Quality | null = null
): Level | null {
  if (bandwidth === null) return null
  const at = levels.findIndex((l) => l.quality === current)
  if (at <= 0) return null
  const from = barred ? levels.findIndex((l) => l.quality === barred) + 1 : 0
  return (
    levels.slice(from, at).find((l) => l.bitrate <= UP_SAFETY * bandwidth) ??
    null
  )
}

/**
 * Where a film starts on Auto, from the speed this device measured last time: the best level within SAFETY × it, or
 * null for the original (it fits, or no speed is known). Like YouTube's first segment from the last session's
 * estimate; the measurement takes over from there (it climbs once the buffer stays full).
 */
export function startLevel(
  levels: Level[],
  remembered: number | null
): Level | null {
  if (remembered === null || levels.length < 2) return null
  const fits =
    levels.find((l) => l.bitrate <= SAFETY * remembered) ??
    levels[levels.length - 1]
  return fits === levels[0] ? null : fits
}

/**
 * Whether to test the connection before a film starts on Auto (speed-test.ts): only when there's a size to choose,
 * and this network's remembered speed is missing (or too old) or says the original won't fit. A remembered speed only
 * ever skips the test by saying the original fits; a "lower" is checked first, so one bad evening doesn't make the
 * next film start blurry.
 */
export function needsSpeedTest(levels: Level[], remembered: number | null) {
  if (levels.length < 2) return false
  return remembered === null || startLevel(levels, remembered) !== null
}

/** A remembered speed this old says nothing about where the device is now. */
export const REMEMBER_FOR = 7 * 24 * 3600_000
/** Measurements before a speed is worth remembering. */
export const REMEMBER_AFTER = 5
/** Networks remembered per device (home, work, a friend's; a phone on 4G mostly gets a new one each time). */
export const REMEMBER_NETWORKS = 5

type Remembered = Record<string, { bps: number; at: number }>

/** The stored speeds, `{ [network]: { bps, at } }`; junk and anything that isn't one of those is left out. */
function rememberedSpeeds(text: string | null): Remembered {
  if (!text) return {}
  try {
    const parsed = JSON.parse(text) as unknown
    if (!parsed || typeof parsed !== "object" || Array.isArray(parsed))
      return {}
    const speeds: Remembered = {}
    for (const [network, value] of Object.entries(parsed)) {
      const { bps, at } = (value ?? {}) as { bps?: unknown; at?: unknown }
      if (typeof bps === "number" && typeof at === "number" && bps > 0)
        speeds[network] = { bps, at }
    }
    return speeds
  } catch {
    return {}
  }
}

/**
 * The speed this device last measured on `network` (`PlaybackInfo.network`: the address prefix the server sees), or
 * null when there's none for that network or it's over REMEMBER_FOR old.
 */
export function readRemembered(
  text: string | null,
  network: string,
  now: number
) {
  const speed = rememberedSpeeds(text)[network]
  if (!speed || now - speed.at > REMEMBER_FOR || speed.at > now) return null
  return speed.bps
}

/** `text` with `bps` as the speed on `network`, keeping the REMEMBER_NETWORKS most recent networks. */
export function rememberedText(
  text: string | null,
  network: string,
  bps: number,
  now: number
) {
  const speeds = rememberedSpeeds(text)
  speeds[network] = { bps: Math.round(bps), at: now }
  const recent = Object.entries(speeds)
    .sort(([, a], [, b]) => b.at - a.at)
    .slice(0, REMEMBER_NETWORKS)
  return JSON.stringify(Object.fromEntries(recent))
}

/**
 * How many times faster Auto's waits run (a new stream settling, a full buffer before climbing, the hold after a drop):
 * 1, unless the walkthrough sets `stroopwafelcast.e2e.autoTimeScale`, since its throttled film mostly waits on them. The
 * dropped-frames window isn't scaled: shorter, it holds too few frames to judge.
 */
export function autoTimeScale() {
  try {
    const scale = Number(
      localStorage.getItem("stroopwafelcast.e2e.autoTimeScale")
    )
    return scale > 1 && scale <= 10 ? scale : 1
  } catch {
    return 1
  }
}

/**
 * How long after a drop Auto waits before it may climb again: 30 s after the first drop in a film, doubling with each
 * drop after it (a connection that keeps dropping isn't worth chasing), at most 10 minutes.
 */
export function upHold(drops: number) {
  return Math.min(30_000 * 2 ** Math.max(0, drops - 1), 600_000)
}

/**
 * Whether the connection can't keep up: a stall while playing, or little buffered and the film arriving at not much
 * more than real time (it will stall soon).
 */
export function tooSlow({
  stalled,
  ahead,
  bandwidth,
  bitrate,
}: {
  stalled: boolean
  /** Seconds buffered ahead of the playhead. */
  ahead: number
  bandwidth: number | null
  /** What the current stream needs (bits per second of film). */
  bitrate: number | null
}) {
  if (stalled) return true
  if (bandwidth === null || !bitrate) return false
  return ahead < LOW_BUFFER_SECONDS && bandwidth < RATIO_LOW * bitrate
}

/** Over this share of frames dropped in DROP_WINDOW seconds, the level is too much for this device (dash.js: 15 %). */
export const DROPPED_SHARE = 0.15
export const DROP_WINDOW = 10
/** Fewer frames than this in the window say nothing (10 s at 24 fps is 240). */
const MIN_FRAMES = 100

/**
 * Frames the device dropped over the last DROP_WINDOW seconds of steady playback, from `getVideoPlaybackQuality()`:
 * a decoder or screen that can't keep up (4K HEVC on a small laptop). Readings stop counting at anything that isn't
 * steady playback (a pause, a hidden tab, a seek, a stall, a new stream): the caller resets then.
 */
export class DroppedFrames {
  private marks: { at: number; total: number; dropped: number }[] = []

  /** A reading at `at` (ms); whether the last DROP_WINDOW seconds dropped over DROPPED_SHARE of their frames. */
  add(at: number, total: number, dropped: number) {
    const last = this.marks[this.marks.length - 1]
    // The element's counters start over with a new source.
    if (last && (total < last.total || dropped < last.dropped)) this.marks = []
    this.marks.push({ at, total, dropped })
    const since = at - DROP_WINDOW * 1000
    while (this.marks.length > 1 && this.marks[1].at <= since)
      this.marks.shift()
    const base = this.marks[0]
    if (base.at > since) return false
    const frames = total - base.total
    if (frames < MIN_FRAMES) return false
    return (dropped - base.dropped) / frames > DROPPED_SHARE
  }

  reset() {
    this.marks = []
  }
}

/** Seconds of downloading, or bytes, per measurement (see Bandwidth.sample). */
const MIN_SAMPLE = 0.2
const MIN_SAMPLE_BYTES = 512 * 1024
/**
 * Each measurement weighs at least this much in the averages (hls.js: `minDelayMs`, 50 ms). Weighed by download time
 * alone, a part that comes from the server's memory over a fast link (1 MB in a few ms) weighs next to nothing, and a
 * minute at 3 Mbps held the slow average down for minutes after the connection was fast again (Auto didn't climb).
 * Only the weight: the speed is the measured one (a floor on the time would cap a 512 kB measurement at 84 Mbps).
 */
const MIN_WEIGHT = 0.05
/** This many measurements in a row at a speed show that it isn't a burst: two to a part, so about three parts. */
const STEADY = 6

/**
 * Download speed in bits per second: two exponentially weighted averages over download time (hls.js: 3 s and 9 s
 * half-lives), the lower of the two, so a drop shows at once and a burst doesn't take it over.
 */
export class Bandwidth {
  private fast = new Ewma(3)
  private slow = new Ewma(9)
  private bytes = 0
  private seconds = 0
  private count = 0
  private last: number[] = []

  /**
   * `bytes` arrived in `seconds` of downloading (from the first byte, so ffmpeg's start isn't counted). Chunks are
   * collected until they cover MIN_SAMPLE or MIN_SAMPLE_BYTES: a throttled connection hands over small chunks
   * milliseconds apart, so one chunk's timing says little; a fast one fills the bytes in a few milliseconds (waiting
   * for 0.2 s of it would take minutes of film, its parts only come as the buffer drains).
   */
  sample(bytes: number, seconds: number) {
    if (seconds < 0 || bytes <= 0) return
    this.bytes += bytes
    this.seconds += seconds
    if (this.seconds < MIN_SAMPLE && this.bytes < MIN_SAMPLE_BYTES) return
    if (this.seconds <= 0) return
    const bps = (this.bytes * 8) / this.seconds
    const weight = Math.max(this.seconds, MIN_WEIGHT)
    this.fast.add(weight, bps)
    this.slow.add(weight, bps)
    this.last = [...this.last.slice(1 - STEADY), bps]
    this.bytes = this.seconds = 0
    this.count++
  }

  /** How many measurements the estimate is made of. */
  get measurements() {
    return this.count
  }

  get estimate(): number | null {
    const f = this.fast.value
    const s = this.slow.value
    return f === null || s === null ? null : Math.min(f, s)
  }

  /**
   * What the connection can be trusted with before a climb: the estimate, or the slowest of the last measurements when
   * they're all faster. After a slow minute the averages take over a minute more to follow a connection that's fast
   * again at an ordinary speed (40 to 100 Mbps), because a full buffer asks for only two measurements each 4 s.
   */
  get steady(): number | null {
    const estimate = this.estimate
    return estimate === null || this.last.length < STEADY
      ? estimate
      : Math.max(estimate, Math.min(...this.last))
  }
}

class Ewma {
  private estimate = 0
  private total = 0
  private readonly alpha: number

  constructor(halfLife: number) {
    this.alpha = Math.exp(Math.log(0.5) / halfLife)
  }

  add(weight: number, value: number) {
    const adjusted = Math.pow(this.alpha, weight)
    this.estimate = value * (1 - adjusted) + adjusted * this.estimate
    this.total += weight
  }

  /** Corrected for the zero it started from (as hls.js does). */
  get value(): number | null {
    if (this.total === 0) return null
    return this.estimate / (1 - Math.pow(this.alpha, this.total))
  }
}

/** Seconds buffered ahead of the playhead (0 when it's outside what's buffered). */
export function bufferedAhead(video: HTMLVideoElement) {
  const t = video.currentTime
  const ranges = video.buffered
  for (let i = 0; i < ranges.length; i++)
    if (ranges.start(i) <= t + 0.1 && t <= ranges.end(i))
      return ranges.end(i) - t
  return 0
}

/** "3 Mbps", "750 kbps": for the status line. */
export function speedText(bps: number) {
  if (bps >= 10_000_000) return `${Math.round(bps / 1_000_000)} Mbps`
  if (bps >= 1_000_000) return `${(bps / 1_000_000).toFixed(1)} Mbps`
  return `${Math.round(bps / 1000)} kbps`
}
