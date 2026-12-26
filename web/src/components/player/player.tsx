import { useActivityReport } from "@/components/activity/use-activity-report"
import { useCallback, useEffect, useMemo, useRef, useState } from "react"
import { useQuery, useQueryClient } from "@tanstack/react-query"
import { useNavigate, useRouter } from "@tanstack/react-router"
import { fetchClient } from "@/api/client"
import { playbackQuery, segmentsQuery, trickplayQuery } from "@/api/queries"
import { Icon } from "@/components/icon"
import { problemMessage } from "@/components/metadata/use-refresh-item"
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
import { devReport } from "@/lib/dev-media-report"
import { episodeLabel, formatClock, secondsToTicks } from "@/lib/format"
import {
  AngleIcon,
  AudioTrackIcon,
  Back10Icon,
  ListIcon,
  BackIcon,
  DiscIcon,
  ExitFullScreenIcon,
  Forward10Icon,
  FullScreenIcon,
  VersionIcon,
  NextIcon,
  PauseIcon,
  PlayIcon,
  SubtitleIcon,
} from "@/lib/icons"
import { imageUrl } from "@/lib/images"
import { cn } from "@/lib/utils"
import { useTv } from "@/lib/tv/tv-mode"
import { HOLD_EVENT } from "@/lib/tv/commands"
import {
  browserSupport,
  Failure,
  ignoresKey,
  mediaError,
  Screen,
  store,
  stored,
  SubtitleOverlay,
  useAutoHide,
  usePlayerTaps,
  useVolume,
  VolumeControl,
} from "./chrome"
import {
  autoBox,
  isHdr,
  planFor,
  qualityChoices,
  videoName,
  type Method,
  type PlaybackInfo,
  type Quality,
} from "./plan"
import {
  autoTimeScale,
  Bandwidth,
  bufferedAhead,
  DroppedFrames,
  FULL_AHEAD,
  higherLevel,
  ladder,
  lowerLevel,
  needsSpeedTest,
  readRemembered,
  REMEMBER_AFTER,
  rememberedText,
  SAFETY,
  speedText,
  startLevel,
  tooSlow,
  upHold,
} from "./auto-quality"
import { QualityMenu } from "./quality-menu"
import { SpeedMenu, stepRate } from "./speed-menu"
import {
  chapterAt,
  chapterTitle,
  nextChapter,
  previousChapter,
} from "./chapters"
import { SeekBar } from "./seek-bar"
import {
  systemFullscreen,
  toggleFullscreen as toggleFullscreenOf,
  useNativeFullscreenTracks,
} from "./native-fullscreen"
import {
  canFeed,
  createFeed,
  feedKind,
  StreamError,
  isBuffered,
  type Feed,
} from "./stream-feed"
import { measureSpeed } from "./speed-test"
import { PictureSubtitles } from "./picture-subtitles"
import {
  choiceOf,
  drawnHere,
  startSubtitle,
  type SubtitleChoice,
} from "./subtitle-choice"
import { FilePictureSubtitles } from "./file-picture-subtitles"
import { parseVtt, type Cue } from "./subtitles"
import { SkipIntro } from "./skip-intro"
import { UpNext } from "./up-next"
import { useProgress } from "./use-progress"
import { sheetsMade, sheetUrl, tileAt } from "./trickplay"
import { useFrameRect } from "./use-frame-rect"

/** The plan's methods as Activity names them. */
const ACTIVITY_METHOD: Record<
  string,
  "Direct" | "Remux" | "Audio" | "Transcode"
> = {
  direct: "Direct",
  remux: "Remux",
  audio: "Audio",
  transcode: "Transcode",
}

/**
 * One per player: the server keeps one stream per session (a seek replaces it). Not randomUUID, which browsers have
 * only on HTTPS and localhost.
 */
const newSession = () =>
  Array.from(crypto.getRandomValues(new Uint8Array(16)), (b) =>
    b.toString(16).padStart(2, "0")
  ).join("")
const STALL_AFTER = 15_000
const NO_CUES: Cue[] = []
/** A converted stream paused this long restarts on play: the server ends an ffmpeg that can't write for 10 minutes. */
const LONG_PAUSE = 9 * 60_000
/** A transcode is let go of after 3 minutes paused (it holds a GPU session and video memory); restarting is quick. */
const TRANSCODE_LONG_PAUSE = 2.5 * 60_000
/** Every transcode is H.264 High (level 5.1 covers 4K): one codec string, so changing quality keeps the media source. */
const TRANSCODE_VIDEO = "avc1.640033"
/** Seeks outside the buffer this close together (ms) become one new stream. */
const SEEK_MERGE = 400

const QUALITIES: Quality[] = ["auto", "1440", "1080", "720", "480"]
/** After Auto changes size, the new stream gets this long before Auto judges it. */
const SWITCH_SETTLE = 10_000
/** Auto's next stream follows the buffer when at least this much is buffered ahead (else it restarts at the playhead). */
const SPLICE_AHEAD = 1.5
/** Auto climbs only after the buffer has been full this long. */
const FULL_FOR = 10_000

/** How often the measured speed is stored for this device's next film. */
const REMEMBER_EVERY = 10_000
/** This device's last measured download speed per network (`{ [network]: { bps, at } }`, see readRemembered). */
const SPEED_KEY = "stroopwafelcast.speeds"
/** Phase 3 kept one speed per device, which said nothing about where the device was: dropped on the next write. */
const OLD_SPEED_KEY = "stroopwafelcast.speed"
/** The spinner says it's testing the connection once the test has taken this long. */
const CHECKING_AFTER = 500

/**
 * The size Auto chose and why: the connection couldn't keep up (`speed`: what it measured then), the speed test before
 * the film said the original wouldn't fit (`speed`: what it measured), so did this device's last measured speed on
 * this network (when the test couldn't run; `speed`: that one), or the device dropped frames at `from`.
 */
type Lowered = {
  quality: Exclude<Quality, "auto">
  speed: number | null
  reason: "connection" | "measured" | "remembered" | "frames"
  from?: Quality
}

const savedQuality = (): Quality => {
  const saved = stored("stroopwafelcast.quality", "auto") as Quality
  return QUALITIES.includes(saved) ? saved : "auto"
}

/** Auto's box (the screen) as [width, height], for the ladder. */
const screenBox = () =>
  autoBox().split("x").map(Number) as unknown as readonly [number, number]

/** Stores this device's speed on `network`, for where its next film starts there. */
function rememberSpeed(network: string, bps: number) {
  store(
    SPEED_KEY,
    rememberedText(stored(SPEED_KEY, ""), network, bps, Date.now())
  )
  try {
    localStorage.removeItem(OLD_SPEED_KEY)
  } catch {
    // Private mode: nothing was stored either.
  }
}

/**
 * Where a film starts on Auto (see auto-quality.ts): the original, unless the speed says it won't fit. The speed is
 * this device's last one on this network when that says the original fits; otherwise (none, over a week old, or it
 * says lower) a speed test measures it now (speed-test.ts) and it's remembered for the next film. When the test
 * can't run, the remembered speed decides as before. Null: the original (or a size picked in the menu, which is fixed).
 */
async function startOf(
  info: PlaybackInfo,
  rate: number,
  signal: AbortSignal
): Promise<Lowered | null> {
  if (savedQuality() !== "auto") return null
  const levels = ladder(info, undefined, screenBox())
  const remembered = readRemembered(
    stored(SPEED_KEY, ""),
    info.network,
    Date.now()
  )
  let speed = remembered
  let reason: Lowered["reason"] = "remembered"
  if (needsSpeedTest(levels, remembered)) {
    // At 2× the film needs twice its bitrate.
    const measured = await measureSpeed({
      need: (levels[0].bitrate * rate) / SAFETY,
      signal,
    })
    if (measured !== null) {
      rememberSpeed(info.network, measured)
      speed = measured
      reason = "measured"
    }
  }
  const level = startLevel(levels, speed === null ? null : speed / rate)
  if (!level || level.quality === "auto") return null
  return { quality: level.quality, speed, reason }
}

/** Shows `true` once `on` has been true for `ms` (the spinner's "Checking the connection…"). */
function useAfter(on: boolean, ms: number) {
  const [after, setAfter] = useState(false)
  useEffect(() => {
    if (!on) return
    const timer = setTimeout(() => setAfter(true), ms)
    return () => {
      clearTimeout(timer)
      setAfter(false)
    }
  }, [on, ms])
  return after
}

/**
 * Where a DVD title's own subtitles start: the disc's choice when they're on, else the viewer's language (as for
 * films), else the disc's stream with only its forced lines (as a DVD player shows them with subtitles off).
 */
function discSubtitleStart(
  info: PlaybackInfo,
  chosen: { stream: number; shown: boolean } | null | undefined
): { stream: number; forcedOnly: boolean } | null {
  const tracks = info.subtitles.filter((t) => t.discStream != null)
  if (tracks.length === 0) return null
  const has = (n: number) => tracks.some((t) => t.discStream === n)
  if (chosen && chosen.shown && has(chosen.stream))
    return { stream: chosen.stream, forcedOnly: false }
  const preferred = stored("stroopwafelcast.subtitles", "off")
  const liked =
    preferred === "off"
      ? undefined
      : tracks.find((t) => t.language === preferred && !t.forced)
  if (liked?.discStream != null)
    return { stream: liked.discStream, forcedOnly: false }
  if (chosen && has(chosen.stream))
    return { stream: chosen.stream, forcedOnly: true }
  return null
}

