/**
 * Plays converted streams (fragmented MP4 piped from ffmpeg) through Media Source Extensions.
 *
 * Why not `<video src>`: Chrome's media cache took the pipe as fast as ffmpeg could fill it (tens of MB/s from the
 * NAS), dropped blocks it hadn't played yet, then asked for them again with a Range request that a live pipe can't
 * answer (416, then a decode error). Here the player reads only while less than a few seconds' worth of budget is
 * buffered, and asks for the stream in parts (see PART_SECONDS), so a paused player stops asking and the pipe holds
 * ffmpeg back, in every browser.
 *
 * The element's time is the film's time: the media source has the film's full duration (so the iPhone's own player
 * shows the real length), and each stream is placed at the keyframe it starts from (`timestampOffset`). A seek
 * outside what's buffered plays a new stream into the same media source, so the element (and full screen) stays.
 */

/** Bytes kept ahead of (and behind) the playhead; Chrome's MSE budget for video is about 150 MB. */
const BUDGET_BYTES = 64 * 1024 * 1024
const MIN_AHEAD = 8
const MAX_AHEAD = 30
const POLL_MS = 400
/**
 * The stream is fetched in parts, each asked for only when there's room for it. Firefox's fetch takes a response as
 * fast as the server sends it, whatever the page reads: one long response pulled a whole 5 GB film into the tab at
 * disk speed while the player waited, then handed it over in one piece too big for MSE (stuck buffering). A part is
 * about PART_SECONDS of film at the stream's bitrate (the first, before that's known, FIRST_PART bytes), so the buffer
 * stays near its budget and each part, read in one go, says how fast the connection is.
 */
const PART_SECONDS = 4
const FIRST_PART = 1024 * 1024
const MIN_PART = 256 * 1024
const MAX_PART = 8 * 1024 * 1024
/** At most this much per appendBuffer. */
const APPEND_BYTES = 2 * 1024 * 1024

const withChunk = (url: string, bytes: number) =>
  `${url}${url.includes("?") ? "&" : "?"}chunk=${bytes}`

/**
 * How much of a part the server had read ahead when it was asked for (`X-StroopwafelCast-Ready`): only that much comes at the
 * connection's speed, the rest as fast as ffmpeg makes it (a transcode on a small GPU: a few times real time).
 */
const readyOf = (response: Response) => {
  const header = response.headers.get("X-StroopwafelCast-Ready")
  const ready = header === null ? NaN : Number(header)
  return Number.isFinite(ready) ? ready : Infinity
}

/** Tells the server a stream isn't wanted any more (also while the page unloads). */
function release(id: string) {
  void fetch(`/api/streams/${id}`, {
    method: "DELETE",
    headers: { "X-StroopwafelCast-Request": "1" },
    keepalive: true,
  }).catch(() => {})
}

type MediaSourceClass = typeof MediaSource

/** MediaSource, or ManagedMediaSource (Safari on iPhone), or nothing. */
function mediaSourceClass(): MediaSourceClass | undefined {
  return (
    window.MediaSource ??
    (window as unknown as { ManagedMediaSource?: MediaSourceClass })
      .ManagedMediaSource
  )
}

/** Which MSE this browser has: "MSE", "ManagedMediaSource" (Safari on iPhone), or null. */
export function feedKind() {
  if (window.MediaSource) return "MSE"
  return mediaSourceClass() ? "ManagedMediaSource" : null
}

/** Whether this browser can be fed this stream ("video/mp4; codecs=…") through MSE. */
export function canFeed(mime: string) {
  const MS = mediaSourceClass()
  return !!MS && MS.isTypeSupported(mime)
}

/** Whether there's data at `t` (and a little after it) in the element's buffer. */
export function isBuffered(video: HTMLVideoElement, t: number) {
  const ranges = video.buffered
  for (let i = 0; i < ranges.length; i++)
    if (ranges.start(i) <= t + 0.1 && t < ranges.end(i) - 0.5) return true
  return false
}

