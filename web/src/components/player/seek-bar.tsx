import { useEffect, useLayoutEffect, useRef, useState } from "react"
import { formatClock } from "@/lib/format"
import { useTv } from "@/lib/tv/tv-mode"
import { cn } from "@/lib/utils"
import type { Thumbnail } from "./trickplay"

/**
 * The player's timeline: played, buffered, a tooltip under the pointer (with the moment's thumbnail when the video has
 * seek previews), and dragging that only commits on release (a converted stream restarts on every seek, so moving the
 * thumb mustn't seek). No animation. In TV mode it takes the D-pad's focus: ←/→ move a target (10 s a step, then 30 and
 * 60 while held) with its thumbnail, and A or a second without moving seeks there.
 */
export function SeekBar({
  position,
  duration,
  buffered,
  onSeek,
  onDrag,
  label = formatClock,
  valueText,
  marks = [],
  preview,
}: {
  position: number
  duration: number
  buffered: number
  onSeek: (seconds: number) => void
  /** While dragging: where the thumb is, or null when let go. */
  onDrag?: (seconds: number | null) => void
  /** The tooltip for a point (live TV: "−12:30" behind live). */
  label?: (seconds: number) => string
  valueText?: (seconds: number) => string
  /** Points to mark on the track (chapter starts), in seconds. */
  marks?: number[]
  /** Seek previews: the thumbnail for a point, and every sheet made (loaded once the bar is first used). */
  preview?: { at: (seconds: number) => Thumbnail | null; sheets: string[] }
}) {
  const ref = useRef<HTMLDivElement>(null)
  const tipRef = useRef<HTMLDivElement>(null)
  const [hover, setHover] = useState<number | null>(null)
  const [drag, setDrag] = useState<number | null>(null)
  const { loaded, want } = useSheets()
  const tv = useTv()
  const commit = useRef(0)
  const held = useRef({ last: 0, streak: 0 })
  useEffect(() => () => window.clearTimeout(commit.current), [])

  const at = (clientX: number) => {
    const box = ref.current!.getBoundingClientRect()
    return Math.min(1, Math.max(0, (clientX - box.left) / box.width)) * duration
  }
  const pct = (seconds: number) =>
    `${duration > 0 ? Math.min(100, (seconds / duration) * 100) : 0}%`
  const shown = drag ?? position
  const tip = drag ?? hover
  const thumb = tip !== null ? (preview?.at(tip) ?? null) : null
  const picture = thumb && loaded.has(thumb.url) ? thumb : null

  /** The sheet under the pointer first, then the rest, so the next moves find theirs loaded. */
  const look = (t: number) => {
    if (!preview) return
    const sheet = preview.at(t)?.url
    if (sheet) want(sheet)
    for (const url of preview.sheets) want(url)
  }

  const seekTo = (t: number) => {
    window.clearTimeout(commit.current)
    setDrag(null)
    onDrag?.(null)
    onSeek(t)
  }
  const scrub = (direction: 1 | -1) => {
    const now = performance.now()
    const h = held.current
    h.streak = now - h.last < 400 ? h.streak + 1 : 0
    h.last = now
    const step = h.streak > 20 ? 60 : h.streak > 6 ? 30 : 10
    const t = Math.min(
      duration,
      Math.max(0, (drag ?? position) + direction * step)
    )
    look(t)
    setDrag(t)
    onDrag?.(t)
    window.clearTimeout(commit.current)
    commit.current = window.setTimeout(() => seekTo(t), 1000)
  }

  // The tooltip stays inside the bar at its ends (a thumbnail is wide): placed by hand once it's measured.
  useLayoutEffect(() => {
    const bar = ref.current
    const box = tipRef.current
    if (!bar || !box || tip === null) return
    const width = bar.clientWidth
    const half = box.offsetWidth / 2
    const center =
      duration > 0 ? (Math.min(tip, duration) / duration) * width : 0
    box.style.left = `${Math.min(Math.max(center, half), Math.max(half, width - half))}px`
  }, [tip, duration, picture])

  return (
    <div
      ref={ref}
      role="slider"
      aria-label="Seek"
      aria-valuemin={0}
      aria-valuemax={Math.round(duration)}
      aria-valuenow={Math.round(shown)}
      aria-valuetext={
        valueText?.(shown) ??
        `${formatClock(shown)} of ${formatClock(duration)}`
      }
      data-testid="seek-bar"
      tabIndex={tv ? 0 : undefined}
      onKeyDown={
        tv
          ? (e) => {
              if (e.key === "ArrowLeft" || e.key === "ArrowRight") {
                e.preventDefault()
                scrub(e.key === "ArrowRight" ? 1 : -1)
              } else if (e.key === "Enter" && drag !== null) {
                e.preventDefault()
                seekTo(drag)
              }
            }
          : undefined
      }
      onBlur={() => {
        if (!tv || drag === null) return
        window.clearTimeout(commit.current)
        setDrag(null)
        onDrag?.(null)
      }}
      className="group/seek relative flex h-5 cursor-pointer touch-none items-center"
      onPointerDown={(e) => {
        e.currentTarget.setPointerCapture(e.pointerId)
        const t = at(e.clientX)
        look(t)
        setDrag(t)
        onDrag?.(t)
      }}
      onPointerMove={(e) => {
        const t = at(e.clientX)
        look(t)
        setHover(t)
        if (drag !== null) {
          setDrag(t)
          onDrag?.(t)
        }
      }}
      onPointerUp={(e) => {
        if (drag === null) return
        const t = at(e.clientX)
        setDrag(null)
        onDrag?.(null)
        onSeek(t)
      }}
      onPointerCancel={() => {
        setDrag(null)
        onDrag?.(null)
      }}
      onPointerLeave={() => setHover(null)}
    >
      <div
        className={cn(
          "relative h-1 w-full overflow-hidden rounded-full bg-white/20 group-hover/seek:h-1.5",
          drag !== null && "h-1.5"
        )}
      >
        <div
          className="absolute inset-y-0 left-0 bg-white/35"
          style={{ width: pct(buffered) }}
        />
        <div
          className="absolute inset-y-0 left-0 bg-primary"
          style={{ width: pct(shown) }}
        />
        {marks.map((m) => (
          <div
            key={m}
            className="absolute inset-y-0 w-0.5 -translate-x-1/2 bg-black/70"
            style={{ left: pct(m) }}
            data-testid="chapter-mark"
          />
        ))}
      </div>
      <div
        className={cn(
          "pointer-events-none absolute top-1/2 size-3 -translate-x-1/2 -translate-y-1/2 rounded-full bg-primary opacity-0 shadow group-hover/seek:opacity-100",
          drag !== null && "opacity-100"
        )}
        style={{ left: pct(shown) }}
      />
      {tip !== null && (
        <div
          ref={tipRef}
          className="pointer-events-none absolute bottom-full mb-2 flex -translate-x-1/2 flex-col items-center overflow-hidden rounded bg-black/85 text-[0.6875rem] text-white tabular-nums"
          style={{ left: pct(tip) }}
        >
          {picture && (
            <div
              data-testid="seek-preview"
              className="w-60 pointer-coarse:w-40"
              style={{
                aspectRatio: `${picture.width} / ${picture.height}`,
                backgroundImage: `url("${picture.url}")`,
                backgroundSize: `${(picture.sheetWidth / picture.width) * 100}% ${(picture.sheetHeight / picture.height) * 100}%`,
                backgroundPosition: `${along(picture.x, picture.sheetWidth, picture.width)} ${along(picture.y, picture.sheetHeight, picture.height)}`,
              }}
            />
          )}
          <span className="px-1.5 py-0.5">{label(tip)}</span>
        </div>
      )}
    </div>
  )
}

/** A tile's offset in a sheet as a background position percentage (which counts against the room left over). */
function along(offset: number, sheet: number, tile: number) {
  return sheet > tile ? `${(offset / (sheet - tile)) * 100}%` : "0%"
}

/** Sheets of thumbnails, loaded and decoded once: a thumbnail shows only when its sheet is ready (never a blank box). */
function useSheets() {
  const asked = useRef(new Set<string>())
  const [loaded, setLoaded] = useState<ReadonlySet<string>>(() => new Set())
  const want = (url: string) => {
    if (asked.current.has(url)) return
    asked.current.add(url)
    const image = new Image()
    image.src = url
    image.decode().then(
      () => setLoaded((all) => new Set(all).add(url)),
      () => asked.current.delete(url) // asked again on the next move
    )
  }
  return { loaded, want }
}
