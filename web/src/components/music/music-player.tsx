import { useActivityReport } from "@/components/activity/use-activity-report"
import { secondsToTicks } from "@/lib/format"
import {
  createContext,
  use,
  useCallback,
  useEffect,
  useMemo,
  useRef,
  useState,
} from "react"
import { useQueryClient } from "@tanstack/react-query"
import { toast } from "sonner"
import { fetchClient, type TrackSummary } from "@/api/client"
import { lyricsQuery, MUSIC_PATHS } from "@/api/queries"
import {
  claimMediaSession,
  releaseMediaSession,
} from "@/components/audio/media-session"
import type { Sleep } from "@/components/audio/sleep-menu"
import { useTab } from "@/components/audio/tab"
import { saveVolume, storedVolume } from "@/components/audio/volume"
import { prefersNativeHls } from "@/components/live/hls-engine"
import {
  gainFactor,
  gainFor,
  type GainMode,
  saveGainMode,
  storedGainMode,
} from "@/components/music/gain"
import { counts, listenedMore } from "@/components/music/play-count"
import * as Q from "@/components/music/queue"
import { artworkUrl, imageUrl } from "@/lib/images"

/**
 * Music plays in the bar at the bottom of every page, from a queue. One <audio> for the whole visit (above the
 * full-screen routes in the layout, like the radio's), fed the files themselves with range requests, the next one
 * when a song ends: Platenkast's way, which keeps playing on a locked iPhone. Songs the browser can't play are asked
 * for converted (AAC, made once on the server). The radio and music never play at once: starting one stops the other,
 * and the film and TV players pause music. Where the page may set the volume (not iOS), the element plays through a
 * Web Audio gain that evens out songs' loudness (`gain.ts`).
 */

export type MusicStatus = "idle" | "loading" | "playing" | "paused" | "error"

export type MusicApi = {
  queue: Q.QueueState<TrackSummary>
  current: TrackSummary | null
  status: MusicStatus
  shuffle: boolean
  repeat: Q.Repeat
  volume: number
  /** iOS doesn't let a page set the volume (nor even out loudness). */
  volumeLocked: boolean
  gainMode: GainMode
  setGainMode: (mode: GainMode) => void
  /** Seconds left on the sleep timer (null: not set) and whether it stops at the end of this song. */
  sleepLeft: number | null
  sleepEndOfSong: boolean
  /** Plays these songs from the one at `at` (shuffled: that one first, the rest in random order; at null: a random first). */
  play: (
    tracks: TrackSummary[],
    at?: number | null,
    options?: { shuffle?: boolean }
  ) => void
  toggle: () => void
  next: () => void
  previous: () => void
  seek: (seconds: number) => void
  /** Where the song is right now, read from the element (for following it every frame: lyrics). */
  currentTime: () => number
  jump: (key: number) => void
  playNext: (tracks: TrackSummary[]) => void
  addToQueue: (tracks: TrackSummary[]) => void
  remove: (key: number) => void
  move: (key: number, afterKey: number | null) => void
  toggleShuffle: () => void
  cycleRepeat: () => void
  setVolume: (volume: number) => void
  setSleep: (sleep: Sleep) => void
  /** Stops and empties the queue (the bar goes). */
  stop: () => void
}

export type MusicTime = { position: number; duration: number; buffered: number }

const MusicContext = createContext<MusicApi | null>(null)
const MusicTimeContext = createContext<MusicTime>({
  position: 0,
  duration: 0,
  buffered: 0,
})

export function useMusic() {
  const music = use(MusicContext)
  if (!music) throw new Error("useMusic outside MusicPlayerProvider")
  return music
}

/** Where the song is: changes four times a second, so only what shows it reads it. */
export function useMusicTime() {
  return use(MusicTimeContext)
}

const STORAGE_KEY = "stroopwafelcast.music.queue"
const SLEEP_FADE = 10

