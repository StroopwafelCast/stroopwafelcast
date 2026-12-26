import type Hls from "hls.js"
import type { ErrorData } from "hls.js"
import workerUrl from "hls.js/dist/hls.worker.js?url"
import { addCues, type Cue } from "@/components/player/subtitles"

/**
 * Plays an HLS URL (StroopwafelCast's proxy) on a given <video>: hls.js (Chrome, Firefox, Edge, Android), or the browser's
 * own HLS on Apple WebKit (iPhone, iPad, Safari), which brings AirPlay, the system full screen and background audio.
 * The element stays the same across loads, so a phone keeps its permission to play and its full screen.
 */

export type EngineKind = "hls.js" | "native"

/** network: couldn't load something; parse: not HLS; media: can't decode it here. */
export type FatalKind = "network" | "parse" | "media"

export type Fatal = {
  kind: FatalKind
  /** The URL that failed, when known. */
  url?: string
  /** HTTP status; 0 when the browser couldn't reach StroopwafelCast. */
  status?: number
  details: string
}

export type TextTrackOption = { key: string; label: string }
export type AudioOption = { id: number; label: string }

export type EngineEvents = {
  onFatal: (fatal: Fatal) => void
  /** A failure the engine retries by itself (a key or segment that won't load): the latest one explains a stall. */
  onWarning: (warning: Fatal) => void
  /** Live, or VOD with its length (a looping slate, or a recording). */
  onTimeline: (timeline: { vod: boolean; duration: number }) => void
  onTracks: (audio: AudioOption[], text: TextTrackOption[]) => void
  /** All cues of a text track so far, sorted, in element time. */
  onCues: (key: string, cues: Cue[]) => void
}

export type LoadOptions = {
  /**
   * How many segments behind the newest one playing starts (hls.js; default 3, its own). Fewer is closer to live
   * but has less cushion for a late segment. Apple's own HLS keeps its 3 whatever this says.
   */
  liveSyncSegments?: number
}

export type Engine = {
  readonly kind: EngineKind
  load: (url: string, options?: LoadOptions) => void
  setAudio: (id: number) => void
  /** null turns text off. */
  setText: (key: string | null) => void
  /** Where "live" is, in element time; null for VOD or before it's known. */
  liveEdge: () => number | null
  /**
   * The live window that can be played (element time): from the oldest segment in the playlist to its end. Null for
   * VOD or before it's known. hls.js's `seekable` runs from 0, so its playlist says where the window starts.
   */
  window: () => { start: number; end: number } | null
  /** The wall-clock time (ms) of what's on screen, from the playlist's dates; null when it has none. */
  playingDate: () => number | null
  destroy: () => void
}

/** Apple WebKit with HLS of its own: the iPhone (every iOS browser), iPad and Safari. */
export function prefersNativeHls() {
  const v = document.createElement("video")
  return (
    navigator.vendor?.startsWith("Apple") === true &&
    v.canPlayType("application/vnd.apple.mpegurl") !== ""
  )
}

export async function createEngine(
  video: HTMLMediaElement,
  events: EngineEvents
): Promise<Engine> {
  if (prefersNativeHls()) return nativeEngine(video, events)
  const { default: HlsClass } = await import("hls.js")
  if (!HlsClass.isSupported()) {
    if (video.canPlayType("application/vnd.apple.mpegurl"))
      return nativeEngine(video, events)
    throw new Error("This browser can't play live streams (no MediaSource).")
  }
  return hlsEngine(HlsClass, video, events)
}

/** Keeps the last minute or so of cues per track, sorted by start. */
const KEEP_CUES_SECONDS = 90

