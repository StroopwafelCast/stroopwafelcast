import { useActivityReport } from "@/components/activity/use-activity-report"
import { useCallback, useEffect, useRef, useState } from "react"
import { useQuery, useQueryClient } from "@tanstack/react-query"
import { useNavigate, useRouter } from "@tanstack/react-router"
import type { LiveChannel, LivePlayInfo } from "@/api/client"
import {
  liveBreaksQuery,
  liveSignalQuery,
  liveChannelsQuery,
  livePlayQuery,
} from "@/api/queries"
import { Icon } from "@/components/icon"
import { problemMessage } from "@/components/metadata/use-refresh-item"
import {
  browserSupport,
  Failure,
  ignoresKey,
  store,
  stored,
  SubtitleOverlay,
  useAutoHide,
  usePlayerTaps,
  useVolume,
  VolumeControl,
} from "@/components/player/chrome"
import { toggleFullscreen as toggleFullscreenOf } from "@/components/player/native-fullscreen"
import type { Cue } from "@/components/player/subtitles"
import { Button } from "@/components/ui/button"
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuGroup,
  DropdownMenuLabel,
  DropdownMenuRadioGroup,
  DropdownMenuRadioItem,
  DropdownMenuTrigger,
} from "@/components/ui/dropdown-menu"
import { Spinner } from "@/components/ui/spinner"
import { formatClock, formatTimeOfDay } from "@/lib/format"
import {
  ArrowDownIcon,
  ArrowUpIcon,
  AudioTrackIcon,
  Back10Icon,
  BackIcon,
  Forward10Icon,
  ExitFullScreenIcon,
  FullScreenIcon,
  GuideIcon,
  PauseIcon,
  PlayIcon,
  SubtitleIcon,
} from "@/lib/icons"
import { imageUrl } from "@/lib/images"
import { cn } from "@/lib/utils"
import { ChannelLogo, programmeProgress } from "./channel-logo"
import { SignalBars } from "./signal-bars"
import {
  createEngine,
  type AudioOption,
  type Engine,
  type EngineKind,
  type Fatal,
  type TextTrackOption,
} from "./hls-engine"
import { MiniGuide } from "./mini-guide"
import { FavoriteButton, useFavoriteChannel } from "./favorites"
import { RecordButton } from "./recording-actions"
import { inGroup } from "./groups"
import { SeekBar } from "@/components/player/seek-bar"
import { useTv } from "@/lib/tv/tv-mode"

/** A VOD this short is a channel's slate ("no broadcast right now"): it loops, and the channel is checked again each minute. */
const SLATE_SECONDS = 300
const SLATE_RECHECK = 60_000
/** Restarts after the stream stopped mid-way, before giving up. */
const RESTART_DELAYS = [2000, 5000, 10_000]
const DIGIT_WAIT = 1200
/** Nothing playing this long after a start counts as a failure (hls.js can retry a broken key or segment forever). */
const START_TIMEOUT = 20_000
/** Further behind the live edge than this shows the Live button. */
const BEHIND_SECONDS = 10
/** A window this long gets a seek bar and ±10 s (a tuner channel keeps 30 minutes; most IPTV only a few segments). */
const REWIND_MIN_SECONDS = 60

/** This player's id (not crypto.randomUUID: that needs HTTPS, and phones use the LAN address). */
function playerId() {
  return Array.from({ length: 4 }, () =>
    Math.floor(Math.random() * 2 ** 32).toString(36)
  ).join("-")
}

/** Tells the server this player left a channel, so its conversion, tuner or playlist connection is free at once. */
function leaveChannel(id: string, viewer: string) {
  void fetch(`/api/livetv/channels/${id}/leave?viewer=${viewer}`, {
    method: "POST",
    keepalive: true,
    headers: { "X-StroopwafelCast-Request": "1" },
  }).catch(() => {})
}

/** "−12:30" behind live, or "Live". */
function behindLabel(seconds: number) {
  return seconds < 5 ? "Live" : `−${formatClock(seconds)}`
}

function describe(f: Fatal) {
  return f.status ? `${f.details} (HTTP ${f.status})` : f.details
}

/**
 * Plays a channel; ↑/↓ (or the buttons, or the guide) change channel on the same <video>. Streams always come
 * through StroopwafelCast's proxy, which shares one upstream stream between everyone watching a channel: the browser never
 * fetches a stream itself, so CORS and headers it can't send don't matter.
 */