/** The type and codec a browser is asked about, per container and codec. Null: no browser plays it (WMA, APE). */
function mimeOf(track: TrackSummary): string | null {
  const codec = track.codec ?? ""
  switch (track.container) {
    case "mp3":
      return "audio/mpeg"
    case "m4a":
    case "m4b":
    case "mp4":
    case "aac":
    case "alac":
      return codec === "alac"
        ? 'audio/mp4; codecs="alac"'
        : 'audio/mp4; codecs="mp4a.40.2"'
    case "flac":
      return "audio/flac"
    case "ogg":
    case "oga":
    case "opus":
      return codec === "opus"
        ? 'audio/ogg; codecs="opus"'
        : codec === "flac"
          ? 'audio/ogg; codecs="flac"'
          : 'audio/ogg; codecs="vorbis"'
    case "wav":
      return "audio/wav"
    case "aif":
    case "aiff":
      return "audio/aiff"
    default:
      return null
  }
}

function plays(audio: HTMLAudioElement, track: TrackSummary) {
  const mime = mimeOf(track)
  return mime != null && audio.canPlayType(mime) !== ""
}

function streamUrl(track: TrackSummary, convert: boolean) {
  return `/api/music/tracks/${track.id}/stream${convert ? "?convert=true" : ""}`
}

type Saved = {
  tracks: TrackSummary[]
  index: number
  position: number
  repeat: Q.Repeat
}

function load(): Saved | null {
  try {
    const saved = JSON.parse(
      localStorage.getItem(STORAGE_KEY) ?? "null"
    ) as Saved | null
    return saved?.tracks?.length ? saved : null
  } catch {
    return null
  }
}