/**
 * A DVD title played from the disc's menu (`/disc/$itemId`): the disc decides what happens at its end, on Back and
 * from the Disc menu button. Times are seconds into the title.
 */
export type DiscPlayback = {
  /** The title's program chain ("1:1"). */
  title: string
  /** The audio track to start with (its index in the playback info), as the disc's player chose. */
  audio: number | null
  /** The angle its angle blocks start at, as the disc's player chose (SPRM 3). */
  angle?: number
  /** The disc's subtitles (SPRM 2): its logical stream, and whether they're on (off: only its forced lines show). */
  subtitle?: { stream: number; shown: boolean } | null
  /** The main title keeps the film's resume point; other titles report nothing. */
  reportProgress: boolean
  /** The viewer picked another audio track (its index in the playback info), subtitles or angle: the disc keeps it. */
  onTracks?: (tracks: {
    audio: number | null
    angle: number
    subtitle: { stream: number; shown: boolean } | null
  }) => void
  onEnded: () => void
  /** The Disc menu button; left out when the disc's menu can't be shown (the film played instead). */
  onMenu?: (position: number) => void
  onBack: (position: number) => void
}

/** Loads the playback info, decides where Auto starts (after a speed test if needed), then the player for that file. */
export function Player({
  itemId,
  startAt,
  startRate = 1,
  fileId,
  title,
  disc,
}: {
  itemId: string
  startAt: number
  /** The speed it starts at (the previous episode's, passed on in the URL). */
  startRate?: number
  fileId?: string
  /** A Blu-ray's video besides the film ("0:121"). */
  title?: string
  disc?: DiscPlayback
}) {
  const info = useQuery(playbackQuery(itemId, fileId, disc?.title ?? title))
  const fallbackBack = useBack(itemId)
  const back = disc ? () => disc.onBack(startAt) : fallbackBack
  const navigate = useNavigate()
  const data = info.data
  // A DVD opened as a film (Continue Watching, a link): it plays in the disc's page, menu and all.
  const toDisc = !disc && !!data?.disc
  useEffect(() => {
    if (!toDisc) return
    void navigate({
      to: "/disc/$itemId",
      params: { itemId },
      search: {
        ...(startAt > 0 ? { t: startAt } : {}),
        ...(fileId ? { fileId } : {}),
      },
      replace: true,
    })
  }, [toDisc, navigate, itemId, startAt, fileId])
  // Once per film and file: a refetch of the info (after a failure) must not test again or remount the player.
  const start = useQuery({
    queryKey: ["playback-start", itemId, data?.fileId, disc?.title ?? title],
    queryFn: ({ signal }) => startOf(data!, startRate, signal),
    enabled: !!data,
    staleTime: Infinity,
    gcTime: 0,
    retry: false,
  })
  const checking = useAfter(!!data && start.isPending, CHECKING_AFTER)
  if (info.isPending || (data && start.isPending) || toDisc)
    return (
      <Screen>
        <div className="flex flex-col items-center gap-2">
          <Spinner className="size-6 text-white" />
          {checking && (
            <span className="text-xs text-white/70">
              Checking the connection…
            </span>
          )}
        </div>
      </Screen>
    )
  if (!data)
    return (
      <Failure
        message={problemMessage(info.error, "This can't be played.")}
        onBack={back}
      />
    )
  return (
    <PlayerView
      key={`${itemId}:${data.fileId}:${disc?.title ?? title ?? ""}`}
      info={data}
      start={start.data ?? null}
      startAt={startAt}
      startRate={startRate}
      refetch={() => info.refetch()}
      disc={disc}
    />
  )
}

function useBack(itemId: string) {
  const router = useRouter()
  const navigate = useNavigate()
  return () => {
    if (router.history.canGoBack()) router.history.back()
    else void navigate({ to: "/items/$itemId", params: { itemId } })
  }
}

/** `mime` is what a converted stream holds ("video/mp4; codecs=…"), for feeding it through MSE. */
/**
 * `offset` is the clock offset (film time = offset + element time): the keyframe for a stream played through
 * `<video src>`, 0 when fed through MSE (the feed places the stream at `start`, the keyframe, on the film's timeline).
 * `at` is where playback should begin (at or after `start`).
 */
type Stream = {
  method: Method
  offset: number
  start: number
  at: number
  src: string
  n: number
  mime: string
  fed: boolean
  duration: number
  /** Follows what's buffered instead of replacing it (Auto changing size): no seek, no pause. */
  splice?: boolean
  /** A fallback after a failure: always a new media source (the old one may be broken). */
  fresh?: boolean
}

/**
 * The player. Direct play streams the file; remux/audio stream fragmented MP4 made by ffmpeg, where every seek is a
 * new stream from a keyframe (its time becomes the clock's offset). Falls back to the next way to play when one
 * fails, recovers converted streams that stall or end early, and keeps reporting progress.
 */
