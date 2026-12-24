import { useActivityReport } from "@/components/activity/use-activity-report"
import {
  createContext,
  use,
  useCallback,
  useEffect,
  useMemo,
  useRef,
  useState,
} from "react"
import { useQuery } from "@tanstack/react-query"
import { fetchClient, unwrap, type RadioStation } from "@/api/client"
import { radioNowQuery } from "@/api/queries"
import {
  saveBuffer,
  storedBuffer,
  type RadioBuffer,
} from "@/components/radio/buffer"
import {
  createEngine,
  prefersNativeHls,
  type Engine,
  type Fatal,
} from "@/components/live/hls-engine"
import {
  claimMediaSession,
  releaseMediaSession,
} from "@/components/audio/media-session"
import { useTab } from "@/components/audio/tab"
import { saveVolume, storedVolume } from "@/components/audio/volume"
import { artworkUrl, imageUrl } from "@/lib/images"

/**
 * Radio plays in a bar at the bottom of every page, so it keeps playing while you browse. One <audio> for the whole
 * visit (it sits above the full-screen routes in the layout), played through StroopwafelCast's HLS (hls.js, or the browser's
 * own on Apple devices, which keeps playing with the screen locked and shows on the lock screen).
 */

export type RadioStatus = "idle" | "loading" | "playing" | "paused" | "error"

type RadioState = {
  station: RadioStation | null
  status: RadioStatus
  error: string | null
}

export type RadioApi = RadioState & {
  /** What the station says it plays at the moment being heard (also after rewinding). */
  nowText: string | null
  /** The station's slideshow picture (DAB+), if it sent one. */
  slideUrl: string | null
  /** The radio stick's reception while it plays the station (FM, DAB+); null for internet stations. */
  signal: { bars: number; label: string } | null
  /** Seconds behind live; null when live or unknown. */
  behind: number | null
  canSeek: boolean
  volume: number
  /** iOS doesn't let a page set the volume. */
  volumeLocked: boolean
  play: (station: RadioStation, list?: RadioStation[]) => void
  toggle: () => void
  stop: () => void
  seekBy: (seconds: number) => void
  goLive: () => void
  setVolume: (volume: number) => void
  /** Seconds until the sleep timer stops the radio; null when it isn't set. */
  sleepLeft: number | null
  /** Stops the radio after this many minutes (null: off). Kept when the station changes. */
  setSleep: (minutes: number | null) => void
  /** This device's buffer; null where it does nothing (internet stations, Apple's own player). */
  buffer: RadioBuffer | null
  /** From the next station on. */
  setBuffer: (buffer: RadioBuffer) => void
}

const RadioContext = createContext<RadioApi | null>(null)

export function useRadio() {
  const radio = use(RadioContext)
  if (!radio) throw new Error("useRadio outside RadioPlayerProvider")
  return radio
}

/** A player id (not crypto.randomUUID: that needs HTTPS, and phones use the LAN address). */
function playerId() {
  return Array.from({ length: 4 }, () =>
    Math.floor(Math.random() * 2 ** 32).toString(36)
  ).join("-")
}

/** The station this device listened to last (until it's stopped), so a reload brings the radio's bar back, paused. */
const STATION_KEY = "stroopwafelcast.radio.station"

function savedStation(): RadioStation | null {
  try {
    const raw = localStorage.getItem(STATION_KEY)
    const station = raw ? (JSON.parse(raw) as RadioStation) : null
    return station && typeof station.id === "string" ? station : null
  } catch {
    return null
  }
}

function saveStation(station: RadioStation | null) {
  try {
    if (station) localStorage.setItem(STATION_KEY, JSON.stringify(station))
    else localStorage.removeItem(STATION_KEY)
  } catch {
    // Storage unavailable: nothing is brought back after a reload.
  }
}

function leaveStation(id: string, viewer: string) {
  void fetch(`/api/radio/stations/${id}/leave?viewer=${viewer}`, {
    method: "POST",
    keepalive: true,
    headers: { "X-StroopwafelCast-Request": "1" },
  }).catch(() => {})
}