export function MusicPlayerProvider({
  children,
}: {
  children: React.ReactNode
}) {
  const audioRef = useRef<HTMLAudioElement>(null)
  const queryClient = useQueryClient()
  const [queue, setQueue] = useState<Q.QueueState<TrackSummary>>(() => {
    // The last visit's queue, paused where it was (never playing by itself: iOS needs a tap, and it'd be rude).
    const saved = load()
    if (!saved) return Q.emptyQueue()
    return Q.start(saved.tracks, saved.index, saved.repeat)
  })
  /** The queue as of the last change, for event handlers (every change sets both). */
  const queueRef = useRef(queue)
  const [status, setStatus] = useState<MusicStatus>("idle")
  const [time, setTime] = useState<MusicTime>({
    position: load()?.position ?? 0,
    duration: 0,
    buffered: 0,
  })
  const [volume, setVolumeState] = useState(storedVolume)
  const volumeLocked = useMemo(
    () => prefersNativeHls() && navigator.maxTouchPoints > 0,
    []
  )
  const [gainMode, setGainModeState] = useState(storedGainMode)
  const gainModeRef = useRef(gainMode)
  /** The element routed through a gain node: made once, inside a tap (an AudioContext made without one stays silent). */
  const graphRef = useRef<{ ctx: AudioContext; gain: GainNode } | null>(null)
  const sleepAtRef = useRef<number | null>(null)
  const [sleepLeft, setSleepLeft] = useState<number | null>(null)
  const [sleepEndOfSong, setSleepEndOfSong] = useState(false)
  const sleepEndRef = useRef(false)

  /** The song loaded into the element (its id and whether it's the converted stream), and where it's to start. */
  const loadedRef = useRef<{ id: string; converted: boolean } | null>(null)
  const startAtRef = useRef(0)
  /** Seconds listened to the loaded song, and whether that counted as a play yet. */
  const listenedRef = useRef({ seconds: 0, at: 0, counted: false })

  const current = Q.current(queue)
  // Music shows in Activity while it plays (a queue restored paused at the start of a visit isn't listening).
  const [musicPlayer] = useState(
    () => Math.random().toString(36).slice(2) + Date.now().toString(36)
  )
  useActivityReport(
    current && (status === "playing" || status === "loading")
      ? {
          player: musicPlayer,
          kind: "Music",
          itemId: current.id,
          paused: false,
          position: () => secondsToTicks(audioRef.current?.currentTime ?? 0),
          method: () => (loadedRef.current?.converted ? "Audio" : "Direct"),
        }
      : null
  )

  /** The gain node, made the first time it's needed inside a tap or key press; null on iOS, while off, or outside one. */
  const ensureGraph = useCallback(() => {
    const audio = audioRef.current
    const graph = graphRef.current
    if (graph) {
      if (graph.ctx.state !== "running") void graph.ctx.resume().catch(() => {})
      return graph
    }
    if (
      !audio ||
      volumeLocked ||
      gainModeRef.current === "off" ||
      typeof AudioContext === "undefined" ||
      navigator.userActivation?.isActive === false
    )
      return null
    try {
      const ctx = new AudioContext()
      const gain = ctx.createGain()
      ctx.createMediaElementSource(audio).connect(gain).connect(ctx.destination)
      graphRef.current = { ctx, gain }
      void ctx.resume().catch(() => {})
      return graphRef.current
    } catch {
      return null
    }
  }, [volumeLocked])

  /** Sets the gain for the queue's current song (when a song loads, and when the mode changes). */
  const applyGain = useCallback(() => {
    const graph = ensureGraph()
    if (!graph) return
    const q = queueRef.current
    const value = gainFactor(
      gainFor(
        q.entries.map((e) => e.track),
        q.index,
        gainModeRef.current,
        q.original != null
      )
    )
    graph.gain.gain.setValueAtTime(value, graph.ctx.currentTime)
  }, [ensureGraph])

  /** Loads a song into the element; plays it when asked (inside a tap for the first one: iOS). */
  const loadTrack = useCallback(
    (
      track: TrackSummary,
      autoplay: boolean,
      startAt = 0,
      forceConvert = false
    ) => {
      const audio = audioRef.current
      if (!audio) return
      const convert = forceConvert || !plays(audio, track)
      loadedRef.current = { id: track.id, converted: convert }
      startAtRef.current = startAt
      listenedRef.current = { seconds: 0, at: startAt, counted: false }
      applyGain()
      audio.src = streamUrl(track, convert)
      setTime({
        position: startAt,
        duration: (track.durationTicks ?? 0) / 10_000_000,
        buffered: 0,
      })
      if (autoplay) {
        setStatus("loading")
        audio.play().catch((e: unknown) => {
          // Blocked without a tap: the play button starts it.
          if (e instanceof DOMException && e.name === "NotAllowedError")
            setStatus("paused")
        })
      } else setStatus("paused")
    },
    [applyGain]
  )

  const go = useCallback(
    (next: Q.QueueState<TrackSummary>, autoplay = true) => {
      setQueue(next)
      queueRef.current = next
      const track = Q.current(next)
      if (track) loadTrack(track, autoplay)
    },
    [loadTrack]
  )

  const play = useCallback<MusicApi["play"]>(
    (tracks, at = 0, options) => {
      const playable = tracks.filter((t) => !t.isMissing)
      if (!playable.length) return
      const index =
        at == null
          ? null
          : Math.max(0, playable.indexOf(tracks[at] ?? playable[0]))
      go(Q.start(playable, index, queueRef.current.repeat, options?.shuffle))
    },
    [go]
  )

  const toggle = useCallback(() => {
    const audio = audioRef.current
    const track = Q.current(queueRef.current)
    if (!audio || !track) return
    if (loadedRef.current?.id !== track.id || status === "error") {
      loadTrack(track, true, time.position)
      return
    }
    if (audio.paused) {
      setStatus("loading")
      applyGain()
      audio.play().catch(() => setStatus("paused"))
    } else audio.pause()
  }, [loadTrack, applyGain, status, time.position])

  const next = useCallback(() => {
    const following = Q.next(queueRef.current)
    if (following) go(following)
  }, [go])

  const previous = useCallback(() => {
    const audio = audioRef.current
    const { state, restart } = Q.previous(
      queueRef.current,
      audio?.currentTime ?? 0
    )
    if (restart) {
      if (audio) audio.currentTime = 0
      return
    }
    go(state)
  }, [go])

  const seek = useCallback((seconds: number) => {
    const audio = audioRef.current
    if (!audio) return
    if (loadedRef.current?.id !== Q.current(queueRef.current)?.id) {
      // A restored queue that hasn't loaded yet: start there when played.
      setTime((t) => ({ ...t, position: seconds }))
      return
    }
    audio.currentTime = seconds
    setTime((t) => ({ ...t, position: seconds }))
  }, [])

  const stop = useCallback(() => {
    const audio = audioRef.current
    if (audio) {
      audio.pause()
      audio.removeAttribute("src")
      audio.load()
      audio.volume = storedVolume()
    }
    loadedRef.current = null
    sleepAtRef.current = null
    sleepEndRef.current = false
    setSleepLeft(null)
    setSleepEndOfSong(false)
    setQueue(Q.emptyQueue())
    queueRef.current = Q.emptyQueue()
    setStatus("idle")
    setTime({ position: 0, duration: 0, buffered: 0 })
    releaseMediaSession("music")
  }, [])

  const edit = useCallback(
    (change: (q: Q.QueueState<TrackSummary>) => Q.QueueState<TrackSummary>) => {
      const next = change(queueRef.current)
      queueRef.current = next
      setQueue(next)
    },
    []
  )

  const playNext = useCallback<MusicApi["playNext"]>(
    (tracks) => {
      const playable = tracks.filter((t) => !t.isMissing)
      if (!playable.length) return
      if (!Q.current(queueRef.current)) return play(playable)
      edit((q) => Q.playNext(q, playable))
      toast(
        playable.length === 1
          ? `${playable[0].title} plays next`
          : `${playable.length} songs play next`
      )
    },
    [edit, play]
  )

  const addToQueue = useCallback<MusicApi["addToQueue"]>(
    (tracks) => {
      const playable = tracks.filter((t) => !t.isMissing)
      if (!playable.length) return
      if (!Q.current(queueRef.current)) return play(playable)
      edit((q) => Q.add(q, playable))
      toast(
        playable.length === 1
          ? `Added ${playable[0].title} to the queue`
          : `Added ${playable.length} songs to the queue`
      )
    },
    [edit, play]
  )

  const jump = useCallback(
    (key: number) =>
      go(
        Q.jump(
          queueRef.current,
          queueRef.current.entries.findIndex((e) => e.key === key)
        )
      ),
    [go]
  )
  const remove = useCallback(
    (key: number) => edit((q) => Q.remove(q, key)),
    [edit]
  )
  const move = useCallback(
    (key: number, afterKey: number | null) =>
      edit((q) => Q.move(q, key, afterKey)),
    [edit]
  )
  const toggleShuffle = useCallback(
    () => edit((q) => Q.toggleShuffle(q)),
    [edit]
  )
  const cycleRepeat = useCallback(() => edit((q) => Q.cycleRepeat(q)), [edit])

  const setVolume = useCallback((v: number) => {
    const audio = audioRef.current
    if (audio) audio.volume = v
    setVolumeState(v)
    saveVolume(v)
  }, [])

  const setGainMode = useCallback(
    (mode: GainMode) => {
      gainModeRef.current = mode
      setGainModeState(mode)
      saveGainMode(mode)
      if (graphRef.current || Q.current(queueRef.current)) applyGain()
    },
    [applyGain]
  )

  const setSleep = useCallback((sleep: Sleep) => {
    const audio = audioRef.current
    if (audio) audio.volume = storedVolume()
    setSleepEndOfSong(sleep === "song")
    sleepEndRef.current = sleep === "song"
    sleepAtRef.current =
      typeof sleep === "number" ? Date.now() + sleep * 60_000 : null
    setSleepLeft(typeof sleep === "number" ? sleep * 60 : null)
  }, [])

  const fallAsleep = useCallback(() => {
    const audio = audioRef.current
    sleepAtRef.current = null
    sleepEndRef.current = false
    setSleepLeft(null)
    setSleepEndOfSong(false)
    if (audio) {
      audio.pause()
      audio.volume = storedVolume()
    }
  }, [])

  // The sleep timer: fades the last seconds (not on iOS) and pauses once it's due; checked twice a second and
  // whenever the page runs again or the song moves on (a locked phone may not run timers).
  const sleeping = sleepLeft != null
  useEffect(() => {
    if (!sleeping) return
    const audio = audioRef.current
    const check = () => {
      const at = sleepAtRef.current
      if (at == null) return
      const left = (at - Date.now()) / 1000
      if (left <= 0) return fallAsleep()
      setSleepLeft(Math.ceil(left))
      if (audio && !volumeLocked && left < SLEEP_FADE)
        audio.volume = storedVolume() * (left / SLEEP_FADE)
    }
    const timer = window.setInterval(check, 500)
    document.addEventListener("visibilitychange", check)
    audio?.addEventListener("timeupdate", check)
    return () => {
      window.clearInterval(timer)
      document.removeEventListener("visibilitychange", check)
      audio?.removeEventListener("timeupdate", check)
    }
  }, [sleeping, fallAsleep, volumeLocked])

  // The element's own events say what's happening (calls and Siri pause it too), and a song that ends moves on.
  useEffect(() => {
    const audio = audioRef.current
    if (!audio) return
    audio.volume = storedVolume()
    const countPlay = (track: TrackSummary) => {
      if (listenedRef.current.counted) return
      listenedRef.current.counted = true
      void fetchClient
        .POST("/api/music/plays", { body: { trackId: track.id } })
        .then(() =>
          queryClient.invalidateQueries({
            predicate: (q) =>
              typeof q.queryKey[1] === "string" &&
              (MUSIC_PATHS as readonly string[]).includes(q.queryKey[1]),
          })
        )
    }
    const onLoaded = () => {
      if (startAtRef.current > 0) {
        audio.currentTime = startAtRef.current
        startAtRef.current = 0
      }
    }
    const onPlaying = () => {
      setStatus("playing")
      // A context the browser suspended (another tab, a call) would keep the routed element silent.
      const ctx = graphRef.current?.ctx
      if (ctx && ctx.state !== "running") void ctx.resume().catch(() => {})
    }
    const onPause = () => setStatus((s) => (s === "error" ? s : "paused"))
    const onWaiting = () => setStatus("loading")
    const onTime = () => {
      const t = audio.currentTime
      const l = listenedRef.current
      l.seconds = listenedMore(l.seconds, l.at, t, audio.playbackRate)
      l.at = t
      const track = Q.current(queueRef.current)
      if (
        track &&
        loadedRef.current?.id === track.id &&
        !l.counted &&
        counts(l.seconds, audio.duration)
      )
        countPlay(track)
      const buffered = audio.buffered.length
        ? audio.buffered.end(audio.buffered.length - 1)
        : 0
      setTime({
        position: t,
        duration: Number.isFinite(audio.duration)
          ? audio.duration
          : (track?.durationTicks ?? 0) / 10_000_000,
        buffered,
      })
    }
    const onEnded = () => {
      const track = Q.current(queueRef.current)
      if (track) countPlay(track)
      if (sleepEndRef.current) return fallAsleep()
      const { state, stop: done, again } = Q.ended(queueRef.current)
      if (again) {
        audio.currentTime = 0
        void audio.play().catch(() => {})
        listenedRef.current = { seconds: 0, at: 0, counted: false }
        return
      }
      if (done) {
        // The end of the queue: on the last song, rewound, ready to play again.
        audio.currentTime = 0
        setStatus("paused")
        return
      }
      queueRef.current = state
      setQueue(state)
      const following = Q.current(state)
      // Straight from the event: on a locked iPhone this is the moment the page may still start the next one.
      if (following) loadTrack(following, true)
    }
    const onError = () => {
      const track = Q.current(queueRef.current)
      const loaded = loadedRef.current
      if (
        !track ||
        !loaded ||
        loaded.id !== track.id ||
        !audio.getAttribute("src")
      )
        return
      // The browser couldn't play the file after all: ask for it converted once, then give up on this song.
      if (!loaded.converted) {
        loadTrack(track, true, audio.currentTime || 0, true)
        return
      }
      setStatus("error")
      toast.error(`Can't play ${track.title} here`)
      const following = Q.next(queueRef.current)
      if (following && Q.current(following)?.id !== track.id)
        window.setTimeout(() => {
          if (Q.current(queueRef.current)?.id === track.id) {
            queueRef.current = following
            setQueue(following)
            loadTrack(Q.current(following)!, true)
          }
        }, 1500)
    }
    audio.addEventListener("loadedmetadata", onLoaded)
    audio.addEventListener("playing", onPlaying)
    audio.addEventListener("pause", onPause)
    audio.addEventListener("waiting", onWaiting)
    audio.addEventListener("timeupdate", onTime)
    audio.addEventListener("ended", onEnded)
    audio.addEventListener("error", onError)
    return () => {
      audio.removeEventListener("loadedmetadata", onLoaded)
      audio.removeEventListener("playing", onPlaying)
      audio.removeEventListener("pause", onPause)
      audio.removeEventListener("waiting", onWaiting)
      audio.removeEventListener("timeupdate", onTime)
      audio.removeEventListener("ended", onEnded)
      audio.removeEventListener("error", onError)
    }
  }, [loadTrack, fallAsleep, queryClient])

  // Another player starting (the radio, a film, a TV channel) pauses music.
  useEffect(() => {
    const onPlay = (e: Event) => {
      if (
        e.target instanceof HTMLMediaElement &&
        e.target !== audioRef.current &&
        !audioRef.current?.paused
      )
        audioRef.current?.pause()
    }
    document.addEventListener("play", onPlay, true)
    return () => document.removeEventListener("play", onPlay, true)
  }, [])

  // A song that needs converting is converted ahead, while the one before it plays.
  const upcoming = queue.entries[queue.index + 1]?.track
  useEffect(() => {
    const audio = audioRef.current
    if (!upcoming || !audio || status !== "playing" || plays(audio, upcoming))
      return
    void fetch(streamUrl(upcoming, true), {
      headers: { Range: "bytes=0-0" },
    }).catch(() => {})
  }, [upcoming, status])

  // Lyrics are looked for when a song plays, and for the next one ahead.
  const playing = status === "playing"
  useEffect(() => {
    if (!playing) return
    for (const id of [current?.id, upcoming?.id])
      if (id) void queryClient.prefetchQuery(lyricsQuery(id))
  }, [playing, current?.id, upcoming?.id, queryClient])

  const currentTime = useCallback(() => audioRef.current?.currentTime ?? 0, [])

  // The queue survives a reload (per device), paused where it was.
  useEffect(() => {
    try {
      if (!queue.entries.length) localStorage.removeItem(STORAGE_KEY)
      else
        localStorage.setItem(
          STORAGE_KEY,
          JSON.stringify({
            tracks: queue.entries.map((e) => e.track),
            index: queue.index,
            position: Math.floor(
              audioRef.current?.currentTime ?? time.position
            ),
            repeat: queue.repeat,
          } satisfies Saved)
        )
    } catch {
      // Private mode or a full quota: the queue is a convenience.
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps -- the position is saved with the queue and every few seconds below
  }, [queue])
  const savedAt = useRef(0)
  useEffect(() => {
    if (Date.now() - savedAt.current < 5000 || !queue.entries.length) return
    savedAt.current = Date.now()
    try {
      const saved = load()
      if (saved)
        localStorage.setItem(
          STORAGE_KEY,
          JSON.stringify({ ...saved, position: Math.floor(time.position) })
        )
    } catch {
      // as above
    }
  }, [time.position, queue.entries.length])

  // A restored queue: its songs as they are now (renamed, gone).
  const restored = useRef(false)
  useEffect(() => {
    if (restored.current) return
    restored.current = true
    const saved = queueRef.current.entries.map((e) => e.track)
    if (!saved.length) return
    void fetchClient
      .POST("/api/music/tracks/lookup", {
        body: { ids: saved.map((t) => t.id) },
      })
      .then(({ data }) => {
        if (!data || loadedRef.current) return
        const index = Math.max(
          0,
          data.findIndex((t) => t.id === Q.current(queueRef.current)?.id)
        )
        const next = data.length
          ? Q.start(data, index, queueRef.current.repeat)
          : Q.emptyQueue<TrackSummary>()
        queueRef.current = next
        setQueue(next)
      })
  }, [])

  // The browser tab while it plays: the song and its artists, the album's cover.
  useTab(
    "music",
    current && (status === "playing" || status === "loading")
      ? {
          title: [current.title, current.artists.map((a) => a.name).join(", ")]
            .filter(Boolean)
            .join(" · "),
          icon: current.cover ? imageUrl(current.cover, 64) : null,
        }
      : null
  )

  // The lock screen and media keys: the song, play/pause, previous/next, seeking. Set again on every "playing": iOS
  // loses the handlers at a song's end in the background, and the film and TV players clear theirs when they close.
  useEffect(() => {
    if (
      !("mediaSession" in navigator) ||
      !current ||
      (status !== "playing" && status !== "paused" && status !== "loading")
    )
      return
    claimMediaSession("music")
    const session = navigator.mediaSession
    session.metadata = new MediaMetadata({
      title: current.title,
      artist: current.artists.map((a) => a.name).join(", "),
      album: current.albumTitle,
      artwork: current.cover
        ? [
            {
              src: artworkUrl(current.cover, 500, "jpg"),
              sizes: "500x500",
              type: "image/jpeg",
            },
          ]
        : [],
    })
    const actions: [MediaSessionAction, MediaSessionActionHandler | null][] = [
      ["play", () => toggle()],
      ["pause", () => audioRef.current?.pause()],
      ["stop", () => audioRef.current?.pause()],
      ["previoustrack", () => previous()],
      ["nexttrack", () => next()],
      ["seekto", (d) => d.seekTime != null && seek(d.seekTime)],
      // None: with them, iOS shows ±10 s on the lock screen instead of previous/next song (also the radio's, cleared).
      ["seekbackward", null],
      ["seekforward", null],
    ]
    for (const [action, handler] of actions) {
      try {
        session.setActionHandler(action, handler)
      } catch {
        // Not supported here.
      }
    }
  }, [current, status, toggle, previous, next, seek])

  useEffect(() => {
    if (
      !("mediaSession" in navigator) ||
      !navigator.mediaSession.setPositionState ||
      status !== "playing"
    )
      return
    const audio = audioRef.current
    if (!audio || !Number.isFinite(audio.duration) || audio.duration <= 0)
      return
    try {
      navigator.mediaSession.setPositionState({
        duration: audio.duration,
        position: Math.min(audio.currentTime, audio.duration),
        playbackRate: audio.playbackRate,
      })
    } catch {
      // Safari throws for a position past the duration while the next song loads.
    }
    // Once a second is plenty for the lock screen's bar.
    // eslint-disable-next-line react-hooks/exhaustive-deps -- rounded position on purpose
  }, [status, Math.floor(time.position), current?.id])

  const api = useMemo<MusicApi>(
    () => ({
      queue,
      current,
      status: current ? status : "idle",
      shuffle: queue.original != null,
      repeat: queue.repeat,
      volume,
      volumeLocked,
      gainMode,
      setGainMode,
      sleepLeft,
      sleepEndOfSong,
      play,
      toggle,
      next,
      previous,
      seek,
      currentTime,
      jump,
      playNext,
      addToQueue,
      remove,
      move,
      toggleShuffle,
      cycleRepeat,
      setVolume,
      setSleep,
      stop,
    }),
    [
      queue,
      current,
      status,
      volume,
      volumeLocked,
      gainMode,
      setGainMode,
      sleepLeft,
      sleepEndOfSong,
      play,
      toggle,
      next,
      previous,
      seek,
      currentTime,
      jump,
      playNext,
      addToQueue,
      remove,
      move,
      toggleShuffle,
      cycleRepeat,
      setVolume,
      setSleep,
      stop,
    ]
  )

  return (
    <MusicContext value={api}>
      <MusicTimeContext value={time}>
        {/* biome-ignore lint: an audio element without captions (music) */}
        <audio
          ref={audioRef}
          preload="auto"
          className="hidden"
          data-testid="music-audio"
        />
        {children}
      </MusicTimeContext>
    </MusicContext>
  )
}