function PlayerView({
  info,
  start,
  startAt,
  startRate,
  refetch,
  disc,
}: {
  info: PlaybackInfo
  /** Where Auto starts (see startOf): null for the original. */
  start: Lowered | null
  startAt: number
  startRate: number
  refetch: () => Promise<{ isError: boolean; error: unknown }>
  disc?: DiscPlayback
}) {
  const navigate = useNavigate()
  const fallbackBack = useBack(info.itemId)
  const videoRef = useRef<HTMLVideoElement>(null)
  const [sessionId] = useState(newSession)
  const session = useRef(sessionId)
  const counter = useRef(0)
  /** The MSE feed for converted streams; it lives across seeks so the element (and full screen) stays. */
  const feed_ = useRef<Feed | null>(null)

  const [audioIndex, setAudioIndex] = useState<number | null>(
    () =>
      (disc?.audio !== null && info.audio.some((a) => a.index === disc?.audio)
        ? disc!.audio
        : null) ??
      info.audio.find((a) => a.isDefault)?.index ??
      null
  )
  /** A DVD title's angle (1 without angle blocks): the disc's choice, then the viewer's. */
  const angles = info.disc?.angles ?? 1
  const [angle, setAngle] = useState(() =>
    Math.min(angles, Math.max(1, disc?.angle ?? info.disc?.angle ?? 1))
  )
  const [quality, setQuality] = useState<Quality>(savedQuality)
  /**
   * For this film only: Auto plays a smaller size when the connection can't keep up, when the speed before the film
   * started (tested, or remembered for this network) says the original won't fit, or when the device drops frames (see
   * auto-quality.ts).
   */
  const [lowered, setLowered] = useState<Lowered | null>(() =>
    savedQuality() === "auto" ? start : null
  )
  /** What's played: the size picked in the menu, else the one Auto chose, else Auto's own way. */
  const effective: Quality =
    quality === "auto" ? (lowered?.quality ?? "auto") : quality
  /** Download speed, measured from the converted streams' parts. */
  const bandwidth = useRef(new Bandwidth())
  /** Frames the device dropped lately, for Auto (see DroppedFrames). */
  const frames = useRef(new DroppedFrames())
  /**
   * A DVD title's own subtitles: drawn by the player (`discSub`, the disc's forced lines too when they're off), or
   * where full screen is the system's (the iPhone) drawn into the picture by the transcode (`burn`).
   */
  const [drawsIn] = useState(systemFullscreen)
  const [discStart] = useState(() => discSubtitleStart(info, disc?.subtitle))
  /** Where the other subtitles start: the show's choice, else this device's language (a disc keeps its own). */
  const [startTrack] = useState(() =>
    startSubtitle(
      info.subtitles,
      disc ? null : (info.showSubtitles ?? null),
      stored("stroopwafelcast.subtitles", "off"),
      info.audio.find((a) => a.index === audioIndex)?.language,
      drawsIn
    )
  )
  const [discSub, setDiscSub] = useState<{
    stream: number
    forcedOnly: boolean
  } | null>(() => (drawsIn ? null : discStart))
  /**
   * A picture subtitle (PGS, DVD) drawn into the video: only a transcode can show it. The player draws them itself
   * (`pictures`, a newer server) except where full screen is the system's.
   */
  const [burn, setBurn] = useState<string | null>(() =>
    drawsIn && discStart && !discStart.forcedOnly
      ? `dvd:${discStart.stream}`
      : startTrack && !drawnHere(startTrack, drawsIn)
        ? startTrack.key
        : null
  )
  /** What the server said the current transcode is (encoder, output size). */
  const [transcoded, setTranscoded] = useState<{
    encoder: string
    output: string
  } | null>(null)

  const [stream, setStream] = useState<Stream | null>(null)
  const [failure, setFailure] = useState<{
    message: string
    details?: string[]
    retry?: boolean
  } | null>(null)
  const [needsTap, setNeedsTap] = useState(false)
  const [waiting, setWaiting] = useState(true)
  const [playing, setPlaying] = useState(false)
  const [time, setTime] = useState(startAt)
  const [buffered, setBuffered] = useState(0)
  const { volume, setVolume, muted, setMuted, louder } = useVolume(videoRef)
  const {
    shown: controls,
    setShown: setControls,
    show: showControls,
    settle: settleControls,
  } = useAutoHide()
  const [menus, setMenus] = useState(0)
  const [fullscreen, setFullscreen] = useState(false)
  const tv = useTv()
  /** The disc's title playing: a DVD's, or a Blu-ray's video besides the film. Every request of the file names it. */
  const discTitle = disc?.title ?? info.blurayTitle ?? undefined
  // Seek previews (a disc's: the title playing): the thumbnail above the seek bar.
  const trickplay = useQuery(trickplayQuery(info.fileId, discTitle)).data
  const preview = trickplay
    ? {
        at: (t: number) => tileAt(info.fileId, trickplay, t, discTitle),
        sheets: Array.from({ length: sheetsMade(trickplay) }, (_, n) =>
          sheetUrl(info.fileId, trickplay, n, discTitle)
        ),
      }
    : undefined
  // Black bars inside the video go out of view where the window has room for a larger picture (not with subtitles drawn
  // into them by the server).
  const { frame, box, transform } = useFrameRect(
    videoRef,
    burn ? null : (trickplay?.picture ?? null),
    !failure
  )
  // An episode's intro and end credits (chapters named so, else found by the server; asked again until it's done).
  const segments = useQuery({
    ...segmentsQuery(info.fileId),
    enabled: !disc,
  }).data
  const intro = segments?.intro ?? null
  /** Up next is offered: while the end credits roll, or once the episode has ended. */
  const [upNext, setUpNext] = useState<false | "credits" | "ended">(false)
  /** Playback speed: kept for the next episode (in its URL), 1× for anything else. */
  const [rate, setRate] = useState(startRate)

  // Mutable playback state the event handlers read (the video element's events don't re-render).
  const st = useRef({
    /** The last position seen, for when the element is gone (React detaches the ref before effect cleanups). */
    at: startAt,
    /** Where a stream that's being started will begin; until it does, the old element's time means nothing. */
    startingAt: null as number | null,
    offset: 0,
    /** How the current stream reaches the element ("MSE", "ManagedMediaSource", "src"), and what failed so far. */
    via: "src",
    attempts: [] as string[],
    /** A seek we made ourselves; any other (the iPhone's own player) is the user's. */
    expectSeek: null as number | null,
    /** Where this stream started playing; a picture must show up within 2 s of it (see timeupdate). */
    pictureFrom: null as number | null,
    hasPicture: false,
    method: null as Method | null,
    methods: [] as Method[],
    attempt: 0,
    pendingSeek: null as number | null,
    dataArrived: false,
    lastAdvance: 0,
    lastTime: -1,
    pausedAt: 0,
    recoveries: [] as number[],
    seekTarget: null as number | null,
    seekTimer: 0,
    /** When the last seek outside the buffer came in: more of them within SEEK_MERGE become one. */
    seekedAt: -Infinity,
    /** Counts loads: one that a newer load overtook while it looked up its keyframe stops there. */
    loads: 0,
    startTimer: 0,
    /** When a stall began (waiting while playing, not for a seek or a new stream); 0 when there's none. */
    stalledSince: 0,
    /** When Auto last changed size. */
    switchedAt: 0,
    /** How often Auto dropped in this film: each drop doubles the wait before it climbs again. */
    drops: 0,
    /** Since when the buffer has been full (Auto only climbs on a full buffer); 0 when it isn't. */
    fullSince: 0,
    /** The next plan comes from Auto changing size: follow the buffer if it can (see spliceTarget). */
    spliceNext: false,
    /** The level this device dropped frames at: Auto doesn't climb to it or above it again in this film. */
    barred: null as Quality | null,
    /** The playback speed (see `rate`), for the handlers. */
    rate: startRate,
    /** Up next was shown at the end credits (once, until playback goes back before them). */
    creditsShown: false,
  })
  /** Where the end credits start, when they're known: Up next comes up there. */
  const credits = info.nextEpisode ? (segments?.credits?.start ?? null) : null

  /** Where playback is: a pending seek's target, a starting stream's start, else the element's clock. */
  const position = useCallback(() => {
    const s = st.current
    if (s.seekTarget !== null) return s.seekTarget
    if (s.startingAt !== null) return s.startingAt
    const v = videoRef.current
    return v ? s.offset + v.currentTime : s.at
  }, [])
  const progress = useProgress(
    info.itemId,
    position,
    playing,
    info.kind !== "Extra" && !info.blurayTitle && (!disc || disc.reportProgress)
  )
  useActivityReport({
    player: sessionId,
    kind: "Video",
    itemId: info.itemId,
    paused: !playing,
    position: () => secondsToTicks(position()),
    method: () => ACTIVITY_METHOD[st.current.method ?? ""],
  })
  /** Back: to where the player came from, or for a disc title to the disc (which may show its menu). */
  const back = disc ? () => disc.onBack(position()) : fallbackBack
  // The handlers below read the disc's callbacks through a ref (the disc page makes them anew every render).
  const discRef = useRef(disc)
  useEffect(() => {
    discRef.current = disc
  })

  // ---- Loading streams ---------------------------------------------------------------------------

  /** What a converted stream of this method holds ("video/mp4; codecs=…"), for MSE. */
  const mimeFor = useCallback(
    (method: Method) => {
      const audio =
        info.audio.find((a) => a.index === audioIndex) ??
        info.audio.find((a) => a.isDefault)
      const codecs =
        method === "transcode"
          ? [TRANSCODE_VIDEO, audio && "mp4a.40.2"]
          : [
              info.video?.codecString,
              audio && (method === "audio" ? "mp4a.40.2" : audio.codecString),
            ]
      return `video/mp4; codecs="${codecs.filter(Boolean).join(", ")}"`
    },
    [info, audioIndex]
  )

  const load = useCallback(
    async (
      method: Method,
      at: number,
      {
        splice = false,
        fresh = false,
      }: { splice?: boolean; fresh?: boolean } = {}
    ) => {
      const s = st.current
      const mine = ++s.loads
      s.method = method
      // A splice follows what's buffered: the clock, the picture and playback simply go on.
      if (!splice) {
        window.clearTimeout(s.seekTimer)
        s.seekTarget = null
        // Now, not when the new stream is there: the old one's download slows down the keyframe lookup.
        feed_.current?.drop()
        s.startingAt = at
        s.pictureFrom = null
        s.hasPicture = false
        s.dataArrived = false
        s.pendingSeek = null
        s.stalledSince = 0
        setFailure(null)
        setWaiting(true)
      }
      let start = 0
      let src: string
      let mime = info.mime
      if (method === "direct") {
        src = `/api/files/${info.fileId}/stream`
        if (at > 0.5) s.pendingSeek = at
      } else if (method === "transcode") {
        // Re-encoded from exactly `at`: no keyframe to look up.
        start = at
        // Always AAC: a copied track would start at a source keyframe, not exactly at `start`.
        const params = new URLSearchParams({
          video: "transcode",
          start: String(start),
          aac: "true",
          box: autoBox(),
          session: session.current,
        })
        if (effective !== "auto") params.set("quality", effective)
        if (burn) params.set("burn", burn)
        if (audioIndex !== null) params.set("audio", String(audioIndex))
        if (discTitle) params.set("title", discTitle)
        if (discTitle && angle > 1) params.set("angle", String(angle))
        src = `/api/files/${info.fileId}/remux?${params}`
        mime = mimeFor(method)
      } else {
        // A splice's `at` is a keyframe already (see spliceTarget).
        if (splice) start = at
        else if (at > 0.5) {
          const { data } = await fetchClient.GET("/api/files/{id}/keyframe", {
            params: {
              path: { id: info.fileId },
              query: { t: at, title: discTitle },
            },
          })
          if (mine !== s.loads) return
          start = data?.time ?? at
        }
        const params = new URLSearchParams({
          start: String(start),
          aac: String(method === "audio"),
          session: session.current,
        })
        if (audioIndex !== null) params.set("audio", String(audioIndex))
        if (discTitle) params.set("title", discTitle)
        src = `/api/files/${info.fileId}/remux?${params}`
        mime = mimeFor(method)
      }
      const fed = method !== "direct" && canFeed(mime)
      const offset = fed || method === "direct" ? 0 : start
      if (!splice) {
        s.offset = offset
        setTime(Math.max(at, start))
      }
      setStream({
        method,
        offset,
        start,
        at: Math.max(at, start),
        src,
        mime,
        fed,
        duration: info.duration,
        n: ++counter.current,
        splice,
        fresh,
      })
    },
    [info, audioIndex, effective, burn, mimeFor, discTitle, angle]
  )

  /**
   * Where Auto's next stream can follow the current one without a pause: at the end of what's buffered (a transcode
   * starts exactly there; a copy at the keyframe before it, at least 2 s ahead of the playhead, so its overlap only
   * replaces frames that haven't played). The method is the plan's first that goes through MSE (a file that plays
   * directly is copied instead, so it can follow). Null when it can't: too little buffered, nothing fed through MSE,
   * or another codec this browser can't switch to in the same media source.
   */
  const spliceTarget = useCallback(
    async (methods: Method[]) => {
      const v = videoRef.current
      const feed = feed_.current
      if (!v || v.error || !feed || st.current.method === "direct") return null
      // A seek is on its way: what's buffered is about to go.
      if (st.current.startingAt !== null || st.current.seekTarget !== null)
        return null
      const method = methods.find((m) => m !== "direct")
      if (!method) return null
      const mime = mimeFor(method)
      if (!canFeed(mime) || (mime !== feed.mime && !feed.canChangeType))
        return null
      const ahead = bufferedAhead(v)
      if (ahead < SPLICE_AHEAD) return null
      const end = v.currentTime + ahead
      if (method === "transcode") return { method, at: end }
      const { data } = await fetchClient.GET("/api/files/{id}/keyframe", {
        params: {
          path: { id: info.fileId },
          query: { t: end, title: discTitle },
        },
      })
      if (st.current.startingAt !== null || st.current.seekTarget !== null)
        return null // someone seeked meanwhile
      if (data === undefined || data.time < v.currentTime + 2) return null
      return { method, at: data.time }
    },
    [info, mimeFor, discTitle]
  )

  /** The current way failed before playing: try the next one, or say why nothing works. */
  const next = useCallback(
    async (at: number, why: string) => {
      const s = st.current
      s.attempts.push(`${s.method} (${s.via}): ${why}`)
      devReport("failed", { method: s.method, via: s.via, why })
      // An expired session, a missing file or an offline NAS also look like media errors: ask the server first.
      const fresh = await refetch()
      if (fresh.isError) {
        setFailure({
          message: problemMessage(
            fresh.error,
            "This can't be played right now."
          ),
        })
        return
      }
      if (s.attempt + 1 < s.methods.length) {
        s.attempt++
        void load(s.methods[s.attempt], at, { fresh: true })
      } else
        setFailure({
          message: "This file couldn't be played in this browser.",
          details: [...s.attempts, browserSupport()],
        })
    },
    [load, refetch]
  )

  /** A converted stream died after playing (cut off, stalled, paused too long): start again where it was. */
  const recover = useCallback(() => {
    const s = st.current
    const now = Date.now()
    s.recoveries = s.recoveries.filter((t) => now - t < 60_000)
    if (s.recoveries.length >= 3) {
      setFailure({
        message: "The stream keeps stopping. Try again in a moment.",
      })
      return
    }
    s.recoveries.push(now)
    void load(s.method ?? "audio", position())
  }, [load, position])

  // The plan: once at the start, again when another audio track, quality or picture subtitle is picked.
  const first = useRef(true)
  useEffect(() => {
    let cancelled = false
    void planFor(info, audioIndex, { quality: effective, burn }).then(
      async (plan) => {
        if (cancelled) return
        const s = st.current
        const splice = s.spliceNext
        s.spliceNext = false
        s.methods = plan.methods
        s.attempt = 0
        s.attempts = []
        if (plan.methods.length === 0) {
          setFailure({
            message: plan.reason ?? "This file can't be played here.",
            retry: true,
          })
          return
        }
        // Auto changed size: follow what's buffered when it can, so there's no pause.
        const target = splice ? await spliceTarget(plan.methods) : null
        if (cancelled) return
        if (target) {
          s.attempt = plan.methods.indexOf(target.method)
          void load(target.method, target.at, { splice: true })
          return
        }
        const at = first.current ? startAt : position()
        first.current = false
        void load(plan.methods[0], at)
      }
    )
    return () => {
      cancelled = true
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps -- re-plan only when the file, track, angle or quality changes
  }, [info, audioIndex, effective, burn, angle])

  // A disc keeps what the viewer picks (its menus and Resume see it).
  const tracksTold = useRef(false)
  const burnStream = burn?.startsWith("dvd:") ? Number(burn.slice(4)) : null
  const shownStream =
    burnStream ?? (discSub?.forcedOnly ? null : discSub?.stream)
  const subtitleStream = shownStream ?? discSub?.stream ?? null
  useEffect(() => {
    if (!tracksTold.current) {
      tracksTold.current = true // the disc's own choice: nothing to tell
      return
    }
    discRef.current?.onTracks?.({
      audio: audioIndex,
      angle,
      subtitle:
        subtitleStream === null
          ? null
          : { stream: subtitleStream, shown: shownStream != null },
    })
  }, [audioIndex, angle, subtitleStream, shownStream])

  // What the element's events and a fed stream share: data started coming in, or the stream failed.
  const handlers = useRef<{
    dataStarted: () => void
    failed: (why: string) => void
    seeked: (t: number) => void
  }>({ dataStarted: () => {}, failed: () => {}, seeked: () => {} })
  useEffect(() => {
    Object.assign(handlers.current, {
      // No first frame within STALL_AFTER of data arriving: try the next way to play.
      dataStarted: () => {
        const s = st.current
        if (s.dataArrived || s.startTimer) return
        s.startTimer = window.setTimeout(() => {
          s.startTimer = 0
          if (!s.dataArrived) void next(position(), "no picture within 15 s")
        }, STALL_AFTER)
      },
      failed: (why: string) => {
        const s = st.current
        if (!s.dataArrived || s.method === "direct") void next(position(), why)
        else recover()
      },
    })
  })

  // Point the element at the new stream, start it, and let go of the old one. Converted streams are fed through MSE
  // where the browser has it (see stream-feed.ts); direct play uses the file's URL and range requests.
  useEffect(() => {
    const v = videoRef.current
    if (!v || !stream) return
    const s = st.current
    let seekTo: number | undefined
    if (stream.fed) {
      s.via = feedKind() ?? "src"
      let feed = feed_.current
      if (feed && stream.splice) {
        // Auto changed size: the new stream follows what's buffered; playback just goes on.
        feed.play(stream.src, stream.start, { splice: true, mime: stream.mime })
        return
      }
      if (
        feed &&
        (feed.mime === stream.mime ||
          (!stream.fresh && !v.error && feed.canChangeType))
      ) {
        // Same media source (a seek, a recovery, another quality or subtitle; another codec through changeType, so the
        // iPhone's full screen stays): the feed jumps there once the old stream's data is gone; the new data follows.
        s.expectSeek = stream.at
        seekTo = stream.at
      } else {
        feed?.stop()
        feed = createFeed(v, stream.mime, {
          duration: stream.duration,
          onResponse: (headers) => {
            const encoder = headers.get("X-StroopwafelCast-Transcode")
            setTranscoded(
              encoder
                ? {
                    encoder,
                    output: headers.get("X-StroopwafelCast-Output") ?? "",
                  }
                : null
            )
          },
          onData: () => handlers.current.dataStarted(),
          onSample: (bytes, seconds) =>
            bandwidth.current.sample(bytes, seconds),
          // A media error on the element has its own event; this is the request or an append failing.
          onError: (e) => {
            // The server is busy (too many transcodes): say so, and let the user try again.
            if (e instanceof StreamError && e.status === 503) {
              setFailure({ message: e.message, retry: true })
              return
            }
            if (!v.error)
              handlers.current.failed(
                e instanceof Error ? e.message : String(e)
              )
          },
        })
        feed_.current = feed
        if (stream.at > 0.5) s.pendingSeek = stream.at // once the new source has its metadata
      }
      feed.play(stream.src, stream.start, { seekTo, mime: stream.mime })
    } else {
      feed_.current?.stop()
      feed_.current = null
      s.via = "src"
      v.src = stream.src
      v.load()
    }
    // The clock is right from here (offset + element time), or once a pending seek is applied, or once the feed has
    // moved the playhead into the new stream (the `seeking` it causes).
    if (s.pendingSeek === null && seekTo === undefined) s.startingAt = null
    v.play().catch((e: DOMException) => {
      if (e.name === "NotAllowedError") setNeedsTap(true)
    })
  }, [stream])
  // Leaving: stop the element so the browser drops the stream (and the server its ffmpeg). The element is taken
  // now, not at cleanup: React has detached the ref by then.
  useEffect(() => {
    const v = videoRef.current
    return () => {
      feed_.current?.stop()
      feed_.current = null
      if (!v) return
      v.pause()
      v.removeAttribute("src")
      v.load()
    }
  }, [])

  // ---- Element events ---------------------------------------------------------------------------

  useEffect(() => {
    const v = videoRef.current
    if (!v) return
    const s = st.current
    const on = (type: string, fn: () => void) => {
      v.addEventListener(type, fn)
      return () => v.removeEventListener(type, fn)
    }
    const offs = [
      on("loadedmetadata", () => {
        // A new source starts at the default rate; Safari may not keep ours.
        if (v.playbackRate !== s.rate) v.playbackRate = s.rate
        if (v.videoWidth > 0) s.hasPicture = true
        if (s.pendingSeek !== null) {
          s.expectSeek = s.pendingSeek
          v.currentTime = s.pendingSeek
          s.pendingSeek = null
        }
        s.startingAt = null
      }),
      on("progress", () => handlers.current.dataStarted()),
      on("loadeddata", () => {
        s.dataArrived = true
        window.clearTimeout(s.startTimer)
        s.startTimer = 0
      }),
      // WebKit (iPhone) only knows the picture's size once a frame is decoded; Chromium knows it at loadedmetadata.
      on("resize", () => {
        if (v.videoWidth > 0) s.hasPicture = true
      }),
      // A seek we didn't make: the iPhone's own player. Within the buffer the element handles it; else restart there.
      on("seeking", () => {
        const ours =
          s.expectSeek !== null && Math.abs(v.currentTime - s.expectSeek) < 0.5
        s.expectSeek = null
        if (ours) s.startingAt = null
        if (ours || s.method === "direct" || !feed_.current) return
        if (!isBuffered(v, v.currentTime))
          handlers.current.seeked(v.currentTime)
      }),
      on("playing", () => {
        // Playing means data arrived; a restart into the same media source fires no second loadeddata.
        s.dataArrived = true
        window.clearTimeout(s.startTimer)
        s.startTimer = 0
        s.pictureFrom ??= v.currentTime
        s.stalledSince = 0
        setPlaying(true)
        settleControls() // the controls shown while loading go away
        setWaiting(false)
        setNeedsTap(false)
        s.lastAdvance = Date.now()
      }),
      on("play", () => {
        if (
          s.method !== "direct" &&
          s.pausedAt &&
          Date.now() - s.pausedAt >
            (s.method === "transcode" ? TRANSCODE_LONG_PAUSE : LONG_PAUSE)
        ) {
          s.pausedAt = 0
          recover()
        }
      }),
      on("pause", () => {
        setPlaying(false)
        s.pausedAt = Date.now()
      }),
      on("waiting", () => {
        setWaiting(true)
        // A stall: out of data while playing, not because of a seek or a new stream.
        if (
          !v.paused &&
          s.dataArrived &&
          s.seekTarget === null &&
          s.startingAt === null &&
          s.pendingSeek === null
        )
          s.stalledSince ||= Date.now()
      }),
      on("canplay", () => {
        setWaiting(false)
        s.stalledSince = 0
      }),
      on("timeupdate", () => {
        if (v.currentTime !== s.lastTime) {
          s.lastTime = v.currentTime
          s.lastAdvance = Date.now()
        }
        // Sound over black: 2 s played and still no picture size means the browser dropped a video track it can't
        // decode. (Not at loadedmetadata: WebKit has no size until the first frame.)
        if (
          info.video &&
          !s.hasPicture &&
          s.pictureFrom !== null &&
          v.currentTime - s.pictureFrom > 2 * Math.max(1, s.rate)
        ) {
          if (v.videoWidth > 0) s.hasPicture = true
          else {
            s.pictureFrom = null
            void next(
              position(),
              "no picture after 2 s of playing (the video track wasn't decoded)"
            )
            return
          }
        }
        if (s.seekTarget !== null || s.startingAt !== null) return
        s.at = s.offset + v.currentTime
        setTime(s.at)
        // The end credits (a chapter says where): the next episode is offered while they roll.
        if (credits !== null) {
          if (s.at < credits - 5) s.creditsShown = false
          else if (s.at >= credits && !s.creditsShown && !v.paused) {
            s.creditsShown = true
            setUpNext("credits")
          }
        }
        if (v.buffered.length)
          setBuffered(s.offset + v.buffered.end(v.buffered.length - 1))
      }),
      on("ended", () => {
        const at = s.offset + v.currentTime
        if (s.method !== "direct" && at < info.duration - 30) {
          recover() // the stream was cut off, not the film
          return
        }
        setPlaying(false)
        void progress.report(true)
        if (discRef.current) discRef.current.onEnded()
        else if (info.nextEpisode) setUpNext("ended")
        else setControls(true)
      }),
      // The iPhone's own player has a speed control too.
      on("ratechange", () => {
        if (v.playbackRate > 0 && Math.abs(v.playbackRate - s.rate) > 0.001) {
          s.rate = v.playbackRate
          v.defaultPlaybackRate = v.playbackRate
          setRate(v.playbackRate)
        }
      }),
      on("error", () => handlers.current.failed(mediaError(v.error))),
    ]
    return () => offs.forEach((off) => off())
  }, [
    info,
    credits,
    next,
    recover,
    position,
    progress,
    setControls,
    settleControls,
  ])

  // Auto follows the connection (see auto-quality.ts): when it can't keep up (a stall, or little buffered and the film
  // arriving at about real time) it drops at once to the best smaller size the measured speed allows; when the buffer
  // stays full and the speed allows a better level, it climbs, but only a while after its last drop. Either way the
  // next stream follows what's buffered (spliceNext), so the switch has no pause.
  useEffect(() => {
    if (quality !== "auto") return
    const scale = autoTimeScale()
    const timer = setInterval(() => {
      const v = videoRef.current
      const s = st.current
      const now = Date.now()
      if (
        !v ||
        v.paused ||
        document.hidden ||
        !s.dataArrived ||
        s.startingAt !== null ||
        s.seekTarget !== null ||
        now - s.switchedAt < SWITCH_SETTLE / scale
      ) {
        frames.current.reset() // only steady playback says what the device can do
        return
      }
      const feed = s.method !== "direct" ? feed_.current : null
      const current = lowered?.quality ?? "auto"
      const levels = ladder(
        info,
        current === "auto" ? (feed?.bitrate ?? undefined) : undefined,
        screenBox()
      )
      // The device can't keep up with this level (decoding or drawing): one step down, and not back up this film. Not
      // judged when the speed asks for more frames than a screen shows (2× at 50 fps): those drops say nothing.
      const fast = s.rate * (info.video?.frameRate ?? 24) > 60
      const q = s.stalledSince || fast ? null : v.getVideoPlaybackQuality?.()
      if (!q) frames.current.reset()
      else if (
        frames.current.add(now, q.totalVideoFrames, q.droppedVideoFrames)
      ) {
        frames.current.reset()
        const lower = levels[levels.findIndex((l) => l.quality === current) + 1]
        if (lower && lower.quality !== "auto") {
          s.barred = current
          s.switchedAt = now
          s.fullSince = 0
          s.spliceNext = true
          setLowered({
            quality: lower.quality,
            speed: null,
            reason: "frames",
            from: current,
          })
          return
        }
      }
      const speed = bandwidth.current.estimate
      // At 2× the film needs twice its bitrate and the buffer lasts half as long: the rules see the speed per second
      // of film and the buffer in real seconds.
      const fits = speed === null ? null : speed / s.rate
      const ahead = bufferedAhead(v) / s.rate
      const slow = tooSlow({
        stalled: s.stalledSince > 0 && now - s.stalledSince > 1000,
        ahead,
        // Direct play has no parts to measure: only a stall tells.
        bandwidth: feed ? fits : null,
        bitrate:
          feed?.bitrate ??
          levels.find((l) => l.quality === current)?.bitrate ??
          null,
      })
      if (slow) {
        const lower = lowerLevel(levels, current, fits)
        if (!lower || lower.quality === "auto") return
        s.drops++
        s.switchedAt = now
        s.stalledSince = 0
        s.fullSince = 0
        s.spliceNext = true
        setLowered({ quality: lower.quality, speed, reason: "connection" })
        return
      }
      if (!lowered) return
      if (ahead < FULL_AHEAD) {
        s.fullSince = 0
        return
      }
      s.fullSince ||= now
      if (now - s.fullSince < FULL_FOR / scale) return
      if (now - s.switchedAt < upHold(s.drops) / scale) return
      const steady = bandwidth.current.steady
      const higher = higherLevel(
        levels,
        current,
        steady === null ? null : steady / s.rate,
        s.barred
      )
      if (!higher) return
      s.switchedAt = now
      s.fullSince = 0
      s.spliceNext = true
      setLowered(
        higher.quality === "auto"
          ? null
          : { quality: higher.quality, speed: steady, reason: "connection" }
      )
    }, 1000)
    return () => clearInterval(timer)
  }, [quality, lowered, info])

  // This device's speed on this network, for where its next film starts here (startOf). Measured from converted
  // streams' parts, whatever the quality: only what the server had ready is timed, so it's the connection's, not
  // ffmpeg's.
  useEffect(() => {
    const timer = setInterval(() => {
      const v = videoRef.current
      const speed = bandwidth.current.estimate
      if (!v || v.paused || document.hidden || speed === null) return
      if (bandwidth.current.measurements < REMEMBER_AFTER) return
      rememberSpeed(info.network, speed)
    }, REMEMBER_EVERY)
    return () => clearInterval(timer)
  }, [info.network])

  // A converted stream that stops moving while playing gets restarted.
  useEffect(() => {
    const timer = setInterval(() => {
      const v = videoRef.current
      const s = st.current
      if (!v || v.paused || s.method === "direct" || !s.dataArrived) return
      if (Date.now() - s.lastAdvance > STALL_AFTER) recover()
    }, 5000)
    return () => clearInterval(timer)
  }, [recover])

  // ---- Actions ------------------------------------------------------------------------------------

  const togglePlay = () => {
    const v = videoRef.current
    if (!v) return
    if (v.paused) v.play().catch(() => setNeedsTap(true))
    else v.pause()
  }

  /**
   * Direct play, and a fed stream within what's buffered, seek in place; otherwise a converted stream restarts at the
   * keyframe before the target: the first seek at once, those that follow quickly (a held key) merged into one.
   * `settle` always waits for more: the iPhone's own player reports every step of a drag.
   */
  const seek = (target: number, settle = false) => {
    const v = videoRef.current
    const s = st.current
    const t = Math.min(Math.max(0, target), Math.max(0, info.duration - 0.5))
    setTime(t)
    progress.seeked()
    if (!v) return
    if (
      s.method === "direct" ||
      (stream?.fed && s.startingAt === null && isBuffered(v, t))
    ) {
      window.clearTimeout(s.seekTimer)
      s.seekTarget = null
      s.expectSeek = t
      v.currentTime = t
      return
    }
    const now = performance.now()
    const merge = settle || now - s.seekedAt < SEEK_MERGE
    s.seekedAt = now
    window.clearTimeout(s.seekTimer)
    if (!merge) {
      void load(s.method ?? "audio", t)
      return
    }
    s.seekTarget = t
    s.seekTimer = window.setTimeout(
      () => void load(s.method ?? "audio", t),
      SEEK_MERGE
    )
  }
  const seekBy = (delta: number) =>
    seek((st.current.seekTarget ?? st.current.startingAt ?? time) + delta)

  /** The default rate too, so a new source (a seek past the buffer, another quality) keeps it. */
  const changeRate = (r: number) => {
    st.current.rate = r
    setRate(r)
    const v = videoRef.current
    if (!v) return
    v.defaultPlaybackRate = r
    v.playbackRate = r
  }
  useEffect(() => {
    const v = videoRef.current
    if (v) v.defaultPlaybackRate = st.current.rate
  }, [])
  /** The next episode keeps the speed. */
  const nextSearch = () => (rate !== 1 ? { rate } : {})
  useEffect(() => {
    handlers.current.seeked = (t) => seek(t, true)
  })

  // The whole page where possible, so menus (rendered in a portal) still show; on iPhone the system player.
  const toggleFullscreen = () => toggleFullscreenOf(videoRef.current)
  useEffect(() => {
    const onChange = () => setFullscreen(!!document.fullscreenElement)
    document.addEventListener("fullscreenchange", onChange)
    return () => document.removeEventListener("fullscreenchange", onChange)
  }, [])

  const leave = async () => {
    await progress.report()
    back()
  }

  // ---- Subtitles ----------------------------------------------------------------------------------

  const textTracks = info.subtitles.filter((t) => t.text)
  /** The subtitles the player draws: text (as cues) or pictures (`FilePictureSubtitles`). */
  const [subtitle, setSubtitle] = useState<string | null>(() =>
    startTrack && drawnHere(startTrack, drawsIn) ? startTrack.key : null
  )
  const subtitleTrack = info.subtitles.find((t) => t.key === subtitle)
  const lastSubtitle = useRef<string | null>(subtitle)
  const [loaded, setLoaded] = useState<{ key: string; cues: Cue[] } | null>(
    null
  )
  const cues = subtitle && loaded?.key === subtitle ? loaded.cues : NO_CUES
  const [subtitleState, setSubtitleState] = useState<Record<string, string>>({})

  /** "ready", "preparing" (first load, or still extracting) or an error message. */
  const stateOf = (key: string) =>
    subtitleState[key] ?? (key === subtitle ? "preparing" : undefined)
  const pictureState = useCallback(
    (key: string, state: string) =>
      setSubtitleState((m) => (m[key] === state ? m : { ...m, [key]: state })),
    []
  )

  /**
   * Kept on the show (any device), one write after the other so the last pick wins; the next episodes' info is then
   * fetched again, not taken from the cache.
   */
  const queryClient = useQueryClient()
  const keeping = useRef<Promise<unknown>>(Promise.resolve())
  const keepForShow = (choice: SubtitleChoice) => {
    keeping.current = keeping.current
      .then(() =>
        fetchClient.POST("/api/playback/subtitles", {
          body: { itemId: info.itemId, choice },
        })
      )
      .then(() =>
        queryClient.removeQueries({
          predicate: (q) =>
            q.queryKey[1] === "/api/items/{id}/playback" &&
            q.getObserversCount() === 0,
        })
      )
      .catch(() => {})
  }

  const chooseSubtitle = (key: string | null) => {
    const track = key ? info.subtitles.find((t) => t.key === key) : undefined
    if (!disc && info.kind === "Episode" && info.seriesId)
      keepForShow(choiceOf(track))
    // A disc's own: the player draws it (off leaves the disc's forced lines of the last one).
    setDiscSub((d) =>
      track?.discStream != null && !drawsIn
        ? { stream: track.discStream, forcedOnly: false }
        : d && { stream: d.stream, forcedOnly: true }
    )
    if (track?.discStream != null && !drawsIn) {
      setBurn(null)
      setSubtitle(null)
      return
    }
    if (track && !drawnHere(track, drawsIn)) {
      // A picture subtitle the player can't draw: the server draws it in (a transcode from here).
      setBurn(track.key)
      setSubtitle(null)
      return
    }
    setBurn(null)
    setSubtitle(key)
    if (key) lastSubtitle.current = key
    // A track without a language says nothing about the one to start with elsewhere.
    if (!key) store("stroopwafelcast.subtitles", "off")
    else if (track?.language) store("stroopwafelcast.subtitles", track.language)
  }

  // The iPhone's own player: every subtitle in its menu, picked there as here.
  const nativeTracks = useMemo(
    () =>
      info.subtitles
        .filter((t) => t.text || t.burnable)
        .map((t) => ({ key: t.key, label: t.label, language: t.language })),
    [info.subtitles]
  )
  useNativeFullscreenTracks(
    videoRef,
    nativeTracks,
    burn ?? subtitle,
    cues,
    stream?.offset ?? 0,
    chooseSubtitle
  )

  useEffect(() => {
    if (!subtitle) return
    let cancelled = false
    let timer = 0
    const fetchCues = async () => {
      const track = info.subtitles.find((t) => t.key === subtitle)
      if (!track?.text) return // pictures: FilePictureSubtitles
      if (!track.external) {
        const { data, error } = await fetchClient.GET(
          "/api/files/{id}/subtitles/{key}",
          {
            params: { path: { id: info.fileId, key: subtitle } },
          }
        )
        if (cancelled) return
        if (error || data?.state === "Failed") {
          setSubtitleState((m) => ({
            ...m,
            [subtitle]: data?.message ?? "Couldn't load these subtitles.",
          }))
          return
        }
      }
      const response = await fetch(
        `/api/files/${info.fileId}/subtitles/${subtitle}.vtt`
      )
      if (cancelled) return
      if (!response.ok) {
        setSubtitleState((m) => ({
          ...m,
          [subtitle]: "Couldn't load these subtitles.",
        }))
        return
      }
      const parsed = parseVtt(await response.text())
      if (cancelled) return
      setLoaded({ key: subtitle, cues: parsed })
      const complete = response.headers.get("X-Subtitle-Complete") !== "false"
      setSubtitleState((m) => ({
        ...m,
        [subtitle]: complete ? "ready" : "preparing",
      }))
      if (!complete)
        timer = window.setTimeout(
          () => void fetchCues(),
          parsed.length ? 5000 : 1500
        )
    }
    void fetchCues()
    return () => {
      cancelled = true
      window.clearTimeout(timer)
    }
  }, [subtitle, info])

  // ---- Controls visibility and keys --------------------------------------------------------------

  const visible =
    controls || !playing || menus > 0 || needsTap || !!failure || !!upNext
  /** In the intro (until a second before its end): Skip intro shows, and S skips it. */
  const inIntro = intro !== null && time >= intro.start && time < intro.end - 1
  // TV mode: holding Y skips the intro (Skip intro's Y fills meanwhile).
  useEffect(() => {
    const onHold = (e: Event) => {
      if (!inIntro || !intro || upNext || failure) return
      e.preventDefault()
      seek(intro.end)
    }
    window.addEventListener(HOLD_EVENT, onHold)
    return () => window.removeEventListener(HOLD_EVENT, onHold)
  })
  const taps = usePlayerTaps({
    visible,
    playing,
    show: showControls,
    hide: () => setControls(false),
    togglePlay,
    toggleFullscreen,
  })

  // TV mode (a controller or remote): with the controls hidden, A plays or pauses, ←/→ seek, ↑/↓ bring the controls
  // up with Play focused; with them up, the D-pad moves between them (spatial navigation) and keeps them up; B hides
  // them, or leaves the player when they're down or it's paused.
  const tvKey = (e: KeyboardEvent, key: string) => {
    const inControls =
      visible && !!document.activeElement?.closest("[data-player-controls]")
    if (key.startsWith("arrow") && inControls) {
      showControls()
      return true
    }
    if (key === "escape") {
      e.preventDefault()
      if (controls && playing && !upNext) setControls(false)
      else void leave()
      return true
    }
    if (key === "enter" && !inControls) {
      e.preventDefault()
      togglePlay()
      showControls()
      return true
    }
    if ((key === "arrowup" || key === "arrowdown") && !inControls) {
      e.preventDefault()
      showControls()
      requestAnimationFrame(() =>
        document.querySelector<HTMLElement>("[data-player-play]")?.focus()
      )
      return true
    }
    return false
  }
  // Hidden controls give the focus back, so the next press is the picture's again.
  useEffect(() => {
    if (!tv || visible) return
    const active = document.activeElement
    if (
      active instanceof HTMLElement &&
      active.closest("[data-player-controls]")
    )
      active.blur()
  }, [tv, visible])

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      // In TV mode B (Escape) on the seek bar is still the player's (the bar is a slider, whose keys it leaves alone).
      const onSeekBar =
        tv &&
        e.key === "Escape" &&
        document.activeElement?.getAttribute("role") === "slider"
      if (ignoresKey(e) && !onSeekBar) return
      const key = e.key.toLowerCase()
      if (tv && tvKey(e, key)) return
      const handled = (() => {
        switch (key) {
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
          case "arrowleft":
            seekBy(-10)
            return true
          case "arrowright":
            seekBy(10)
            return true
          case "arrowup":
            louder(0.1)
            return true
          case "arrowdown":
            louder(-0.1)
            return true
          case "pagedown":
          case "pageup": {
            const t =
              key === "pagedown"
                ? nextChapter(info.chapters, st.current.seekTarget ?? time)
                : previousChapter(info.chapters, st.current.seekTarget ?? time)
            if (t === null) return false
            seek(t)
            return true
          }
          case "<":
          case ">":
            changeRate(stepRate(rate, key === ">" ? 1 : -1))
            return true
          case "s":
            if (!inIntro || !intro) return false
            seek(intro.end)
            return true
          case "c":
            chooseSubtitle(
              subtitle || burn || (discSub && !discSub.forcedOnly)
                ? null
                : (lastSubtitle.current ?? textTracks[0]?.key ?? null)
            )
            return true
          default:
            return false
        }
      })()
      if (handled) {
        e.preventDefault()
        showControls()
      }
    }
    window.addEventListener("keydown", onKey)
    return () => window.removeEventListener("keydown", onKey)
  })

  // Android notification / headset buttons.
  useEffect(() => {
    if (!("mediaSession" in navigator)) return
    const artwork = info.poster
      ? [
          {
            src: imageUrl(info.poster, 500),
            sizes: "500x750",
            type: "image/webp",
          },
        ]
      : []
    navigator.mediaSession.metadata = new MediaMetadata({
      title: info.recording?.subTitle
        ? `${info.title} · ${info.recording.subTitle}`
        : info.title,
      artist: info.seriesTitle ?? info.recording?.channelName ?? undefined,
      artwork,
    })
    try {
      navigator.mediaSession.setPositionState?.({
        duration: info.duration,
        position: Math.min(Math.max(0, time), info.duration),
        playbackRate: rate,
      })
    } catch {
      // A browser that doesn't take it.
    }
    const v = videoRef.current
    const handlers: [MediaSessionAction, MediaSessionActionHandler][] = [
      ["play", () => void v?.play()],
      ["pause", () => v?.pause()],
      ["seekbackward", () => seekBy(-10)],
      ["seekforward", () => seekBy(10)],
    ]
    for (const [action, handler] of handlers) {
      try {
        navigator.mediaSession.setActionHandler(action, handler)
      } catch {
        // Not supported by this browser.
      }
    }
    return () => {
      for (const [action] of handlers) {
        try {
          navigator.mediaSession.setActionHandler(action, null)
        } catch {
          // ignore
        }
      }
    }
  })

  // ---- Render --------------------------------------------------------------------------------------

  if (failure)
    return (
      <Failure
        message={failure.message}
        details={failure.details}
        onBack={back}
        onRetry={
          failure.retry
            ? () => {
                setFailure(null)
                const at = position()
                void planFor(info, audioIndex, { quality, burn }).then(
                  (plan) => {
                    // Nothing planned: try anyway (a browser can be wrong about what it plays).
                    const methods: Method[] = plan.methods.length
                      ? plan.methods
                      : ["direct", "remux"]
                    st.current.methods = methods
                    st.current.attempt = 0
                    st.current.attempts = []
                    void load(methods[0], at)
                  }
                )
              }
            : undefined
        }
      />
    )

  const label =
    info.kind === "Episode"
      ? [info.seriesTitle, episodeLabel(info), info.title]
          .filter(Boolean)
          .join(" · ")
      : info.recording
        ? [info.title, info.recording.subTitle, info.recording.channelName]
            .filter(Boolean)
            .join(" · ")
        : info.title
  const audioTracks = info.audio
  const menuOpen = (open: boolean) =>
    setMenus((n) => Math.max(0, n + (open ? 1 : -1)))

  return (
    <div
      data-testid="player"
      className={cn(
        "dark fixed inset-0 overflow-hidden bg-black text-white select-none",
        !visible && "cursor-none"
      )}
      {...taps.root}
    >
      <video
        ref={videoRef}
        data-method={stream?.method}
        data-src={stream?.src}
        playsInline
        preload="auto"
        className="absolute inset-0 size-full origin-top-left object-contain"
        style={{ transform }}
        {...taps.picture}
      />

      <SubtitleOverlay
        cues={cues}
        videoRef={videoRef}
        offset={stream?.offset ?? 0}
        lifted={visible}
      />
      {subtitleTrack && !subtitleTrack.text && (
        <FilePictureSubtitles
          fileId={info.fileId}
          trackKey={subtitleTrack.key}
          title={discTitle}
          video={{
            width: info.video?.width ?? 1920,
            height: info.video?.height ?? 1080,
          }}
          picture={frame}
          box={box}
          offset={stream?.offset ?? 0}
          videoRef={videoRef}
          onState={pictureState}
        />
      )}
      {discSub && discTitle && info.video && (
        <PictureSubtitles
          fileId={info.fileId}
          title={discTitle}
          angle={angle}
          stream={discSub.stream}
          forcedOnly={discSub.forcedOnly}
          storage={{
            width: info.video.width ?? 720,
            height: info.video.height ?? 576,
          }}
          picture={frame}
          box={box}
          videoRef={videoRef}
        />
      )}

      {(waiting || needsTap) && !upNext && (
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

      {upNext && info.nextEpisode && (
        <UpNext
          next={info.nextEpisode}
          // Paused during the credits, the countdown waits too; once the episode has ended it runs.
          paused={upNext === "credits" && !playing}
          // From the credits the episode hasn't ended yet: it counts as watched.
          onPlay={() =>
            void progress.report(true).finally(
              () =>
                void navigate({
                  to: "/play/$itemId",
                  params: { itemId: info.nextEpisode!.id },
                  search: nextSearch(),
                  replace: true,
                })
            )
          }
          onCancel={() => setUpNext(false)}
        />
      )}

      {inIntro && !upNext && !needsTap && !failure && (
        <SkipIntro lifted={visible} onSkip={() => seek(intro.end)} />
      )}

      <div
        className={cn(
          "absolute inset-x-0 top-0 flex items-center gap-2 bg-linear-to-b from-black/75 to-transparent pt-[max(0.75rem,env(safe-area-inset-top))] pr-[max(0.75rem,env(safe-area-inset-right))] pb-10 pl-[max(0.75rem,env(safe-area-inset-left))]",
          !visible && "invisible"
        )}
        data-player-controls
      >
        <Button
          variant="ghost"
          size="icon-lg"
          aria-label="Back"
          onClick={() => void leave()}
        >
          <Icon icon={BackIcon} />
        </Button>
        <h1 className="truncate text-sm font-medium">{label}</h1>
        {disc?.onMenu && (
          <Button
            variant="ghost"
            size="sm"
            className="ml-auto"
            data-testid="disc-menu-button"
            onClick={() => {
              const at = position()
              void progress.report().finally(() => disc.onMenu?.(at))
            }}
          >
            <Icon icon={DiscIcon} data-icon="inline-start" />
            Disc menu
          </Button>
        )}
      </div>

      <div
        className={cn(
          "absolute inset-x-0 bottom-0 flex flex-col gap-1 bg-linear-to-t from-black/80 to-transparent pt-12 pr-[max(1rem,env(safe-area-inset-right))] pb-[max(0.75rem,env(safe-area-inset-bottom))] pl-[max(1rem,env(safe-area-inset-left))]",
          !visible && "invisible"
        )}
        data-player-controls
      >
        <SeekBar
          position={time}
          duration={info.duration}
          buffered={buffered}
          onSeek={seek}
          // A drag keeps the controls up (a touch drag moves no mouse).
          onDrag={(t) => t !== null && showControls()}
          preview={preview}
          marks={info.chapters.map((c) => c.start).filter((t) => t > 0)}
          label={
            info.chapters.length
              ? (t) =>
                  `${formatClock(t)} · ${chapterTitle(info.chapters, chapterAt(info.chapters, t))}`
              : undefined
          }
        />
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
            onClick={() => seekBy(10)}
          >
            <Icon icon={Forward10Icon} />
          </Button>
          <VolumeControl
            volume={volume}
            muted={muted}
            setVolume={setVolume}
            setMuted={setMuted}
          />
          <span
            className="ml-1 text-xs text-white/90 tabular-nums"
            data-testid="player-time"
          >
            {formatClock(time)} / {formatClock(info.duration)}
          </span>

          <div className="ml-auto flex items-center gap-1">
            {info.chapters.length > 0 && (
              <DropdownMenu onOpenChange={menuOpen}>
                <DropdownMenuTrigger
                  render={
                    <Button
                      variant="ghost"
                      size="icon-lg"
                      aria-label="Chapters"
                    />
                  }
                >
                  <Icon icon={ListIcon} />
                </DropdownMenuTrigger>
                <DropdownMenuContent
                  align="end"
                  side="top"
                  className="max-h-80 w-64"
                >
                  <DropdownMenuGroup>
                    <DropdownMenuLabel>Chapters</DropdownMenuLabel>
                    <DropdownMenuRadioGroup
                      value={String(chapterAt(info.chapters, time))}
                      onValueChange={(v) =>
                        seek(info.chapters[Number(v)].start)
                      }
                    >
                      {info.chapters.map((c, i) => (
                        <DropdownMenuRadioItem
                          closeOnClick
                          key={c.start}
                          value={String(i)}
                        >
                          <span className="truncate">
                            {chapterTitle(info.chapters, i)}
                          </span>
                          <span className="ml-auto pl-2 text-[0.625rem] text-muted-foreground tabular-nums">
                            {formatClock(c.start)}
                          </span>
                        </DropdownMenuRadioItem>
                      ))}
                    </DropdownMenuRadioGroup>
                  </DropdownMenuGroup>
                </DropdownMenuContent>
              </DropdownMenu>
            )}
            <SpeedMenu
              rate={rate}
              onChange={changeRate}
              onOpenChange={menuOpen}
            />
            <QualityMenu
              quality={quality}
              lowered={quality === "auto" ? lowered : null}
              choices={qualityChoices(info)}
              status={statusOf(
                stream?.method,
                info,
                transcoded,
                burn,
                quality === "auto" ? lowered : null
              )}
              onChange={(q) => {
                // Auto picked again: try Auto's own way again (the connection may be better now).
                st.current.spliceNext = false
                if (q === "auto") {
                  st.current.barred = null
                  setLowered(null)
                }
                setQuality(q)
                store("stroopwafelcast.quality", q)
              }}
              onOpenChange={menuOpen}
            />
            {info.subtitles.length > 0 && (
              <DropdownMenu onOpenChange={menuOpen}>
                <DropdownMenuTrigger
                  render={
                    <Button
                      variant="ghost"
                      size="icon-lg"
                      aria-label="Subtitles"
                      className={
                        subtitle || burn || (discSub && !discSub.forcedOnly)
                          ? "text-primary"
                          : undefined
                      }
                    />
                  }
                >
                  <Icon icon={SubtitleIcon} />
                </DropdownMenuTrigger>
                <DropdownMenuContent
                  align="end"
                  side="top"
                  className="max-h-80 w-60"
                >
                  <DropdownMenuGroup>
                    <DropdownMenuLabel>Subtitles</DropdownMenuLabel>
                    <DropdownMenuRadioGroup
                      value={
                        burn ??
                        subtitle ??
                        (discSub && !discSub.forcedOnly
                          ? `dvd:${discSub.stream}`
                          : "off")
                      }
                      onValueChange={(v) =>
                        chooseSubtitle(v === "off" ? null : (v as string))
                      }
                    >
                      <DropdownMenuRadioItem closeOnClick value="off">
                        Off
                      </DropdownMenuRadioItem>
                      {info.subtitles.map((t) => (
                        <DropdownMenuRadioItem
                          closeOnClick
                          key={t.key}
                          value={t.key}
                          disabled={
                            !drawnHere(t, drawsIn) &&
                            !t.burnable &&
                            (t.discStream == null || drawsIn)
                          }
                        >
                          <span className="truncate">{t.label}</span>
                          <span className="ml-auto pl-2 text-[0.625rem] text-muted-foreground">
                            {t.discStream != null && !drawsIn
                              ? ""
                              : !drawnHere(t, drawsIn)
                                ? t.burnable
                                  ? "drawn in"
                                  : "can't show"
                                : stateOf(t.key) === "preparing"
                                  ? "Preparing…"
                                  : stateOf(t.key) && stateOf(t.key) !== "ready"
                                    ? "failed"
                                    : t.external
                                      ? "file"
                                      : ""}
                          </span>
                        </DropdownMenuRadioItem>
                      ))}
                    </DropdownMenuRadioGroup>
                  </DropdownMenuGroup>
                </DropdownMenuContent>
              </DropdownMenu>
            )}
            {audioTracks.length > 1 && (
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
                  className="max-h-80 w-64"
                >
                  <DropdownMenuGroup>
                    <DropdownMenuLabel>Audio</DropdownMenuLabel>
                    <DropdownMenuRadioGroup
                      value={String(audioIndex)}
                      onValueChange={(v) => setAudioIndex(Number(v))}
                    >
                      {audioTracks.map((a) => (
                        <DropdownMenuRadioItem
                          closeOnClick
                          key={a.index}
                          value={String(a.index)}
                        >
                          <span className="truncate">{a.label}</span>
                        </DropdownMenuRadioItem>
                      ))}
                    </DropdownMenuRadioGroup>
                  </DropdownMenuGroup>
                </DropdownMenuContent>
              </DropdownMenu>
            )}
            {angles > 1 && (
              <DropdownMenu onOpenChange={menuOpen}>
                <DropdownMenuTrigger
                  render={
                    <Button variant="ghost" size="icon-lg" aria-label="Angle" />
                  }
                >
                  <Icon icon={AngleIcon} />
                </DropdownMenuTrigger>
                <DropdownMenuContent align="end" side="top" className="w-40">
                  <DropdownMenuGroup>
                    <DropdownMenuLabel>Angle</DropdownMenuLabel>
                    <DropdownMenuRadioGroup
                      value={String(angle)}
                      onValueChange={(v) => setAngle(Number(v))}
                    >
                      {Array.from({ length: angles }, (_, i) => (
                        <DropdownMenuRadioItem
                          closeOnClick
                          key={i + 1}
                          value={String(i + 1)}
                        >
                          Angle {i + 1}
                        </DropdownMenuRadioItem>
                      ))}
                    </DropdownMenuRadioGroup>
                  </DropdownMenuGroup>
                </DropdownMenuContent>
              </DropdownMenu>
            )}
            {info.files.length > 1 && !discTitle && (
              <DropdownMenu onOpenChange={menuOpen}>
                <DropdownMenuTrigger
                  render={
                    <Button
                      variant="ghost"
                      size="icon-lg"
                      aria-label="Version"
                    />
                  }
                >
                  <Icon icon={VersionIcon} />
                </DropdownMenuTrigger>
                <DropdownMenuContent align="end" side="top" className="w-72">
                  <DropdownMenuGroup>
                    <DropdownMenuLabel>Version</DropdownMenuLabel>
                    <DropdownMenuRadioGroup
                      value={info.fileId}
                      onValueChange={(v) =>
                        void navigate({
                          to: "/play/$itemId",
                          params: { itemId: info.itemId },
                          search: {
                            fileId: v as string,
                            t: Math.floor(time),
                            ...nextSearch(),
                          },
                          replace: true,
                        })
                      }
                    >
                      {info.files.map((f) => (
                        <DropdownMenuRadioItem
                          closeOnClick
                          key={f.id}
                          value={f.id}
                        >
                          <span className="truncate">{f.label}</span>
                        </DropdownMenuRadioItem>
                      ))}
                    </DropdownMenuRadioGroup>
                  </DropdownMenuGroup>
                </DropdownMenuContent>
              </DropdownMenu>
            )}
            {info.nextEpisode && (
              <Button
                variant="ghost"
                size="icon-lg"
                aria-label="Next episode"
                title={`Next: ${info.nextEpisode.title}`}
                onClick={() =>
                  void navigate({
                    to: "/play/$itemId",
                    params: { itemId: info.nextEpisode!.id },
                    search: nextSearch(),
                    replace: true,
                  })
                }
              >
                <Icon icon={NextIcon} />
              </Button>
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
    </div>
  )
}

/** How the video plays right now, for the Quality menu. */
function statusOf(
  method: Method | undefined,
  info: PlaybackInfo,
  transcoded: { encoder: string; output: string } | null,
  burn: string | null,
  lowered: Lowered | null
): string | null {
  if (lowered && method === "transcode") {
    const how = statusOf(method, info, transcoded, burn, null)
    const speed = lowered.speed ? `about ${speedText(lowered.speed)}` : ""
    switch (lowered.reason) {
      case "measured":
        return `${how} Started at ${lowered.quality}p for this connection (${speed}).`
      case "remembered":
        return `${how} Started at ${lowered.quality}p for this connection (${speed} last time).`
      case "frames": {
        const from =
          !lowered.from || lowered.from === "auto"
            ? "the original"
            : `${lowered.from}p`
        return `${how} Lowered to ${lowered.quality}p: this device dropped frames at ${from}.`
      }
      default:
        return `${how} Lowered to ${lowered.quality}p for this connection${speed && ` (${speed})`}.`
    }
  }
  switch (method) {
    case "direct":
      return "Playing the file as it is."
    case "remux":
      return "Repackaged for the browser; video and audio as they are."
    case "audio":
      return "Audio converted to AAC; the video as it is."
    case "transcode": {
      const where =
        transcoded?.encoder === "nvenc" || transcoded?.encoder === "vaapi"
          ? "on the GPU"
          : transcoded?.encoder === "cpu"
            ? "on the CPU"
            : "on the server"
      // The size comes with the stream's response; until then (a moment after a switch) there's none to show.
      const size = transcoded?.output
        ? ` ${transcoded.output.replace("x", "×")}`
        : ""
      const tonemapped = isHdr(info.video) ? ", HDR converted to SDR" : ""
      return `Transcoding ${where}: ${videoName(info.video)} → H.264${size}${tonemapped}${burn ? ", subtitles drawn in" : ""}.`
    }
    default:
      return null
  }
}