function hlsEngine(
  HlsClass: typeof Hls,
  video: HTMLMediaElement,
  events: EngineEvents
): Engine {
  let hls: Hls | null = null
  let mediaRecovered = false
  let text: string | null = null
  const cues = new Map<string, Cue[]>()
  const captions = new Map<string, string>() // key -> label

  const reportTracks = () => {
    if (!hls) return
    const audio = hls.audioTracks.map((t, i) => ({
      id: i,
      label: t.name || t.lang || `Track ${i + 1}`,
    }))
    const subtitles = hls.subtitleTracks.map((t) => ({
      key: `s${t.id}`,
      label: t.name || t.lang || `Subtitles ${t.id + 1}`,
    }))
    const cc = [...captions].map(([key, label]) => ({ key, label }))
    events.onTracks(audio, [...subtitles, ...cc])
  }

  const applyText = () => {
    if (!hls) return
    const subtitle = text?.startsWith("s") ? Number(text.slice(1)) : -1
    hls.subtitleTrack = subtitle
    hls.subtitleDisplay = subtitle >= 0
  }

  const receiveCues = (key: string, parsed: VTTCue[]) => {
    const list = addCues(
      cues.get(key) ?? [],
      parsed.map((c) => ({ start: c.startTime, end: c.endTime, text: c.text }))
    )
    const keepFrom = video.currentTime - KEEP_CUES_SECONDS
    const trimmed = list.filter((c) => c.end >= keepFrom)
    cues.set(key, trimmed)
    if (key === text) events.onCues(key, trimmed)
  }

  const onError = (_: unknown, data: ErrorData) => {
    if (!hls) return
    if (!data.fatal) {
      events.onWarning({
        kind: "network",
        url: data.response?.url ?? data.url ?? data.frag?.url,
        status: data.response?.code,
        details: data.details,
      })
      return
    }
    const H = HlsClass
    if (data.type === H.ErrorTypes.NETWORK_ERROR) {
      if (
        data.details === H.ErrorDetails.MANIFEST_PARSING_ERROR ||
        data.details === H.ErrorDetails.LEVEL_EMPTY_ERROR ||
        data.details === H.ErrorDetails.LEVEL_PARSING_ERROR
      ) {
        events.onFatal({
          kind: "parse",
          details: `${data.details}${data.reason ? `: ${data.reason}` : ""}`,
        })
        return
      }
      events.onFatal({
        kind: "network",
        url: data.response?.url ?? data.url ?? data.frag?.url,
        status: data.response?.code,
        details: data.details,
      })
      return
    }
    if (data.type === H.ErrorTypes.MEDIA_ERROR && !mediaRecovered) {
      mediaRecovered = true // once: a decode hiccup, not a stream this browser can't play
      hls.recoverMediaError()
      return
    }
    events.onFatal({
      kind: "media",
      details: `${data.details}${data.error?.message ? `: ${data.error.message}` : ""}`,
    })
  }

  return {
    kind: "hls.js",
    load(url, options) {
      hls?.destroy()
      mediaRecovered = false
      text = null
      cues.clear()
      captions.clear()
      const instance = new HlsClass({
        workerPath: workerUrl,
        enableWorker: true,
        liveSyncDurationCount: options?.liveSyncSegments ?? 3,
        lowLatencyMode: false, // no blocking playlist reloads (they'd go through the proxy too)
        enableInterstitialPlayback: false,
        renderTextTracksNatively: false, // cues come to us; the player draws them
        backBufferLength: 60,
        maxBufferLength: 30,
      })
      hls = instance
      const E = HlsClass.Events
      instance.on(E.ERROR, onError)
      instance.on(E.MANIFEST_PARSED, reportTracks)
      instance.on(E.AUDIO_TRACKS_UPDATED, reportTracks)
      instance.on(E.SUBTITLE_TRACKS_UPDATED, () => {
        reportTracks()
        // hls.js sets its own choice (off) right after this event, over the one just made from it.
        queueMicrotask(() => {
          if (hls === instance) applyText()
        })
      })
      instance.on(E.NON_NATIVE_TEXT_TRACKS_FOUND, (_, data) => {
        for (const t of data.tracks)
          if (t.kind === "captions" && t._id) captions.set(`c${t._id}`, t.label)
        reportTracks()
      })
      instance.on(E.CUES_PARSED, (_, data) => {
        const key =
          data.type === "captions"
            ? `c${data.track}`
            : `s${data.subtitleTrack?.id ?? 0}`
        receiveCues(key, data.cues as VTTCue[])
      })
      instance.on(E.LEVEL_LOADED, (_, data) =>
        events.onTimeline({
          vod: !data.details.live,
          duration: data.details.totalduration,
        })
      )
      instance.attachMedia(video)
      instance.loadSource(url)
      instance.subtitleTrack = -1
    },
    setAudio(id) {
      if (hls) hls.audioTrack = id
    },
    setText(key) {
      text = key
      applyText()
      events.onCues(key ?? "", key ? (cues.get(key) ?? []) : [])
    },
    liveEdge: () => hls?.liveSyncPosition ?? null,
    window() {
      const details = hls?.latestLevelDetails
      if (!details?.live || details.fragments.length === 0) return null
      return { start: details.fragmentStart, end: details.edge }
    },
    playingDate: () => hls?.playingDate?.getTime() ?? null,
    destroy() {
      hls?.destroy()
      hls = null
    },
  }
}