const sleep = (ms: number, signal: AbortSignal) =>
  new Promise<void>((resolve) => {
    const timer = setTimeout(resolve, ms)
    signal.addEventListener(
      "abort",
      () => {
        clearTimeout(timer)
        resolve()
      },
      { once: true }
    )
  })

/** Waits for the SourceBuffer to finish an append or remove; rejects on an append error. */
const settled = (buffer: SourceBuffer) =>
  new Promise<void>((resolve, reject) => {
    if (!buffer.updating) return resolve()
    const done = () => {
      buffer.removeEventListener("updateend", done)
      buffer.removeEventListener("error", failed)
      resolve()
    }
    const failed = () => {
      buffer.removeEventListener("updateend", done)
      buffer.removeEventListener("error", failed)
      reject(new Error("The browser couldn't take the stream's data."))
    }
    buffer.addEventListener("updateend", done)
    buffer.addEventListener("error", failed)
  })

/** The buffered range around the playhead: [start, end], or null when the playhead isn't in one. */
function around(video: HTMLVideoElement, buffer: SourceBuffer) {
  const t = video.currentTime
  const ranges = buffer.buffered
  for (let i = 0; i < ranges.length; i++)
    if (ranges.start(i) <= t + 0.5 && t <= ranges.end(i))
      return [ranges.start(i), ranges.end(i)] as const
  return null
}

/** A stream request the server refused: its status and the problem's title ("Too many videos are being converted…"). */
export class StreamError extends Error {
  readonly status: number
  constructor(status: number, message: string) {
    super(message)
    this.status = status
  }
}

async function streamError(response: Response) {
  let title: string | undefined
  try {
    title = ((await response.json()) as { title?: string }).title
  } catch {
    // not a problem response
  }
  return new StreamError(
    response.status,
    title ?? `The stream failed (${response.status}).`
  )
}

export type Feed = {
  /** What the media source was made for; another codec needs another feed. */
  readonly mime: string
  /** Whether a stream of another codec can follow in the same media source (`SourceBuffer.changeType`). */
  readonly canChangeType: boolean
  /**
   * Plays the stream at `url` (of type `mime`), whose media starts at film time `start`, in place of the current one;
   * with `seekTo`, the playhead moves there once the old stream's data is gone (see run). With `splice`, the old data
   * stays and the new stream is appended where it ends (`start` at or before the buffer's end): no seek, no pause.
   */
  play: (
    url: string,
    start: number,
    options?: { seekTo?: number; splice?: boolean; mime?: string }
  ) => void
  /** Ends the current stream here and on the server, ahead of the one that replaces it. What's buffered stays. */
  drop: () => void
  /** Ends the request (the server then ends its ffmpeg). The element keeps its source; the caller resets it. */
  stop: () => void
  /** What the current stream needs: bits per second of film, once a second of it is in; else null. */
  readonly bitrate: number | null
}

/**
 * Attaches a media source to the element for streams of this `mime`. `onResponse` gets each stream's response headers
 * (what a transcode produces), `onData` runs when a stream's first data is in, `onError` when a stream can't be fetched
 * (a {@link StreamError}) or appended (not after it was replaced or stopped). A stream that ends calls `endOfStream`,
 * so the element fires `ended` when playback gets there. `onSample` gets the download speed as it's measured: bytes
 * that arrived in so many seconds of downloading (from each part's first byte, so neither ffmpeg's start nor the wait
 * between parts counts; only what the server had ready, so neither does ffmpeg's speed).
 */
