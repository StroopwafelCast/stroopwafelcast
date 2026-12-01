import { useCallback, useEffect, useMemo, useRef, useState } from "react"
import { Icon } from "@/components/icon"
import { ignoresKey, useAutoHide } from "@/components/player/chrome"
import { Button } from "@/components/ui/button"
import { BackIcon, HomeIcon, PlayIcon } from "@/lib/icons"
import { click } from "@/lib/tv/sounds"
import { useTv } from "@/lib/tv/tv-mode"
import { cn } from "@/lib/utils"
import { hit, initialButton, move, type Direction } from "./buttons"
import {
  buttonsFor,
  decodePixels,
  forcedPress,
  highlightAt,
  overlayAt,
  paint,
  selectable,
  type ButtonState,
  type MenuCell,
} from "./overlay"
import { containRect, toStorage } from "./picture-rect"
import type { MenuOutput } from "./vm"

/** How long a pressed button shows its "activated" colours before the disc moves on. */
const PRESSED_MS = 120

const KEYS: Record<string, Direction> = {
  ArrowUp: "up",
  ArrowDown: "down",
  ArrowLeft: "left",
  ArrowRight: "right",
}

export function assetUrl(fileId: string, name: string) {
  return `/api/discs/${fileId}/assets/${encodeURIComponent(name)}`
}

/**
 * A DVD menu cell: its picture (a still, or a clip for a motion menu) and music, with the disc's buttons drawn over it
 * by recolouring its overlay. Arrows and Enter work as on a remote; a mouse highlights by hovering and presses by
 * clicking; a tap presses the button under the finger. When the cell and its still are over, `onEnded`.
 */