/** A tenth of a second of silence: played inside the tap, it lets iOS play this element later without one. */
let silentUrl: string | null = null
function silence() {
  if (silentUrl) return silentUrl
  const samples = 800
  const bytes = new Uint8Array(44 + samples)
  const view = new DataView(bytes.buffer)
  const text = (offset: number, s: string) =>
    [...s].forEach((c, i) => view.setUint8(offset + i, c.charCodeAt(0)))
  text(0, "RIFF")
  view.setUint32(4, 36 + samples, true)
  text(8, "WAVEfmt ")
  view.setUint32(16, 16, true)
  view.setUint16(20, 1, true)
  view.setUint16(22, 1, true)
  view.setUint32(24, 8000, true)
  view.setUint32(28, 8000, true)
  view.setUint16(32, 1, true)
  view.setUint16(34, 8, true)
  text(36, "data")
  view.setUint32(40, samples, true)
  bytes.fill(128, 44)
  silentUrl = URL.createObjectURL(new Blob([bytes], { type: "audio/wav" }))
  return silentUrl
}

/** The buffer a station starts with; null where the setting does nothing. */
function bufferFor(station: RadioStation): RadioBuffer | null {
  return station.source === "Internet" || prefersNativeHls()
    ? null
    : storedBuffer()
}

/** Live HLS keeps a few segments back from the edge; within this it counts as live. */
const LIVE_MARGIN = 8

/** The sleep timer fades the sound out over its last seconds (where the page may set the volume: not on iOS). */
const SLEEP_FADE = 10

/**
 * Tells the server when this player's sleep timer runs out: its playlists then end, so Apple's own player (which
 * keeps playing with the screen locked, where the page's timers may not run) stops by itself.
 */
function sendSleep(viewer: string, seconds: number | null) {
  void fetchClient
    .PUT("/api/radio/sleep", { body: { viewer, seconds } })
    .catch(() => {})
}