export function LivePlayer({
  channelId,
  group,
}: {
  channelId: string
  /** The group it was opened from: up/down, the lock screen's next and the mini guide stay in it. */
  group?: string
}) {
  const navigate = useNavigate()
  const router = useRouter()
  const queryClient = useQueryClient()
  const channelsQuery = useQuery(liveChannelsQuery())
  const all = channelsQuery.data ?? []
  // A channel that isn't in the group (unstarred meanwhile) zaps through all of them.
  const grouped = inGroup(all, group)
  const channels = grouped.some((c) => c.id === channelId) ? grouped : all
  const index = channels.findIndex((c) => c.id === channelId)
  const favorite = useFavoriteChannel()

  const videoRef = useRef<HTMLVideoElement>(null)
  const engineRef = useRef<Engine | null>(null)
  const [engineKind, setEngineKind] = useState<EngineKind | null>(null)
  const [info, setInfo] = useState<LivePlayInfo | null>(null)
  const [failure, setFailure] = useState<{
    message: string
    details: string[]
  } | null>(null)
  const [playing, setPlaying] = useState(false)
  const [waiting, setWaiting] = useState(true)
  const [needsTap, setNeedsTap] = useState(false)
  const [slate, setSlate] = useState(false)
  const [ended, setEnded] = useState(false)
  const [behind, setBehind] = useState(false)
  /** The rewindable window and where the player is in it (element time). */
  const [win, setWin] = useState<{
    start: number
    end: number
    /** Where "live" is (hls.js plays a few segments before the end). */
    live: number
    now: number
    buffered: number
  } | null>(null)
  const [audio, setAudio] = useState<AudioOption[]>([])
  const [audioId, setAudioId] = useState(0)
  const [tracks, setTracks] = useState<TextTrackOption[]>([])
  const [textKey, setTextKey] = useState<string | null>(null)
  const [cues, setCues] = useState<Cue[]>([])
  const [guideOpen, setGuideOpen] = useState(false)
  const [highlight, setHighlight] = useState(0)
  const [digits, setDigits] = useState("")
  const [fullscreen, setFullscreen] = useState(false)
  const [menus, setMenus] = useState(0)
  const [clock, setClock] = useState(() => Date.now())
  const [viewer] = useState(playerId)
  /** Over an ad break's filler (Pluto shows its logo where its own player would show ads). */
  const [adBreak, setAdBreak] = useState(false)
  /** Bumped by "Try again": the visit starts over with fresh play info. */
  const [attempt, setAttempt] = useState(0)
  const { volume, setVolume, muted, setMuted, louder } = useVolume(videoRef)
  useActivityReport(
    failure
      ? null
      : { player: viewer, kind: "Live", channelId, paused: !playing }
  )
  const { shown, setShown, show, settle } = useAutoHide()
  const tv = useTv()

  /** This visit's bookkeeping (a channel change starts a new one). */
  const visit = useRef({
    generation: 0,
    info: null as LivePlayInfo | null,
    url: null as string | null,
    attempts: [] as string[],
    firstFrame: false,
    restarts: 0,
    refreshedToken: false,
    textChosen: false,
    slateTimer: 0,
    startTimer: 0,
    /** The latest error the engine retried by itself, for the failure details. */
    lastWarning: null as Fatal | null,
    /** The stream has a window to rewind in (then "behind" is a few seconds, not ten). */
    rewindable: false,
    /** Play info was asked again after a failure before the first picture (an expired link, a channel converted now). */
    reasked: false,
    /** Asked to play converted after this browser couldn't decode the channel. */
    convertAsked: false,
  })

  /** The rewindable window from the engine (refs only, so one function for the whole visit). */
  const updateWindow = useCallback(() => {
    const v = videoRef.current
    const w = engineRef.current?.window()
    // A converted channel's window (ours) grows from its first seconds to 30 minutes; other live streams rarely keep a minute.
    const ours = visit.current.info?.converted === true
    if (!v || !w || (!ours && w.end - w.start < REWIND_MIN_SECONDS)) {
      visit.current.rewindable = false
      setWin((old) => (old ? null : old))
      return
    }
    visit.current.rewindable = true
    const b = v.buffered
    setWin({
      start: w.start,
      end: w.end,
      live: Math.min(w.end, engineRef.current?.liveEdge() ?? w.end),
      now: v.currentTime,
      buffered: b.length ? b.end(b.length - 1) : v.currentTime,
    })
  }, [])

  const channel: LiveChannel | undefined = channels[index] ?? info?.channel

  // Ad breaks: the server marks them in the provider's playlist; what's on screen is dated by the same playlist.
  const breaks = useQuery(
    liveBreaksQuery(
      channelId,
      info?.channel.id === channelId &&
        info.channel.source === "Playlist" &&
        !info.converted
    )
  ).data

  // A TV stick's reception, while one of its channels plays. And whether a converted channel has subtitles: it has a
  // track whenever it has teletext, so the menu waits until the first subtitles came by.
  const tuned = info?.channel.id === channelId ? info : null
  const sent = useQuery(
    liveSignalQuery(
      channelId,
      tuned?.channel.source === "Tuner" ||
        (tuned?.converted === true && !tuned.subtitles && tracks.length > 0),
      tuned?.channel.source !== "Tuner"
    )
  ).data
  const signal = sent?.signal
  const texts =
    tuned?.converted && !tuned.subtitles && !sent?.subtitles ? [] : tracks
  useEffect(() => {
    const ranges = (breaks ?? []).map((b) => [
      Date.parse(b.start),
      Date.parse(b.end),
    ])
    const timer = window.setInterval(() => {
      const at = engineRef.current?.playingDate()
      setAdBreak(at != null && ranges.some(([s, e]) => at >= s && at < e))
    }, 1000)
    return () => window.clearInterval(timer)
  }, [breaks])

  // ---- Engine (one per player, on the one element) --------------------------------------------------------------

  const handlers = useRef({
    fatal: (() => {}) as (f: Fatal) => void,
  })
  useEffect(() => {
    const v = videoRef.current
    if (!v) return
    let engine: Engine | null = null
    let cancelled = false
    createEngine(v, {
      onFatal: (f) => handlers.current.fatal(f),
      onWarning: (w) => {
        visit.current.lastWarning = w
      },
      onTimeline: ({ vod, duration }) => {
        const short = vod && duration > 0 && duration < SLATE_SECONDS
        setSlate(short)
        v.loop = short
      },
      onTracks: (a, t) => {
        setAudio(a)
        setTracks(t)
        // Subtitles on if they were on last time, once per channel.
        const s = visit.current
        if (
          t.length &&
          !s.textChosen &&
          stored("stroopwafelcast.live.subtitles", "off") === "on"
        ) {
          s.textChosen = true
          setTextKey(t[0].key)
          engineRef.current?.setText(t[0].key)
        }
      },
      onCues: (_, list) => setCues(list),
    })
      .then((created) => {
        if (cancelled) return created.destroy()
        engine = created
        engineRef.current = created
        setEngineKind(created.kind)
      })
      .catch((e: Error) =>
        setFailure({ message: e.message, details: [browserSupport()] })
      )
    return () => {
      cancelled = true
      engine?.destroy()
      engineRef.current = null
    }
  }, [])

  const playVideo = () => {
    const v = videoRef.current
    if (!v) return
    v.play().catch((e: DOMException) => {
      if (e.name === "NotAllowedError") setNeedsTap(true)
    })
  }

  const start = () => {
    const s = visit.current
    const engine = engineRef.current
    if (!engine || !s.info) return
    const url = s.info.url
    if (!url) {
      setFailure({
        message:
          "This channel can't be played: its stream address is too long for StroopwafelCast to relay.",
        details: s.attempts,
      })
      return
    }
    s.url = url
    s.lastWarning = null
    setWaiting(true)
    engine.load(url)
    playVideo()
    // Nothing on screen after a while: a failure.
    window.clearTimeout(s.startTimer)
    const generation = s.generation
    s.startTimer = window.setTimeout(() => {
      if (generation !== s.generation || s.firstFrame || s.url !== url) return
      // Loaded but waiting for a tap (autoplay blocked): that's not a failure.
      const v = videoRef.current
      if (v && v.paused && v.readyState >= HTMLMediaElement.HAVE_CURRENT_DATA)
        return
      const w = s.lastWarning
      handlers.current.fatal({
        kind: "network",
        url: w?.url,
        status: w?.status,
        details: w
          ? `nothing played within 20 s; last: ${w.details}`
          : "nothing played within 20 s",
      })
    }, START_TIMEOUT)
  }

  // A new channel: fresh play info (the proxy URL's token is minted now).
  useEffect(() => {
    const engine = engineRef.current
    if (!engine) return
    const s = visit.current
    const generation = ++s.generation
    window.clearInterval(s.slateTimer)
    window.clearTimeout(s.startTimer)
    Object.assign(s, {
      info: null,
      url: null,
      attempts: [],
      firstFrame: false,
      restarts: 0,
      refreshedToken: false,
      textChosen: false,
      reasked: false,
      convertAsked: false,
    })
    setFailure(null)
    setEnded(false)
    setSlate(false)
    setBehind(false)
    setAudio([])
    setTracks([])
    setTextKey(null)
    setCues([])
    setInfo(null)
    show()
    queryClient
      .fetchQuery(livePlayQuery(channelId, viewer))
      .then((data) => {
        if (generation !== s.generation) return
        s.info = data
        setInfo(data)
        if (data.channel.kind === "Unsupported") {
          setFailure({
            message:
              "This channel's stream type isn't supported: StroopwafelCast plays HLS and MPEG-TS channels.",
            details: [],
          })
          return
        }
        start()
      })
      .catch((e: unknown) => {
        if (generation !== s.generation) return
        setFailure({
          message: problemMessage(e, "This channel can't be played."),
          details: [],
        })
      })
    return () => {
      // Leaving frees the channel's conversion, tuner or playlist connection for the next channel right away.
      if (s.info) leaveChannel(channelId, viewer)
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps -- a visit per channel (and once the engine exists)
  }, [channelId, engineKind, attempt])

  // Closing the tab leaves too.
  useEffect(() => {
    const onHide = () => {
      if (visit.current.info) leaveChannel(channelId, viewer)
    }
    window.addEventListener("pagehide", onHide)
    return () => window.removeEventListener("pagehide", onHide)
  }, [channelId, viewer])

  useEffect(() => {
    handlers.current.fatal = (f: Fatal) => {
      const s = visit.current
      const engine = engineRef.current
      if (!engine || !s.info) return
      const kind = engine.kind

      // Fresh play info, then start again; when the channel can't play now, its reason (tuners busy, no signal…).
      const replay = (convert = false) => {
        const generation = s.generation
        queryClient
          .fetchQuery(livePlayQuery(channelId, viewer, convert))
          .then((data) => {
            if (generation !== s.generation) return
            s.info = data
            setInfo(data)
            start()
          })
          .catch((e: unknown) => {
            if (generation !== s.generation) return
            s.attempts.push(`${kind}: ${describe(f)}`)
            setFailure({
              message: problemMessage(e, "The channel couldn't be loaded."),
              details: [...s.attempts, browserSupport()],
            })
          })
      }
      // This browser can't decode the channel as it is (HEVC, AC-3…): ask for it converted, once.
      if (
        f.kind === "media" &&
        !s.firstFrame &&
        !s.info.converted &&
        !s.convertAsked
      ) {
        s.convertAsked = true
        s.attempts.push(`${kind}: ${describe(f)}`)
        replay(true)
        return
      }
      // A converted channel's stream ended (unplugged, signal gone, connection lost, nobody watched): ask again, which
      // says why if it can't. The iPhone's own player has no HTTP status, so every network failure counts.
      if (
        f.kind === "network" &&
        s.info.converted &&
        s.restarts < RESTART_DELAYS.length
      ) {
        const generation = s.generation
        window.setTimeout(
          () => {
            if (generation === s.generation) replay()
          },
          s.firstFrame ? RESTART_DELAYS[s.restarts++] : (s.restarts++, 0)
        )
        return
      }
      // An expired or unknown proxy link: get a fresh one, once.
      if (
        f.kind === "network" &&
        (f.status === 410 || f.status === 404) &&
        !s.refreshedToken
      ) {
        s.refreshedToken = true
        replay()
        return
      }
      // Nothing played yet: ask once more (the server may have found the stream is raw MPEG-TS, or in codecs this
      // browser can't decode, and converts it from now on: 409).
      if (f.kind === "network" && !s.firstFrame && !s.reasked) {
        s.reasked = true
        replay()
        return
      }
      // It played, then stopped: start again a few times, with fresh play info (a recording may have started on the
      // channel: the relay answers 409 and it plays from the recording's conversion now).
      if (
        f.kind === "network" &&
        s.firstFrame &&
        s.restarts < RESTART_DELAYS.length
      ) {
        const generation = s.generation
        window.setTimeout(() => {
          if (generation === s.generation) replay()
        }, RESTART_DELAYS[s.restarts++])
        return
      }
      s.attempts.push(`${kind}: ${describe(f)}`)
      setFailure({
        message:
          f.kind === "parse"
            ? "This channel's stream couldn't be read."
            : f.kind === "media"
              ? "This browser can't decode this channel's stream."
              : s.firstFrame
                ? "The stream stopped."
                : "The channel couldn't be loaded.",
        details: [...s.attempts, browserSupport()],
      })
    }
  })

  // ---- Element events --------------------------------------------------------------------------------------------

  useEffect(() => {
    const v = videoRef.current
    if (!v) return
    const s = visit.current
    const onPlaying = () => {
      setPlaying(true)
      setWaiting(false)
      setNeedsTap(false)
      settle() // the controls shown while tuning go away
      if (s.firstFrame) return
      s.firstFrame = true
      window.clearTimeout(s.startTimer)
    }
    const offs = [
      ["playing", onPlaying],
      ["pause", () => setPlaying(false)],
      ["waiting", () => setWaiting(true)],
      ["canplay", () => setWaiting(false)],
      [
        "ended",
        () => {
          if (!v.loop) setEnded(true)
        },
      ],
      [
        "timeupdate",
        () => {
          updateWindow()
          const edge = engineRef.current?.liveEdge()
          const margin = visit.current.rewindable ? 3 : BEHIND_SECONDS
          setBehind(edge != null && edge - v.currentTime > margin)
        },
      ],
    ].map(([name, fn]) => {
      v.addEventListener(name as string, fn as EventListener)
      return () => v.removeEventListener(name as string, fn as EventListener)
    })
    return () => offs.forEach((off) => off())
  }, [settle, updateWindow])

  // While paused the window moves on without timeupdate events.
  useEffect(() => {
    if (playing) return
    const timer = window.setInterval(updateWindow, 1000)
    return () => window.clearInterval(timer)
  })

  // A slate loops; look again every minute for the broadcast to start.
  useEffect(() => {
    const s = visit.current
    if (!slate) return
    s.slateTimer = window.setInterval(() => {
      if (document.visibilityState === "visible" && s.url)
        engineRef.current?.load(s.url)
    }, SLATE_RECHECK)
    return () => window.clearInterval(s.slateTimer)
  }, [slate])

  // The programme's progress moves on.
  useEffect(() => {
    const timer = window.setInterval(() => setClock(Date.now()), 15_000)
    return () => window.clearInterval(timer)
  }, [])

  useEffect(() => {
    const onChange = () => setFullscreen(!!document.fullscreenElement)
    document.addEventListener("fullscreenchange", onChange)
    return () => document.removeEventListener("fullscreenchange", onChange)
  }, [])

  // ---- Actions -----------------------------------------------------------------------------------------------------

  const tune = (id: string) => {
    if (id === channelId) return
    void navigate({
      to: "/live/$channelId",
      params: { channelId: id },
      search: { group },
      replace: true,
    })
  }
  const zap = (step: number) => {
    if (channels.length === 0) return
    const from = index < 0 ? 0 : index
    tune(channels[(from + step + channels.length) % channels.length].id)
  }
  const back = () => {
    if (router.history.canGoBack()) router.history.back()
    else void navigate({ to: "/live-tv" })
  }
  /** Within the window: never before its start (gone from the server), never past live. */
  const seekTo = (time: number) => {
    const v = videoRef.current
    const w = engineRef.current?.window()
    if (!v || !w) return
    v.currentTime = Math.min(w.end - 1, Math.max(w.start + 1, time))
    updateWindow()
  }
  const seekBy = (seconds: number) => {
    const v = videoRef.current
    if (v && win) seekTo(v.currentTime + seconds)
  }
  const togglePlay = () => {
    const v = videoRef.current
    if (!v) return
    if (v.paused) {
      // Paused longer than the window: carry on from its oldest moment (hls.js would jump to live).
      const w = engineRef.current?.window()
      if (w && v.currentTime < w.start) v.currentTime = w.start + 6
      playVideo()
    } else v.pause()
  }
  const goLive = () => {
    const v = videoRef.current
    const edge = engineRef.current?.liveEdge()
    if (v && edge != null) v.currentTime = edge
    playVideo()
  }
  const toggleFullscreen = () => toggleFullscreenOf(videoRef.current)
  const chooseText = (key: string | null) => {
    setTextKey(key)
    engineRef.current?.setText(key)
    store("stroopwafelcast.live.subtitles", key ? "on" : "off")
  }
  const chooseAudio = (id: number) => {
    setAudioId(id)
    engineRef.current?.setAudio(id)
  }
  const openGuide = (open: boolean) => {
    setGuideOpen(open)
    if (open) setHighlight(Math.max(0, index))
  }

  // Typed digits tune to that number once typing stops.
  useEffect(() => {
    if (!digits) return
    const timer = window.setTimeout(() => {
      const match = all.find((c) => c.number === digits)
      if (match) tune(match.id)
      setDigits("")
    }, DIGIT_WAIT)
    return () => window.clearTimeout(timer)
  })

  const visible =
    shown || !playing || menus > 0 || needsTap || guideOpen || ended

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      // In TV mode B (Escape) on the seek bar is still the player's (the bar is a slider, whose keys it leaves alone).
      const onSeekBar =
        tv &&
        e.key === "Escape" &&
        document.activeElement?.getAttribute("role") === "slider"
      if (ignoresKey(e) && !onSeekBar) return
      const key = e.key
      if (guideOpen) {
        if (key === "ArrowUp" || key === "ArrowDown") {
          const step = key === "ArrowUp" ? -1 : 1
          setHighlight(
            (h) => (h + step + channels.length) % Math.max(1, channels.length)
          )
          e.preventDefault()
          return
        }
        if (key === "Enter" && channels[highlight]) {
          tune(channels[highlight].id)
          setGuideOpen(false)
          e.preventDefault()
          return
        }
        if (key === "Escape") {
          setGuideOpen(false)
          e.preventDefault()
          return
        }
      }
      // TV mode: with the controls up, the D-pad moves between them; A brings them up with Play focused; B hides
      // them, or leaves. ↑/↓ and LB/RB zap and ←/→ seek as on a keyboard.
      if (tv) {
        const inControls =
          visible && !!document.activeElement?.closest("[data-player-controls]")
        if (key.startsWith("Arrow") && inControls) {
          show()
          return
        }
        if (key === "Escape") {
          e.preventDefault()
          if (shown && playing) setShown(false)
          else back()
          return
        }
        if (key === "Enter" && !inControls) {
          e.preventDefault()
          show()
          requestAnimationFrame(() =>
            document.querySelector<HTMLElement>("[data-player-play]")?.focus()
          )
          return
        }
      }
      const handled = (() => {
        switch (key.length === 1 ? key.toLowerCase() : key) {
          case " ":
          case "k":
            togglePlay()
            return true
          case "f":
            toggleFullscreen()
            return true
          case "m":
            setMuted((m) => !m)
            return true
          case "g":
            openGuide(!guideOpen)
            return true
          case "c":
            if (texts.length === 0) return false
            chooseText(textKey ? null : texts[0].key)
            return true
          case "ArrowUp":
          case "PageUp":
          case "ChannelUp":
            zap(1)
            return true
          case "ArrowDown":
          case "PageDown":
          case "ChannelDown":
            zap(-1)
            return true
          case "ArrowLeft":
          case "j":
            if (!win) return false
            seekBy(-10)
            return true
          case "ArrowRight":
          case "l":
            if (!win) return false
            seekBy(10)
            return true
          case "+":
            louder(0.1)
            return true
          case "-":
            louder(-0.1)
            return true
          default:
            if (/^[0-9]$/.test(key)) {
              setDigits((d) => (d + key).slice(0, 4))
              return true
            }
            return false
        }
      })()
      if (handled) {
        e.preventDefault()
        show()
      }
    }
    window.addEventListener("keydown", onKey)
    return () => window.removeEventListener("keydown", onKey)
  })

  // Lock screen and headset buttons: previous/next change channel.
  useEffect(() => {
    if (!("mediaSession" in navigator) || !channel) return
    navigator.mediaSession.metadata = new MediaMetadata({
      title: channel.now?.title ?? channel.name,
      artist: channel.name,
      artwork: channel.logo
        ? [
            {
              src: imageUrl(channel.logo, 240),
              sizes: "240x240",
              type: "image/webp",
            },
          ]
        : [],
    })
    const actions: [MediaSessionAction, MediaSessionActionHandler][] = [
      ["play", () => playVideo()],
      ["pause", () => videoRef.current?.pause()],
      ["previoustrack", () => zap(-1)],
      ["nexttrack", () => zap(1)],
    ]
    for (const [action, handler] of actions) {
      try {
        navigator.mediaSession.setActionHandler(action, handler)
      } catch {
        // Not supported here.
      }
    }
    return () => {
      for (const [action] of actions) {
        try {
          navigator.mediaSession.setActionHandler(action, null)
        } catch {
          // ignore
        }
      }
    }
  })

  // ---- Render ------------------------------------------------------------------------------------------------------

  // Hidden controls give the focus back (TV mode), so the next press is the picture's again.
  useEffect(() => {
    if (!tv || visible) return
    const active = document.activeElement
    if (
      active instanceof HTMLElement &&
      active.closest("[data-player-controls]")
    )
      active.blur()
  }, [tv, visible])
  const menuOpen = (open: boolean) =>
    setMenus((n) => Math.max(0, n + (open ? 1 : -1)))
  const now = channel?.now
  const progress = now ? programmeProgress(now, clock) : null
  const taps = usePlayerTaps({
    visible,
    playing,
    show,
    hide: () => setShown(false),
    togglePlay,
    toggleFullscreen,
  })

  return (
    <div
      data-testid="live-player"
      className={cn(
        "dark fixed inset-0 bg-black text-white select-none",
        !visible && "cursor-none"
      )}
      {...taps.root}
    >
      <video
        ref={videoRef}
        data-engine={engineKind ?? undefined}
        data-channel={channelId}
        playsInline
        className="absolute inset-0 size-full object-contain"
        {...taps.picture}
      />

      <SubtitleOverlay
        cues={cues}
        videoRef={videoRef}
        offset={0}
        lifted={visible}
        liftedClass="bottom-36"
      />

      {adBreak && !!breaks?.length && !failure && (
        // On the picture, not in the controls: it's what the filler means, so it stays while the controls hide.
        <div
          className="pointer-events-none absolute top-[max(0.75rem,env(safe-area-inset-top))] right-3 rounded bg-black/70 px-2 py-0.5 text-xs font-medium text-white/85"
          data-testid="live-ad-break"
        >
          Ad break
        </div>
      )}
      {(waiting || needsTap) && !failure && !ended && (
        <div className="pointer-events-none absolute inset-0 flex items-center justify-center">
          {needsTap ? (
            <button
              type="button"
              aria-label="Play"
              data-testid="tap-to-play"
              className="pointer-events-auto flex size-16 items-center justify-center rounded-full bg-black/60 ring-1 ring-white/20 hover:bg-black/75"
              onClick={togglePlay}
            >
              <Icon icon={PlayIcon} className="size-8" />
            </button>
          ) : (
            <Spinner className="size-8" />
          )}
        </div>
      )}

      {ended && !failure && (
        <div className="absolute inset-0 flex flex-col items-center justify-center gap-3">
          <p className="text-sm">The broadcast ended.</p>
          <Button
            variant="secondary"
            size="lg"
            onClick={() => {
              setEnded(false)
              start()
            }}
          >
            Watch again
          </Button>
        </div>
      )}

      {digits && (
        <div
          data-testid="live-digits"
          className="absolute top-4 right-6 text-4xl font-semibold tabular-nums [text-shadow:0_0_6px_#000]"
        >
          {digits}
        </div>
      )}

      <div
        className={cn(
          "absolute inset-x-0 top-0 flex items-center gap-2 bg-linear-to-b from-black/75 to-transparent pt-[max(0.75rem,env(safe-area-inset-top))] pr-[max(0.75rem,env(safe-area-inset-right))] pb-10 pl-[max(0.75rem,env(safe-area-inset-left))]",
          !visible && "invisible"
        )}
        data-player-controls
      >
        <Button variant="ghost" size="icon-lg" aria-label="Back" onClick={back}>
          <Icon icon={BackIcon} />
        </Button>
        {channel && (
          <>
            <ChannelLogo channel={channel} className="h-7 w-12" />
            <span className="text-xs text-white/70 tabular-nums">
              {channel.number}
            </span>
            <h1
              className="truncate text-sm font-medium"
              data-testid="live-channel-name"
            >
              {channel.name}
            </h1>
            {signal && info?.channel.id === channel.id && (
              <SignalBars level={signal} className="text-white" />
            )}
            <FavoriteButton
              size="icon-lg"
              favorite={!!all.find((c) => c.id === channel.id)?.favorite}
              name={channel.name}
              onToggle={() =>
                favorite.mutate({
                  id: channel.id,
                  favorite: !all.find((c) => c.id === channel.id)?.favorite,
                })
              }
            />
            {now && channel.kind !== "Unsupported" && (
              <RecordButton
                programme={now}
                channelId={channel.id}
                size="icon"
                iconOnly
                className="bg-transparent text-white hover:bg-white/15 aria-pressed:bg-white/15"
              />
            )}
          </>
        )}
      </div>

      <div
        className={cn(
          "absolute inset-x-0 bottom-0 flex flex-col gap-1.5 bg-linear-to-t from-black/85 to-transparent pt-16 pr-[max(1rem,env(safe-area-inset-right))] pb-[max(0.75rem,env(safe-area-inset-bottom))] pl-[max(1rem,env(safe-area-inset-left))]",
          !visible && "invisible"
        )}
        data-player-controls
      >
        <div className="flex min-w-0 flex-col gap-1">
          <div className="flex min-w-0 items-baseline gap-2">
            <p className="truncate text-sm font-medium" data-testid="live-now">
              {now?.title ??
                (channel?.hasGuide === false
                  ? "No guide for this channel"
                  : "")}
            </p>
            {now && (
              <span className="shrink-0 text-xs text-white/70 tabular-nums">
                {formatTimeOfDay(now.start)} – {formatTimeOfDay(now.end)}
              </span>
            )}
          </div>
          {progress !== null && (
            <div className="h-1 overflow-hidden rounded-full bg-white/20">
              <div
                className="h-full bg-white"
                style={{ width: `${progress * 100}%` }}
              />
            </div>
          )}
          {channel?.next && (
            <p className="truncate text-xs text-white/60">
              Next {formatTimeOfDay(channel.next.start)} · {channel.next.title}
            </p>
          )}
        </div>
        {win && !slate && (
          <SeekBar
            position={win.now - win.start}
            duration={win.end - win.start}
            buffered={win.buffered - win.start}
            onSeek={(t) => seekTo(win.start + t)}
            label={(t) => behindLabel(win.live - win.start - t)}
            valueText={(t) => behindLabel(win.live - win.start - t)}
          />
        )}
        <div className="flex items-center gap-1">
          <Button
            variant="ghost"
            size="icon-lg"
            aria-label={playing ? "Pause" : "Play"}
            onClick={togglePlay}
            data-player-play
          >
            <Icon icon={playing ? PauseIcon : PlayIcon} />
          </Button>
          {win && !slate && (
            <>
              <Button
                variant="ghost"
                size="icon-lg"
                aria-label="Back 10 seconds"
                onClick={() => seekBy(-10)}
              >
                <Icon icon={Back10Icon} />
              </Button>
              <Button
                variant="ghost"
                size="icon-lg"
                aria-label="Forward 10 seconds"
                disabled={!behind}
                onClick={() => seekBy(10)}
              >
                <Icon icon={Forward10Icon} />
              </Button>
            </>
          )}
          {slate ? (
            <span
              className="px-2 text-xs text-white/70"
              data-testid="live-not-live"
            >
              Not live
            </span>
          ) : (
            <Button
              variant="ghost"
              size="lg"
              aria-label="Go live"
              data-testid="live-edge"
              disabled={!behind}
              onClick={goLive}
              className="gap-1.5 px-2 disabled:opacity-100"
            >
              <span
                className={cn(
                  "size-2 rounded-full",
                  behind ? "bg-white/50" : "bg-red-500"
                )}
              />
              <span className="text-xs font-semibold">LIVE</span>
            </Button>
          )}
          {win && behind && !slate && (
            <span
              className="text-xs text-white/70 tabular-nums"
              data-testid="live-behind"
            >
              {behindLabel(win.live - win.now)}
            </span>
          )}
          <VolumeControl
            volume={volume}
            muted={muted}
            setVolume={setVolume}
            setMuted={setMuted}
          />
          <div className="ml-auto flex items-center gap-1">
            <Button
              variant="ghost"
              size="icon-lg"
              aria-label="Previous channel"
              onClick={() => zap(-1)}
            >
              <Icon icon={ArrowDownIcon} />
            </Button>
            <Button
              variant="ghost"
              size="icon-lg"
              aria-label="Next channel"
              onClick={() => zap(1)}
            >
              <Icon icon={ArrowUpIcon} />
            </Button>
            <Button
              variant="ghost"
              size="icon-lg"
              aria-label="Guide"
              className={guideOpen ? "text-primary" : undefined}
              onClick={() => openGuide(!guideOpen)}
            >
              <Icon icon={GuideIcon} />
            </Button>
            {texts.length > 0 && (
              <DropdownMenu onOpenChange={menuOpen}>
                <DropdownMenuTrigger
                  render={
                    <Button
                      variant="ghost"
                      size="icon-lg"
                      aria-label="Subtitles"
                      className={textKey ? "text-primary" : undefined}
                    />
                  }
                >
                  <Icon icon={SubtitleIcon} />
                </DropdownMenuTrigger>
                <DropdownMenuContent
                  align="end"
                  side="top"
                  className="max-h-80 w-56"
                >
                  <DropdownMenuGroup>
                    <DropdownMenuLabel>Subtitles</DropdownMenuLabel>
                    <DropdownMenuRadioGroup
                      value={textKey ?? "off"}
                      onValueChange={(v) =>
                        chooseText(v === "off" ? null : (v as string))
                      }
                    >
                      <DropdownMenuRadioItem closeOnClick value="off">
                        Off
                      </DropdownMenuRadioItem>
                      {texts.map((t) => (
                        <DropdownMenuRadioItem
                          closeOnClick
                          key={t.key}
                          value={t.key}
                        >
                          <span className="truncate">{t.label}</span>
                        </DropdownMenuRadioItem>
                      ))}
                    </DropdownMenuRadioGroup>
                  </DropdownMenuGroup>
                </DropdownMenuContent>
              </DropdownMenu>
            )}
            {audio.length > 1 && (
              <DropdownMenu onOpenChange={menuOpen}>
                <DropdownMenuTrigger
                  render={
                    <Button variant="ghost" size="icon-lg" aria-label="Audio" />
                  }
                >
                  <Icon icon={AudioTrackIcon} />
                </DropdownMenuTrigger>
                <DropdownMenuContent
                  align="end"
                  side="top"
                  className="max-h-80 w-56"
                >
                  <DropdownMenuGroup>
                    <DropdownMenuLabel>Audio</DropdownMenuLabel>
                    <DropdownMenuRadioGroup
                      value={String(audioId)}
                      onValueChange={(v) => chooseAudio(Number(v))}
                    >
                      {audio.map((a) => (
                        <DropdownMenuRadioItem
                          closeOnClick
                          key={a.id}
                          value={String(a.id)}
                        >
                          <span className="truncate">{a.label}</span>
                        </DropdownMenuRadioItem>
                      ))}
                    </DropdownMenuRadioGroup>
                  </DropdownMenuGroup>
                </DropdownMenuContent>
              </DropdownMenu>
            )}
            {/* The TV layout is always full screen (TvInput). */}
            <Button
              variant="ghost"
              size="icon-lg"
              aria-label={fullscreen ? "Exit full screen" : "Full screen"}
              onClick={toggleFullscreen}
              className="tv:hidden"
            >
              <Icon icon={fullscreen ? ExitFullScreenIcon : FullScreenIcon} />
            </Button>
          </div>
        </div>
      </div>

      {guideOpen && (
        <MiniGuide
          channels={channels}
          currentId={channelId}
          highlight={highlight}
          clock={clock}
          onHighlight={setHighlight}
          onPick={(id) => {
            tune(id)
            setGuideOpen(false)
          }}
          onClose={() => setGuideOpen(false)}
        />
      )}

      {failure && (
        <div className="absolute inset-0 z-10">
          <Failure
            message={failure.message}
            details={failure.details}
            onBack={back}
            onRetry={() => {
              setFailure(null)
              setAttempt((a) => a + 1)
            }}
            retryLabel="Try again"
          />
        </div>
      )}
    </div>
  )
}
