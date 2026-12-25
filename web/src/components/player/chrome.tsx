import { useCallback, useEffect, useRef, useState } from "react"
import { Icon } from "@/components/icon"
import { Button } from "@/components/ui/button"
import { Slider } from "@/components/ui/slider"
import {
  BackIcon,
  VolumeHighIcon,
  VolumeLowIcon,
  VolumeMuteIcon,
} from "@/lib/icons"
import { cn } from "@/lib/utils"
import { activeCues, cueParts, type Cue, type CueColour } from "./subtitles"

/** Pieces shared by the film player and the live player: screens, failure details, controls, volume, subtitles. */

const HIDE_AFTER = 2500

const MEDIA_ERRORS = [
  "",
  "aborted",
  "network error",
  "decode error",
  "format not supported",
]

/** "decode error (3): PIPELINE_ERROR_DECODE" */
export function mediaError(e: MediaError | null) {
  if (!e) return "media error"
  return `${MEDIA_ERRORS[e.code] ?? "media error"} (${e.code})${e.message ? `: ${e.message}` : ""}`
}

/** What this browser offers for video, for the failure details. */
export function browserSupport() {
  const v = document.createElement("video")
  const managed = !!(window as unknown as { ManagedMediaSource?: unknown })
    .ManagedMediaSource
  const yes = (b: boolean) => (b ? "yes" : "no")
  return `This browser: MediaSource ${yes(!!window.MediaSource)}, ManagedMediaSource ${yes(managed)}, MKV ${v.canPlayType("video/x-matroska") || "no"}, HLS ${v.canPlayType("application/vnd.apple.mpegurl") || "no"}, HDR screen ${yes(window.matchMedia?.("(dynamic-range: high)").matches ?? false)}`
}

export function stored(key: string, fallback: string) {
  try {
    return localStorage.getItem(key) ?? fallback
  } catch {
    return fallback
  }
}

export function store(key: string, value: string) {
  try {
    localStorage.setItem(key, value)
  } catch {
    // Private mode: the choice lasts until reload.
  }
}

export function Screen({ children }: { children: React.ReactNode }) {
  return (
    <div className="dark fixed inset-0 flex items-center justify-center bg-black text-white">
      {children}
    </div>
  )
}

export function Failure({
  message,
  details,
  onBack,
  onRetry,
  retryLabel = "Try anyway",
}: {
  message: string
  /** What was tried and why it failed, plus what the browser supports: for a screenshot when something's wrong. */
  details?: string[]
  onBack: () => void
  onRetry?: () => void
  retryLabel?: string
}) {
  return (
    <Screen>
      <div
        role="alert"
        data-testid="player-failure"
        className="flex max-w-md flex-col items-center gap-3 px-6 text-center"
      >
        <p className="text-sm">{message}</p>
        {details && details.length > 0 && (
          <ul className="flex flex-col gap-0.5 text-[0.6875rem] text-white/50">
            {details.map((d, i) => (
              <li key={i}>{d}</li>
            ))}
          </ul>
        )}
        <div className="flex gap-2">
          <Button variant="secondary" size="lg" onClick={onBack}>
            <Icon icon={BackIcon} data-icon="inline-start" />
            Back
          </Button>
          {onRetry && (
            <Button variant="outline" size="lg" onClick={onRetry}>
              {retryLabel}
            </Button>
          )}
        </div>
      </div>
    </Screen>
  )
}

/** Controls shown on start and on activity, hidden 2.5 s after the last. */
export function useAutoHide() {
  const [shown, setShown] = useState(true)
  const timer = useRef(0)
  /** Hide after a while, without showing first (playback started: the controls shown at load go away). */
  const settle = useCallback(() => {
    window.clearTimeout(timer.current)
    timer.current = window.setTimeout(() => setShown(false), HIDE_AFTER)
  }, [])
  const show = useCallback(() => {
    setShown(true)
    settle()
  }, [settle])
  useEffect(() => () => window.clearTimeout(timer.current), [])
  return { shown, setShown, show, settle }
}

/** Taps on these keep the controls up instead of toggling them. */
const INTERACTIVE =
  "button, a, input, select, textarea, [role], [data-slot=slider]"

/**
 * Clicks and taps on a player. A mouse click on the picture plays or pauses, a double click goes full screen. A tap
 * (touch or pen) never pauses: it shows the controls, or hides them when they're up, like YouTube on a phone; a tap
 * on a control keeps them up. iOS sends its clicks without a pointer type, so the type comes from the pointerdown.
 * Spread `root` on the player and `picture` on the <video>.
 */
export function usePlayerTaps({
  visible,
  playing,
  show,
  hide,
  togglePlay,
  toggleFullscreen,
}: {
  visible: boolean
  playing: boolean
  show: () => void
  hide: () => void
  togglePlay: () => void
  toggleFullscreen: () => void
}) {
  const mouse = useRef(true)
  return {
    root: {
      onPointerDown: (e: React.PointerEvent) => {
        mouse.current = e.pointerType === "mouse"
      },
      onPointerMove: (e: React.PointerEvent) => {
        if (e.pointerType === "mouse") show()
      },
      onPointerUp: (e: React.PointerEvent) => {
        if (e.pointerType === "mouse") return
        const target = e.target instanceof Element ? e.target : null
        const hit = target?.closest(INTERACTIVE)
        // A control, or a menu in a portal; never something the player sits in.
        if (hit && !hit.contains(e.currentTarget)) show()
        else if (visible && playing) hide()
        else show()
      },
    },
    picture: {
      onClick: () => {
        if (mouse.current) togglePlay()
      },
      onDoubleClick: () => {
        if (mouse.current) toggleFullscreen()
      },
    },
  }
}