export function MenuView({
  fileId,
  output,
  cell,
  widescreen,
  remembered,
  onSelect,
  onActivate,
  onEnded,
  onBack,
  onRootMenu,
  round,
  loop,
}: {
  fileId: string
  /** Counts the disc's steps: the same cell shown again (a menu that loops) plays again from its start, in place. */
  round: number
  /** The cell plays itself again, unchanged, when it ends: its clip loops by itself (no reload, no gap). */
  loop: boolean
  output: MenuOutput
  cell: MenuCell
  widescreen: boolean
  /** The button the disc highlighted last (SPRM 8). */
  remembered: number
  onSelect: (button: number) => void
  onActivate: (button: number, command: string) => void
  onEnded: () => void
  onBack: () => void
  onRootMenu: () => void
}) {
  const box = useRef<HTMLDivElement>(null)
  const canvas = useRef<HTMLCanvasElement>(null)
  const video = useRef<HTMLVideoElement>(null)
  const audio = useRef<HTMLAudioElement>(null)
  const startedAt = useRef(0)
  const [size, setSize] = useState({
    width: window.innerWidth,
    height: window.innerHeight,
  })
  const [time, setTime] = useState(0)
  /** The button picked by hand, for the highlight it was picked in (a new highlight starts over). */
  const [choice, setChoice] = useState<{
    start: number
    button: number
  } | null>(null)
  const [pressed, setPressed] = useState(false)
  const [needsTap, setNeedsTap] = useState(false)
  const chrome = useAutoHide()
  const tv = useTv()

  const storage = { width: cell.storageWidth, height: cell.storageHeight }
  const rect = containRect(size.width, size.height, cell.width / cell.height)
  const highlight = highlightAt(cell, time)
  const buttons = useMemo(
    () => buttonsFor(highlight, widescreen),
    [highlight, widescreen]
  )
  // The PGC names the overlay stream for each display; the 16:9 one here.
  const stream = output.pgc.subpictures[0]?.wide ?? null
  const overlay = overlayAt(cell, time, stream)
  const pixels = useMemo(
    () =>
      overlay
        ? decodePixels(overlay.pixels, overlay.width * overlay.height)
        : null,
    [overlay]
  )

  useEffect(() => {
    const onResize = () =>
      setSize({ width: window.innerWidth, height: window.innerHeight })
    window.addEventListener("resize", onResize)
    return () => window.removeEventListener("resize", onResize)
  }, [])

  // The cell's clock: the clip's own time (and on past its end, while it holds), else time since it appeared (a still).
  const clipEnded = useRef<number | null>(null)
  useEffect(() => {
    startedAt.current = performance.now()
    let frame = 0
    const tick = () => {
      const v = video.current
      const now = performance.now()
      setTime(
        v
          ? clipEnded.current !== null
            ? v.duration + (now - clipEnded.current) / 1000
            : v.currentTime
          : (now - startedAt.current) / 1000
      )
      frame = requestAnimationFrame(tick)
    }
    frame = requestAnimationFrame(tick)
    return () => cancelAnimationFrame(frame)
  }, [])

  // The cell ends after its duration (a clip: when it ends), then holds its still: 255 until a button is pressed.
  const endedRef = useRef(onEnded)
  useEffect(() => {
    endedRef.current = onEnded
  })
  const [played, setPlayed] = useState(false)
  useEffect(() => {
    if (cell.picture?.endsWith(".mp4")) return // the clip's `ended` says so
    const timer = window.setTimeout(
      () => setPlayed(true),
      Math.max(0, cell.duration) * 1000
    )
    return () => window.clearTimeout(timer)
  }, [cell, round])

  // The same cell again (the disc looped it, changing something): from its start, in place, without a reload.
  const [seenRound, setSeenRound] = useState(round)
  if (round !== seenRound) {
    setSeenRound(round)
    setPlayed(false)
    setPressed(false)
    setChoice(null) // the disc's highlight (SPRM 8) again
  }
  const firstRound = useRef(round)
  useEffect(() => {
    if (round === firstRound.current) return
    clipEnded.current = null
    startedAt.current = performance.now()
    const media = video.current ?? audio.current
    if (!media) return
    media.currentTime = 0
    media.play().catch(() => setNeedsTap(true))
  }, [round])
  useEffect(() => {
    if (!played || output.still === 255) return
    const timer = window.setTimeout(
      () => endedRef.current(),
      output.still * 1000
    )
    return () => window.clearTimeout(timer)
  }, [played, output.still])

  // The music (and a clip) start on their own when the browser allows it; otherwise a tap starts them.
  useEffect(() => {
    const media = video.current ?? audio.current
    if (!media) return
    media.play().catch(() => setNeedsTap(true))
  }, [cell])

  // The highlight: the button picked in this highlight, else where it starts (forced, remembered or the first).
  const selected =
    choice &&
    highlight &&
    choice.start === highlight.start &&
    buttons.some((b) => b.number === choice.button)
      ? choice.button
      : initialButton(buttons, highlight, remembered)
  const setSelected = useCallback(
    (button: number) => setChoice({ start: highlight?.start ?? 0, button }),
    [highlight]
  )

  // Picking ends at the highlight's select end (a menu's timeout); only the disc presses then.
  const canPick = selectable(highlight, time, cell.duration)
  const press = useCallback(
    (number: number, byDisc = false) => {
      const button = buttons.find((b) => b.number === number)
      if (!button || pressed || (!byDisc && !canPick)) return
      setSelected(number)
      setPressed(true)
      window.setTimeout(() => onActivate(number, button.command), PRESSED_MS)
    },
    [buttons, pressed, onActivate, setSelected, canPick]
  )

  // The disc presses a button by itself (forced activation) once selecting ends, once per highlight.
  const due = forcedPress(highlight, time, cell.duration)
  const forced = due ? `${highlight?.start}:${due}` : null
  const pressRef = useRef(press)
  useEffect(() => {
    pressRef.current = press
  })
  useEffect(() => {
    if (!forced) return
    const timer = window.setTimeout(
      () => pressRef.current(Number(forced.split(":")[1]), true),
      0
    )
    return () => window.clearTimeout(timer)
  }, [forced])

  /** Highlights a button; false when it was already (or picking is over). */
  const select = useCallback(
    (number: number) => {
      if (!number || number === selected || !canPick) return false
      setSelected(number)
      onSelect(number)
      if (buttons.find((b) => b.number === number)?.autoAction) press(number)
      return true
    },
    [selected, buttons, onSelect, press, setSelected, canPick]
  )

  // Remote-style keys.
  const showChrome = chrome.show
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (ignoresKey(e)) return
      const direction = KEYS[e.key]
      if (direction) {
        e.preventDefault()
        // The D-pad's click in TV mode, as focus moving makes elsewhere.
        if (select(move(buttons, selected, direction)) && tv) click()
      } else if (e.key === "Enter" || e.key === " ") {
        e.preventDefault()
        if (selected) press(selected)
      } else if (e.key === "Escape" || e.key === "Backspace") {
        e.preventDefault()
        onBack()
      } else if (e.key === "m" || e.key === "M" || e.key === "ContextMenu") {
        // M, or ≡ on a controller (TV mode sends it as the context-menu key).
        e.preventDefault()
        onRootMenu()
      } else return
      // A remote's keys bring the chrome up too, as the mouse does.
      showChrome()
    }
    window.addEventListener("keydown", onKey)
    return () => window.removeEventListener("keydown", onKey)
  }, [buttons, selected, select, press, onBack, onRootMenu, showChrome, tv])

  // Draw the overlay with the highlighted button's colours.
  useEffect(() => {
    const c = canvas.current
    const ctx = c?.getContext("2d")
    if (!c || !ctx) return
    if (!overlay || !pixels) {
      ctx.clearRect(0, 0, c.width, c.height)
      return
    }
    const image = ctx.createImageData(storage.width, storage.height)
    const state: ButtonState = selected
      ? { number: selected, activated: pressed }
      : null
    paint(
      image.data,
      storage.width,
      storage.height,
      overlay,
      pixels,
      output.pgc.palette,
      highlight,
      buttons,
      state
    )
    ctx.putImageData(image, 0, 0)
  }, [
    overlay,
    pixels,
    selected,
    pressed,
    highlight,
    buttons,
    output.pgc.palette,
    storage.width,
    storage.height,
  ])

  const pointerType = useRef("mouse")
  const at = (e: React.PointerEvent | React.MouseEvent) => {
    const bounds = box.current?.getBoundingClientRect()
    if (!bounds) return 0
    const point = toStorage(
      rect,
      storage,
      e.clientX - bounds.left,
      e.clientY - bounds.top
    )
    return point ? hit(buttons, point.x, point.y) : 0
  }

  return (
    <div
      ref={box}
      data-testid="disc-menu"
      data-selected={selected || undefined}
      data-cell={output.cell.key ?? undefined}
      className={cn(
        "dark fixed inset-0 bg-black text-white select-none",
        !chrome.shown && "cursor-none"
      )}
      onPointerDown={(e) => {
        pointerType.current = e.pointerType
      }}
      onPointerMove={(e) => {
        chrome.show()
        if (e.pointerType === "mouse") select(at(e))
      }}
      onClick={(e) => {
        const number = at(e)
        if (number) press(number)
        else if (pointerType.current !== "mouse") chrome.show()
      }}
    >
      {cell.picture?.endsWith(".mp4") ? (
        <video
          ref={video}
          src={assetUrl(fileId, cell.picture)}
          playsInline
          loop={loop}
          className="absolute"
          style={{
            left: rect.x,
            top: rect.y,
            width: rect.width,
            height: rect.height,
          }}
          onEnded={() => {
            clipEnded.current = performance.now()
            setPlayed(true)
          }}
        />
      ) : (
        cell.picture && (
          <img
            src={assetUrl(fileId, cell.picture)}
            alt=""
            draggable={false}
            className="absolute"
            style={{
              left: rect.x,
              top: rect.y,
              width: rect.width,
              height: rect.height,
            }}
          />
        )
      )}
      {cell.audio && <audio ref={audio} src={assetUrl(fileId, cell.audio)} />}
      <canvas
        ref={canvas}
        width={storage.width}
        height={storage.height}
        className="pointer-events-none absolute"
        style={{
          left: rect.x,
          top: rect.y,
          width: rect.width,
          height: rect.height,
        }}
      />

      {needsTap && (
        <div className="absolute inset-0 flex items-center justify-center">
          <button
            type="button"
            aria-label="Play"
            data-testid="tap-to-play"
            className="flex size-16 items-center justify-center rounded-full bg-black/60 ring-1 ring-white/20 hover:bg-black/75"
            onClick={(e) => {
              e.stopPropagation()
              setNeedsTap(false)
              void (video.current ?? audio.current)?.play().catch(() => {})
            }}
          >
            <Icon icon={PlayIcon} className="size-8" />
          </button>
        </div>
      )}

      {/* In TV mode the D-pad and A are the disc's: B is Back and ≡ the main menu, so the bar is out of the D-pad's
          reach (focused, A pressed Back instead of the disc's button). */}
      <div
        data-tv-skip={tv || undefined}
        className={cn(
          "absolute inset-x-0 top-0 flex items-center gap-1 bg-linear-to-b from-black/60 to-transparent pt-[max(0.75rem,env(safe-area-inset-top))] pr-[max(0.75rem,env(safe-area-inset-right))] pb-8 pl-[max(0.75rem,env(safe-area-inset-left))]",
          !chrome.shown && "invisible"
        )}
        onClick={(e) => e.stopPropagation()}
      >
        <Button
          variant="ghost"
          size="icon-lg"
          aria-label="Back"
          onClick={onBack}
        >
          <Icon icon={BackIcon} />
        </Button>
        <Button
          variant="ghost"
          size="sm"
          className="ml-auto"
          onClick={onRootMenu}
        >
          <Icon icon={HomeIcon} data-icon="inline-start" />
          Main menu
        </Button>
      </div>
    </div>
  )
}