export function createFeed(
  video: HTMLVideoElement,
  firstMime: string,
  {
    duration,
    onResponse,
    onData,
    onError,
    onSample,
  }: {
    /** The film's length in seconds. */
    duration: number
    onResponse?: (headers: Headers) => void
    onData: () => void
    onError: (e: unknown) => void
    onSample?: (bytes: number, seconds: number) => void
  }
): Feed {
  const MS = mediaSourceClass()!
  const media = new MS()
  let stopped = false
  const objectUrl = URL.createObjectURL(media)
  if (!window.MediaSource) video.disableRemotePlayback = true // ManagedMediaSource requires it (or an AirPlay source)
  video.src = objectUrl
  const opened = new Promise<void>((resolve) =>
    media.addEventListener("sourceopen", () => resolve(), { once: true })
  )

  let mime = firstMime
  let buffer: SourceBuffer | null = null
  let request: AbortController | null = null
  /** Streams being read, so stop() can release them on the server. */
  const streams = new Set<string>()
  let bitrate: number | null = null
  let queue = Promise.resolve()

  const setDuration = () => {
    try {
      if (
        media.readyState === "open" &&
        Number.isFinite(duration) &&
        duration > 0 &&
        !(media.duration >= duration)
      )
        media.duration = duration
    } catch {
      // Only cosmetic (the length the system player shows); never worth failing playback over.
    }
  }

  const run = async (
    url: string,
    start: number,
    {
      seekTo,
      splice,
      mime: nextMime,
    }: { seekTo?: number; splice?: boolean; mime?: string },
    signal: AbortSignal
  ) => {
    await opened
    URL.revokeObjectURL(objectUrl)
    if (signal.aborted) return
    if (!buffer) {
      setDuration()
      mime = nextMime ?? mime
      buffer = media.addSourceBuffer(mime)
    } else {
      // Another stream into the same source: reset the parser, and drop the old one's data unless the new one follows
      // it (splice). Another codec is announced with changeType (it needs the data's end, not removal).
      await settled(buffer)
      if (media.readyState === "open") buffer.abort()
      if (!splice && buffer.buffered.length) {
        buffer.remove(0, Infinity)
        await settled(buffer)
      }
      if (nextMime && nextMime !== mime) {
        buffer.changeType(nextMime)
        mime = nextMime
      }
      setDuration() // endOfStream (an early end) shrank it to what was buffered
    }
    if (signal.aborted) return
    // Only now, with the old data gone: a seek into data that's still there completes on the old frames, and Chrome
    // then keeps showing a stale frame while the sound of the new stream plays on.
    if (seekTo !== undefined) video.currentTime = seekTo
    const sb = buffer
    sb.timestampOffset = start
    bitrate = null

    /** Seconds of budget at this stream's bitrate (bytes so far over seconds so far). */
    let bytes = 0
    const budgetSeconds = () => {
      // In real seconds: at 2× the buffer holds twice the film (still within the bytes).
      const rate = Math.max(0.5, video.playbackRate || 1)
      const ranges = sb.buffered
      const seconds = ranges.length ? ranges.end(ranges.length - 1) - start : 0
      if (seconds < 1) return MIN_AHEAD * rate
      return Math.min(
        MAX_AHEAD * rate,
        Math.max(MIN_AHEAD * rate, BUDGET_BYTES / (bytes / seconds))
      )
    }
    /** Drops what's more than `keep` seconds behind the playhead, so memory stays bounded on long films. */
    const trim = async (keep: number) => {
      const range = around(video, sb)
      const cut = video.currentTime - keep
      if (!range || cut - range[0] < 5) return
      sb.remove(range[0], cut)
      await settled(sb)
    }
    /** In slices: one append larger than the room MSE has left would be refused forever. */
    const append = async (chunk: Uint8Array) => {
      for (let at = 0; at < chunk.byteLength; at += APPEND_BYTES) {
        const slice = chunk.subarray(at, at + APPEND_BYTES)
        for (;;) {
          await settled(sb)
          if (signal.aborted) return
          try {
            sb.appendBuffer(slice as Uint8Array<ArrayBuffer>)
            await settled(sb)
            break
          } catch (e) {
            if ((e as DOMException).name !== "QuotaExceededError") throw e
            // Full: let go of everything behind the playhead and wait for playback to make room.
            await trim(1)
            await sleep(POLL_MS, signal)
          }
        }
      }
    }

    /** Enough buffered: wait. A paused player stays here, and so does the server's ffmpeg (no part is asked for). */
    const roomAhead = async () => {
      for (;;) {
        const range = around(video, sb)
        const goal = budgetSeconds()
        if (!range || range[1] - video.currentTime < goal) return
        await trim(goal)
        await sleep(POLL_MS, signal)
        if (signal.aborted) return
      }
    }

    /**
     * A restarted stream's audio and video don't begin at exactly the same time (the video at the keyframe, converted
     * audio a little later), so what's buffered can start just after the seek target. Chrome waits forever in such a
     * gap; move the playhead to where the data starts.
     */
    const jumpGap = () => {
      const t = video.currentTime
      const ranges = sb.buffered
      for (let i = 0; i < ranges.length; i++) {
        if (ranges.start(i) <= t && t < ranges.end(i)) return
        if (ranges.start(i) > t && ranges.start(i) - t < 1) {
          video.currentTime = ranges.start(i) + 0.01
          return
        }
      }
    }

    // The stream comes in parts: the server sends one, then holds ffmpeg until the next is asked for.
    let asked = FIRST_PART
    let response = await fetch(withChunk(url, asked), { signal })
    if (!response.ok || !response.body) throw await streamError(response)
    onResponse?.(response.headers)
    const id = response.headers.get("X-StroopwafelCast-Stream")
    if (id) streams.add(id)
    try {
      for (;;) {
        // A part is read in one go (a few seconds past the budget at most), so the timing of what the server had ready
        // is the connection's.
        const reader = response.body!.getReader()
        const ready = readyOf(response)
        let part = 0
        let arrived = 0
        for (;;) {
          const { done, value } = await reader.read()
          if (signal.aborted) return
          if (done) break
          const now = performance.now()
          if (part > 0 && part + value.byteLength <= ready)
            onSample?.(value.byteLength, (now - arrived) / 1000)
          arrived = now
          await append(value)
          if (signal.aborted) return
          jumpGap()
          if (bytes === 0) onData()
          bytes += value.byteLength
          part += value.byteLength
          const ranges = sb.buffered
          const seconds = ranges.length
            ? ranges.end(ranges.length - 1) - start
            : 0
          if (seconds >= 1) bitrate = (bytes * 8) / seconds
        }
        // A part shorter than asked for is the last one; the next is asked for when there's room for it.
        if (!id || part < asked) {
          await settled(sb)
          if (media.readyState === "open") media.endOfStream()
          return
        }
        await roomAhead()
        if (signal.aborted) return
        asked = bitrate
          ? Math.round(
              Math.min(
                MAX_PART,
                Math.max(MIN_PART, (bitrate / 8) * PART_SECONDS)
              )
            )
          : FIRST_PART
        response = await fetch(`/api/streams/${id}?chunk=${asked}`, {
          signal,
        })
        if (!response.ok || !response.body) throw await streamError(response)
      }
    } finally {
      // Replaced or stopped: the server can end its ffmpeg now rather than after its timeout.
      if (id && streams.delete(id) && (signal.aborted || stopped)) release(id)
    }
  }

  /**
   * The page goes away (a reload, a closed tab), and no cleanup runs: the server would count the stream as playing for
   * a while. A page that comes back from the browser's cache starts a new stream when its next part is refused.
   */
  const leave = () => streams.forEach(release)
  window.addEventListener("pagehide", leave)

  return {
    get mime() {
      return mime
    },
    get canChangeType() {
      return !buffer || typeof buffer.changeType === "function"
    },
    play(url, start, options = {}) {
      if (stopped) return
      request?.abort()
      const mine = new AbortController()
      request = mine
      const signal = mine.signal
      // One stream at a time: the next waits until the replaced one has let go of the buffer.
      queue = queue.then(() =>
        run(url, start, options, signal).catch((e) => {
          if (!signal.aborted) onError(e)
        })
      )
    },
    drop() {
      request?.abort()
    },
    get bitrate() {
      return bitrate
    },
    stop() {
      stopped = true
      window.removeEventListener("pagehide", leave)
      request?.abort()
      streams.forEach(release) // now: the page may be going away
      streams.clear()
      URL.revokeObjectURL(objectUrl)
    },
  }
}