function nativeEngine(video: HTMLMediaElement, events: EngineEvents): Engine {
  type AudioTrackList = ArrayLike<{
    label: string
    language: string
    enabled: boolean
  }> &
    EventTarget
  const audioTracks = () =>
    (video as unknown as { audioTracks?: AudioTrackList }).audioTracks

  const reportTracks = () => {
    const audio = Array.from(audioTracks() ?? []).map((t, i) => ({
      id: i,
      label: t.label || t.language || `Track ${i + 1}`,
    }))
    const text = Array.from(video.textTracks)
      .filter((t) => t.kind === "subtitles" || t.kind === "captions")
      .map((t, i) => ({
        key: `n${i}`,
        label: t.label || t.language || `Subtitles ${i + 1}`,
      }))
    events.onTracks(audio, text)
  }
  const onError = () => {
    const e = video.error
    if (!e || !video.src) return
    events.onFatal(
      e.code === MediaError.MEDIA_ERR_DECODE
        ? {
            kind: "media",
            details: `decode error (3)${e.message ? `: ${e.message}` : ""}`,
          }
        : {
            kind: "network",
            details: `${e.code === 2 ? "network error" : "not playable"} (${e.code})${e.message ? `: ${e.message}` : ""}`,
          }
    )
  }
  const onMetadata = () => {
    reportTracks()
    events.onTimeline({
      vod: Number.isFinite(video.duration),
      duration: Number.isFinite(video.duration) ? video.duration : 0,
    })
  }
  video.addEventListener("error", onError)
  video.addEventListener("loadedmetadata", onMetadata)
  video.textTracks.addEventListener("addtrack", reportTracks)

  return {
    kind: "native",
    load(url) {
      video.src = url
      video.load()
    },
    setAudio(id) {
      const tracks = audioTracks()
      if (!tracks) return
      Array.from(tracks).forEach((t, i) => (t.enabled = i === id))
    },
    setText(key) {
      Array.from(video.textTracks)
        .filter((t) => t.kind === "subtitles" || t.kind === "captions")
        .forEach((t, i) => (t.mode = key === `n${i}` ? "showing" : "disabled"))
    },
    liveEdge() {
      const r = video.seekable
      return r.length && !Number.isFinite(video.duration)
        ? r.end(r.length - 1)
        : null
    },
    window() {
      const r = video.seekable
      return r.length && !Number.isFinite(video.duration)
        ? { start: r.start(0), end: r.end(r.length - 1) }
        : null
    },
    playingDate() {
      // WebKit dates its timeline from the playlist's EXT-X-PROGRAM-DATE-TIME.
      const start = (
        video as unknown as { getStartDate?: () => Date }
      ).getStartDate?.()
      const ms = start?.getTime()
      return ms != null && Number.isFinite(ms)
        ? ms + video.currentTime * 1000
        : null
    },
    destroy() {
      video.removeEventListener("error", onError)
      video.removeEventListener("loadedmetadata", onMetadata)
      video.textTracks.removeEventListener("addtrack", reportTracks)
      video.removeAttribute("src")
      video.load()
    },
  }
}
