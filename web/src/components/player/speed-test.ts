/**
 * The speed test before a film starts on Auto (M10 phase 4, see docs/plan.md).
 *
 * Why: Auto measures the connection from the stream's own parts while a film plays, and remembers that speed per
 * network for the next film (auto-quality.ts). A device on a network it has no recent speed for (its first film, a
 * phone on 4G instead of home Wi-Fi) would start at the original and, on a slow connection, stall once before Auto
 * drops; and direct play has no parts to time at all. So before such a film starts, the player downloads a few random
 * bytes from the server and times them, like Jellyfin does before every playback (`/Playback/BitrateTest`).
 *
 * When: only when there's a size to choose and this network's remembered speed is missing, over a week old or says
 * the original won't fit (`needsSpeedTest` in auto-quality.ts; the player calls this from `Player`, before the
 * film's stream starts, so the test has the connection to itself).
 *
 * How: `GET /api/playback/speedtest?bytes=N` (random bytes from the server's memory: no disk, no ffmpeg, nothing a
 * proxy can compress), timed like the feeder times parts: the bytes after the first chunk over the time since the
 * first chunk, so the request's round trip doesn't count. It starts with FIRST_BYTES and stops as soon as it knows
 * enough (`testDone`):
 * - **enough:** the speed covers `need` (what the film's best level needs, with Auto's margin): how much faster the
 *   connection is doesn't matter, so a fast connection is done after one or two small downloads;
 * - **long enough:** a download that took LONG_ENOUGH is past TCP's slow start, so its speed can be trusted;
 * - **largest:** a MAX_BYTES download finished (a gigabit link takes ~0.13 s for it);
 * - **out of time:** BUDGET is spent (a slow connection): the current download's speed so far if it ran PARTIAL_ENOUGH,
 *   else the last finished one's, else nothing.
 * Otherwise the next download is sized to take about AIM at the measured speed (`nextSize`).
 *
 * The result is a snapshot for the start only: once the film plays, Auto judges from its parts as before.
 */

/** The first download (fills one measurement on a slow connection, ~1.4 s at 3 Mbps). */
export const FIRST_BYTES = 512 * 1024
/** The largest download (PlaybackEndpoints.SpeedTestMaxBytes on the server). */
export const MAX_BYTES = 16 * 1024 * 1024
/** A download that took this long (seconds) is past TCP's slow start: its speed is the connection's. */
export const LONG_ENOUGH = 0.3
/** What the next download aims to take (seconds) at the speed measured so far. */
export const AIM = 0.4
/** The next download is at least this many times the last one, and at most MAX_GROWTH times. */
const MIN_GROWTH = 2
const MAX_GROWTH = 8
/** The whole test, in milliseconds: on a slow connection it ends here with what it has. */
export const BUDGET = 2000
/** When the budget ends a download, its speed so far counts if it was timed this long (seconds). */
export const PARTIAL_ENOUGH = 0.2

/** The next download's size: about AIM seconds at `bps`, MIN_GROWTH–MAX_GROWTH times `last`, at most MAX_BYTES. */
export function nextSize(last: number, bps: number) {
  const aimed = (bps * AIM) / 8
  const grown = Math.max(last * MIN_GROWTH, Math.min(last * MAX_GROWTH, aimed))
  return Math.round(Math.min(MAX_BYTES, grown))
}

/** Whether a finished download of `bytes` that measured `bps` over `seconds` is the answer (see the header). */
export function testDone({
  bytes,
  bps,
  seconds,
  need,
}: {
  bytes: number
  bps: number
  seconds: number
  need: number
}) {
  return bps >= need || seconds >= LONG_ENOUGH || bytes >= MAX_BYTES
}

type Fetch = (url: string, init: RequestInit) => Promise<Response>

/** One download: the bytes after the first chunk, the seconds since it, and whether it got to the end. */
type Timed = { bytes: number; seconds: number; complete: boolean }

/**
 * Measures the download speed in bits per second, or null when the test couldn't (an error, a server without the
 * test, `signal` aborted, or nothing timed before the budget ran out). `need` is the speed that's enough (Infinity
 * when the film's bitrate is unknown). `fetch` and `now` are for tests.
 */
export async function measureSpeed({
  need,
  signal,
  budget = BUDGET,
  fetch: get = (url, init) => fetch(url, init),
  now = () => performance.now(),
}: {
  need: number
  signal?: AbortSignal
  budget?: number
  fetch?: Fetch
  now?: () => number
}): Promise<number | null> {
  const stop = new AbortController()
  const abort = () => stop.abort()
  if (signal?.aborted) return null
  signal?.addEventListener("abort", abort)
  // Also ends a download that gets no bytes at all (a stuck connection).
  const timer = setTimeout(abort, budget)
  const started = now()

  const download = async (size: number): Promise<Timed | null> => {
    let first = 0
    let last = 0
    let total = 0
    let timed = 0
    const sofar = (complete: boolean): Timed => ({
      bytes: timed,
      seconds: (last - first) / 1000,
      complete,
    })
    try {
      const response = await get(`/api/playback/speedtest?bytes=${size}`, {
        cache: "no-store",
        signal: stop.signal,
      })
      if (!response.ok || !response.body) return null
      const reader = response.body.getReader()
      for (;;) {
        const { done, value } = await reader.read()
        if (done) return sofar(true)
        const t = now()
        if (total === 0) first = t
        else timed += value.byteLength
        total += value.byteLength
        last = t
        if (t - started >= budget) {
          void reader.cancel().catch(() => {})
          return sofar(false)
        }
      }
    } catch {
      // Our own budget ending the download is an answer; anything else (the network, the player leaving) isn't.
      return stop.signal.aborted && !signal?.aborted ? sofar(false) : null
    }
  }

  try {
    let size = FIRST_BYTES
    let measured: number | null = null
    for (;;) {
      const d = await download(size)
      if (!d) return signal?.aborted ? null : measured
      if (!d.complete)
        return d.seconds >= PARTIAL_ENOUGH ? (d.bytes * 8) / d.seconds : measured
      // A download that came in one or two chunks (a fast link, everything already in the socket) has nothing to
      // time: it only says the next one can be bigger.
      const timedEnough = d.seconds > 0 && d.bytes >= size / 2
      if (timedEnough) {
        measured = (d.bytes * 8) / d.seconds
        if (testDone({ bytes: size, bps: measured, seconds: d.seconds, need }))
          return measured
      } else if (size >= MAX_BYTES) return measured
      size = timedEnough
        ? nextSize(size, measured!)
        : Math.min(MAX_BYTES, size * MAX_GROWTH)
    }
  } finally {
    clearTimeout(timer)
    signal?.removeEventListener("abort", abort)
  }
}