export function RadioPlayerProvider({
  children,
}: {
  children: React.ReactNode
}) {
  const audioRef = useRef<HTMLAudioElement>(null)
  const engineRef = useRef<Engine | null>(null)
  const listRef = useRef<RadioStation[]>([])
  const attemptRef = useRef(0)
  const generationRef = useRef(0)
  const [viewer] = useState(playerId)
  // The last visit's station, paused (never playing by itself: iOS needs a tap). Its play button starts it.
  const [state, setState] = useState<RadioState>(() => {
    const restored = savedStation()
    return restored
      ? { station: restored, status: "paused", error: null }
      : { station: null, status: "idle", error: null }
  })
  const stationRef = useRef<RadioStation | null>(state.station)
  /** Started in this visit (a station brought back from the last one isn't listening until it's played). */
  const [engaged, setEngaged] = useState(false)
  const [volume, setVolumeState] = useState(storedVolume)
  const [buffer, setBufferState] = useState(storedBuffer)
  /** The sleep timer's deadline (Date.now() time), or null. */
  const sleepAtRef = useRef<number | null>(null)
  const [sleepLeft, setSleepLeft] = useState<number | null>(null)
  const [clock, setClock] = useState<{
    date: number | null
    behind: number | null
    canSeek: boolean
  }>({
    date: null,
    behind: null,
    canSeek: false,
  })
  const volumeLocked = useMemo(
    () => prefersNativeHls() && navigator.maxTouchPoints > 0,
    []
  )

  const station = state.station
  const nowQuery = useQuery(
    radioNowQuery(station?.id ?? "", !!station && state.status !== "error")
  )

  useActivityReport(
    station && engaged && state.status !== "idle" && state.status !== "error"
      ? {
          player: viewer,
          kind: "Radio",
          stationId: station.id,
          paused: state.status !== "playing",
        }
      : null
  )

  const onFatalRef = useRef<(fatal: Fatal) => void>(() => {})

  const fail = useCallback((message: string) => {
    setState((s) => ({ ...s, status: "error", error: message }))
  }, [])

  /** Fetches fresh play info (the token expires) and loads it; the server says why a station can't play. */
  const start = useCallback(
    async (target: RadioStation) => {
      const audio = audioRef.current
      if (!audio) return
      const generation = ++generationRef.current
      setState({ station: target, status: "loading", error: null })
      let info
      try {
        info = await unwrap(
          fetchClient.GET("/api/radio/stations/{id}/play", {
            params: {
              path: { id: target.id },
              query: { viewer, buffer: bufferFor(target) ?? undefined },
            },
          })
        )
      } catch (e) {
        if (generation === generationRef.current)
          fail(e instanceof Error ? e.message : "The station can't play now.")
        return
      }
      if (generation !== generationRef.current) return
      try {
        engineRef.current ??= await createEngine(audio, {
          onFatal: (fatal: Fatal) => onFatalRef.current(fatal),
          onWarning: () => {},
          onTimeline: () => {},
          onTracks: () => {},
          onCues: () => {},
        })
      } catch (e) {
        fail(e instanceof Error ? e.message : "This browser can't play radio.")
        return
      }
      if (generation !== generationRef.current) return
      setState({ station: info.station, status: "loading", error: null })
      saveStation(info.station)
      // Paused first: an element that keeps "playing" across sources never says "playing" again.
      if (audio.src !== silentUrl) audio.pause()
      // Tuner stations (FM, DAB+) are made here, segment by segment: two behind the newest is enough cushion, 2 s
      // closer to live than hls.js's three (internet stations keep three for their upstream's hiccups). One isn't:
      // the sound stops whenever the next segment is seen a moment late. With the small buffer that is 2 s: its
      // segments are half a second, but the playlist can only say 1 s.
      engineRef.current.load(info.url, {
        liveSyncSegments: info.station.source === "Internet" ? undefined : 2,
      })
      audio.play().catch((e: unknown) => {
        if (generation !== generationRef.current) return
        // Blocked without a tap (a restored tab): the play button starts it.
        if (e instanceof DOMException && e.name === "NotAllowedError")
          setState((s) => ({ ...s, status: "paused" }))
      })
    },
    [fail, viewer]
  )

  // A stream that stopped (it was paused for long, or another listener took the tuner) or a network failure: ask
  // for play info again, which restarts it or says why not.
  useEffect(() => {
    onFatalRef.current = (fatal: Fatal) => {
      const current = stationRef.current
      if (!current) return
      if (fatal.kind === "media") {
        fail("This browser can't play this station's sound.")
        return
      }
      if (attemptRef.current >= 3) {
        fail(fatal.details || "The station stopped.")
        return
      }
      attemptRef.current += 1
      const generation = generationRef.current
      window.setTimeout(() => {
        if (
          generation === generationRef.current &&
          stationRef.current?.id === current.id
        )
          void start(current)
      }, 1000 * attemptRef.current)
    }
  })

  const play = useCallback(
    (target: RadioStation, list?: RadioStation[]) => {
      const audio = audioRef.current
      if (!audio) return
      if (list) listRef.current = list
      const previous = stationRef.current
      if (previous && previous.id !== target.id) {
        leaveStation(previous.id, viewer)
        // Its stream may end at once (another station needs the tuner): stop loading it while the next one starts.
        generationRef.current++
        engineRef.current?.destroy()
        engineRef.current = null
      }
      // iOS: only a play() inside the tap unlocks the element; the stream's URL comes after a request.
      if (prefersNativeHls()) {
        audio.src = silence()
        audio.play().catch(() => {})
      }
      stationRef.current = target
      saveStation(target)
      setEngaged(true)
      attemptRef.current = 0
      void start(target)
    },
    [start, viewer]
  )

  const stop = useCallback(() => {
    const previous = stationRef.current
    if (previous) leaveStation(previous.id, viewer)
    if (sleepAtRef.current != null) {
      sleepAtRef.current = null
      setSleepLeft(null)
      sendSleep(viewer, null)
    }
    stationRef.current = null
    saveStation(null)
    setEngaged(false)
    generationRef.current++
    engineRef.current?.destroy()
    engineRef.current = null
    const audio = audioRef.current
    if (audio) {
      audio.pause()
      audio.removeAttribute("src")
      audio.load()
      audio.volume = storedVolume() // after a sleep timer's fade
    }
    setState({ station: null, status: "idle", error: null })
  }, [viewer])

  const setSleep = useCallback(
    (minutes: number | null) => {
      const audio = audioRef.current
      if (audio) audio.volume = storedVolume()
      sleepAtRef.current =
        minutes == null ? null : Date.now() + minutes * 60_000
      setSleepLeft(minutes == null ? null : minutes * 60)
      sendSleep(viewer, minutes == null ? null : minutes * 60)
    },
    [viewer]
  )

  /** The sleep timer: fades the last seconds and stops the radio once it's due. */
  const checkSleep = useCallback(() => {
    const at = sleepAtRef.current
    if (at == null) return
    const left = (at - Date.now()) / 1000
    if (left <= 0) {
      stop()
      return
    }
    setSleepLeft(Math.ceil(left))
    const audio = audioRef.current
    if (audio && !volumeLocked && left < SLEEP_FADE)
      audio.volume = storedVolume() * (left / SLEEP_FADE)
  }, [stop, volumeLocked])

  // Checked every half second while it runs, and whenever the page runs again: a locked phone may not run timers
  // (the server ends the playlist then, and the element says "ended").
  const sleeping = sleepLeft != null
  useEffect(() => {
    if (!sleeping) return
    const audio = audioRef.current
    const timer = window.setInterval(checkSleep, 500)
    document.addEventListener("visibilitychange", checkSleep)
    window.addEventListener("pageshow", checkSleep)
    audio?.addEventListener("timeupdate", checkSleep)
    audio?.addEventListener("ended", checkSleep)
    return () => {
      window.clearInterval(timer)
      document.removeEventListener("visibilitychange", checkSleep)
      window.removeEventListener("pageshow", checkSleep)
      audio?.removeEventListener("timeupdate", checkSleep)
      audio?.removeEventListener("ended", checkSleep)
    }
  }, [sleeping, checkSleep])

  const toggle = useCallback(() => {
    const audio = audioRef.current
    const current = stationRef.current
    if (!audio || !current) return
    // An error, or a station brought back from the last visit (nothing loaded yet): start it, in the tap (iOS).
    if (state.status === "error" || !engineRef.current) {
      play(current)
      return
    }
    if (audio.paused) {
      audio.play().catch(() => play(current))
    } else audio.pause()
  }, [play, state.status])

  const seekBy = useCallback((seconds: number) => {
    const audio = audioRef.current
    const range = engineRef.current?.window()
    if (!audio || !range) return
    audio.currentTime = Math.min(
      range.end,
      Math.max(range.start + 1, audio.currentTime + seconds)
    )
    if (audio.paused) audio.play().catch(() => {})
  }, [])

  const goLive = useCallback(() => {
    const audio = audioRef.current
    const edge = engineRef.current?.liveEdge()
    if (!audio || edge == null) return
    audio.currentTime = edge
    if (audio.paused) audio.play().catch(() => {})
  }, [])

  const setBuffer = useCallback((next: RadioBuffer) => {
    setBufferState(next)
    saveBuffer(next)
  }, [])

  const setVolume = useCallback((v: number) => {
    const audio = audioRef.current
    if (audio) audio.volume = v
    setVolumeState(v)
    saveVolume(v)
  }, [])

  // The element's own events say what's happening (calls and Siri pause it too).
  useEffect(() => {
    const audio = audioRef.current
    if (!audio) return
    audio.volume = storedVolume()
    const onPlaying = () => {
      if (!stationRef.current || audio.src === silentUrl) return
      attemptRef.current = 0
      setState((s) =>
        s.station ? { ...s, status: "playing", error: null } : s
      )
    }
    const onPause = () =>
      setState((s) =>
        s.station && s.status !== "error" && s.status !== "loading"
          ? { ...s, status: "paused" }
          : s
      )
    audio.addEventListener("playing", onPlaying)
    audio.addEventListener("pause", onPause)
    return () => {
      audio.removeEventListener("playing", onPlaying)
      audio.removeEventListener("pause", onPause)
    }
  }, [])

  // Another player (a film, a TV channel) starting stops the radio.
  useEffect(() => {
    const onPlay = (e: Event) => {
      if (
        e.target instanceof HTMLMediaElement &&
        e.target !== audioRef.current &&
        stationRef.current
      )
        stop()
    }
    document.addEventListener("play", onPlay, true)
    return () => document.removeEventListener("play", onPlay, true)
  }, [stop])

  // Closing the tab or logging out (the layout unmounts) frees the station at once.
  useEffect(() => {
    const onHide = () => {
      if (stationRef.current) leaveStation(stationRef.current.id, viewer)
    }
    window.addEventListener("pagehide", onHide)
    return () => {
      window.removeEventListener("pagehide", onHide)
      onHide()
      engineRef.current?.destroy()
      engineRef.current = null
    }
  }, [viewer])

  // Where playback is, every second: the date being heard (for now playing) and how far behind live.
  useEffect(() => {
    if (!station) return
    const timer = window.setInterval(() => {
      const audio = audioRef.current
      const engine = engineRef.current
      if (!audio || !engine) return
      const edge = engine.liveEdge()
      const range = engine.window()
      const behind = edge != null ? edge - audio.currentTime : null
      setClock({
        date: engine.playingDate(),
        behind: behind != null && behind > LIVE_MARGIN ? behind : null,
        canSeek: !!range && range.end - range.start > 20,
      })
    }, 1000)
    return () => window.clearInterval(timer)
  }, [station])

  const entries = nowQuery.data?.entries
  const nowText = useMemo(() => {
    if (!entries?.length) return station?.nowPlaying ?? null
    if (clock.date == null) return entries[entries.length - 1].text
    let text: string | null = null
    for (const e of entries)
      if (new Date(e.at).getTime() <= clock.date) text = e.text
    return text ?? entries[0].text
  }, [entries, clock.date, station?.nowPlaying])
  const slideHash = nowQuery.data?.slide
  const signal = nowQuery.data?.signal ?? null
  const slideUrl =
    station && slideHash
      ? `/api/radio/stations/${station.id}/slide?h=${slideHash}`
      : null

  // The browser tab while it plays: the station's name and logo.
  useTab(
    "radio",
    station && (state.status === "playing" || state.status === "loading")
      ? {
          title: station.name,
          icon: station.logo ? imageUrl(station.logo, 64) : null,
        }
      : null
  )

  // The lock screen and media keys: what's on, play/pause, previous/next station. Set again whenever playing starts
  // or the text changes, because the film and TV players clear their handlers when they close.
  useEffect(() => {
    if (!("mediaSession" in navigator)) return
    if (!station) {
      // Only when it's still the radio's: music starting stops the radio and has the lock screen by now.
      releaseMediaSession("radio")
      return
    }
    claimMediaSession("radio")
    // The DAB slide while there is one, else the station's logo (PNG: see artworkUrl).
    const artwork = slideUrl
      ? [{ src: new URL(slideUrl, location.href).href, sizes: "320x240" }]
      : station.logo
        ? [
            {
              src: artworkUrl(station.logo, 240, "png"),
              sizes: "240x240",
              type: "image/png",
            },
          ]
        : []
    navigator.mediaSession.metadata = new MediaMetadata({
      title: nowText ?? station.name,
      artist: nowText ? station.name : (station.where ?? "Radio"),
      album: "Radio",
      artwork,
    })
    const zap = (step: number) => {
      const list = listRef.current
      const index = list.findIndex((s) => s.id === station.id)
      if (index < 0 || list.length < 2) return
      play(list[(index + step + list.length) % list.length])
    }
    const actions: [MediaSessionAction, MediaSessionActionHandler | null][] = [
      ["play", () => void audioRef.current?.play().catch(() => {})],
      ["pause", () => audioRef.current?.pause()],
      ["stop", () => stop()],
      ["previoustrack", () => zap(-1)],
      ["nexttrack", () => zap(1)],
      ["seekbackward", () => seekBy(-10)],
      ["seekforward", () => seekBy(10)],
    ]
    for (const [action, handler] of actions) {
      try {
        navigator.mediaSession.setActionHandler(action, handler)
      } catch {
        // Not supported here.
      }
    }
  }, [station, nowText, slideUrl, state.status, play, stop, seekBy])

  const api = useMemo<RadioApi>(
    () => ({
      ...state,
      nowText,
      slideUrl,
      signal,
      behind: clock.behind,
      canSeek: clock.canSeek,
      volume,
      volumeLocked,
      play,
      toggle,
      stop,
      seekBy,
      goLive,
      setVolume,
      sleepLeft,
      setSleep,
      buffer: station && bufferFor(station) && buffer,
      setBuffer,
    }),
    [
      state,
      nowText,
      slideUrl,
      signal,
      clock,
      volume,
      volumeLocked,
      play,
      toggle,
      stop,
      seekBy,
      goLive,
      setVolume,
      sleepLeft,
      setSleep,
      station,
      buffer,
      setBuffer,
    ]
  )

  return (
    <RadioContext value={api}>
      {/* biome-ignore lint: an audio element without captions (radio) */}
      <audio
        ref={audioRef}
        preload="none"
        className="hidden"
        data-testid="radio-audio"
      />
      {children}
    </RadioContext>
  )
}