/** Volume and mute, kept per device and in step with the element (its own controls, the system's). */
export function useVolume(videoRef: React.RefObject<HTMLVideoElement | null>) {
  const [volume, setVolume] = useState(() =>
    Number(stored("stroopwafelcast.volume", "1"))
  )
  const [muted, setMuted] = useState(
    () => stored("stroopwafelcast.muted", "0") === "1"
  )

  useEffect(() => {
    const v = videoRef.current
    if (!v) return
    v.volume = volume
    v.muted = muted
    store("stroopwafelcast.volume", String(volume))
    store("stroopwafelcast.muted", muted ? "1" : "0")
  }, [videoRef, volume, muted])

  useEffect(() => {
    const v = videoRef.current
    if (!v) return
    const onChange = () => {
      setVolume(v.volume)
      setMuted(v.muted)
    }
    v.addEventListener("volumechange", onChange)
    return () => v.removeEventListener("volumechange", onChange)
  }, [videoRef])

  const louder = (step: number) => {
    setVolume((v) => Math.min(1, Math.max(0, Math.round((v + step) * 10) / 10)))
    if (step > 0) setMuted(false)
  }
  return { volume, setVolume, muted, setMuted, louder }
}

export function VolumeControl({
  volume,
  muted,
  setVolume,
  setMuted,
}: Pick<
  ReturnType<typeof useVolume>,
  "volume" | "muted" | "setVolume" | "setMuted"
>) {
  const VolumeIcon =
    muted || volume === 0
      ? VolumeMuteIcon
      : volume < 0.5
        ? VolumeLowIcon
        : VolumeHighIcon
  return (
    <div className="group/volume flex items-center">
      <Button
        variant="ghost"
        size="icon-lg"
        aria-label={muted ? "Unmute" : "Mute"}
        onClick={() => setMuted((m) => !m)}
      >
        <Icon icon={VolumeIcon} />
      </Button>
      {/* Phones have hardware volume buttons. */}
      <div className="hidden w-24 px-2 pointer-fine:block tv:hidden!">
        <Slider
          aria-label="Volume"
          value={[muted ? 0 : Math.round(volume * 100)]}
          max={100}
          onValueChange={(v) => {
            const value = Array.isArray(v) ? v[0] : v
            setVolume(value / 100)
            setMuted(value === 0)
          }}
        />
      </div>
    </div>
  )
}

/** Keys the players leave alone: typing, menus, sliders, and Space/Enter on a focused button. */
export function ignoresKey(e: KeyboardEvent) {
  if (e.ctrlKey || e.metaKey || e.altKey) return true
  const el = document.activeElement as HTMLElement | null
  const role = el?.getAttribute("role") ?? ""
  if (
    el instanceof HTMLInputElement ||
    el instanceof HTMLTextAreaElement ||
    role.startsWith("menuitem") ||
    role === "slider" ||
    role === "option"
  )
    return true
  const key = e.key.toLowerCase()
  return (key === " " || key === "enter") && el instanceof HTMLButtonElement
}

/** Shows the cues active at the video's time, above the controls when they're showing. */
const CUE_COLOURS: Record<CueColour, string> = {
  yellow: "text-yellow-300",
  lime: "text-green-400",
  cyan: "text-cyan-300",
  red: "text-red-400",
  magenta: "text-fuchsia-400",
  blue: "text-blue-400",
}

export function SubtitleOverlay({
  cues,
  videoRef,
  offset,
  lifted,
  liftedClass = "bottom-28",
}: {
  cues: Cue[]
  videoRef: React.RefObject<HTMLVideoElement | null>
  offset: number
  lifted: boolean
  /** How far up the cues sit while the controls show. */
  liftedClass?: string
}) {
  const [active, setActive] = useState<Cue[]>([])
  useEffect(() => {
    if (cues.length === 0) return
    let frame = 0
    let shown = ""
    const tick = () => {
      const v = videoRef.current
      if (v) {
        const now = activeCues(cues, offset + v.currentTime)
        const key = now.map((c) => `${c.start}:${c.text}`).join("|")
        if (key !== shown) {
          shown = key
          setActive(now)
        }
      }
      frame = requestAnimationFrame(tick)
    }
    frame = requestAnimationFrame(tick)
    return () => cancelAnimationFrame(frame)
  }, [cues, videoRef, offset])

  if (cues.length === 0 || active.length === 0) return null
  return (
    <div
      className={cn(
        "pointer-events-none absolute inset-x-0 flex flex-col items-center gap-1 px-6 text-center",
        lifted ? liftedClass : "bottom-10"
      )}
    >
      {active.map((cue) => (
        <p
          key={`${cue.start}:${cue.text}`}
          data-testid="subtitle-cue"
          className="max-w-4xl text-lg leading-snug font-medium whitespace-pre-line text-white [text-shadow:0_0_4px_#000,0_1px_3px_#000] sm:text-2xl"
        >
          {cueParts(cue.text).map((part, i) => (
            <span
              key={i}
              className={cn(
                part.i && "italic",
                part.b && "font-bold",
                part.u && "underline",
                part.colour && CUE_COLOURS[part.colour]
              )}
            >
              {part.text}
            </span>
          ))}
        </p>
      ))}
    </div>
  )
}
