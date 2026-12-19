import { useEffect, useRef, useState, type RefObject } from "react"
import { fetchClient } from "@/api/client"
import { decodePixels, paint } from "@/components/disc/overlay"
import { mergeUnits, unitAt, type DiscUnit } from "./disc-subtitles"
import { keptInside, type Rect } from "./picture-units"

const NONE: DiscUnit[] = []
const NO_PALETTE: string[] = []

/** How often the units read so far are asked for again while the server is still reading the title. */
const POLL_MS = 5000

/**
 * A DVD title's subtitles drawn by the player (not on the iPhone, where the transcode draws them in): the units the
 * server reads out of the title, painted on a canvas over the picture like the disc menu's overlay. The first ask
 * starts the server reading from where the player is; until it's done, the rest is asked for every 5 s.
 */
export function PictureSubtitles({
  fileId,
  title,
  angle,
  stream,
  forcedOnly,
  storage,
  picture,
  box,
  videoRef,
}: {
  fileId: string
  title: string
  angle: number
  /** The logical subpicture stream. */
  stream: number
  /** Only the disc's forced units (subtitles off, as a DVD player does). */
  forcedOnly: boolean
  /** The disc's storage frame (720 × 576 for PAL): the units' coordinates. */
  storage: { width: number; height: number }
  /** Where the video's frame is in the player, and the player's size (useFrameRect). */
  picture: Rect
  box: { width: number; height: number }
  videoRef: RefObject<HTMLVideoElement | null>
}) {
  const key = `${fileId}:${title}:${angle}:${stream}`
  const [read, setRead] = useState<{
    key: string
    units: DiscUnit[]
    palette: string[]
  }>({ key, units: [], palette: [] })
  const units = read.key === key ? read.units : NONE
  const palette = read.key === key ? read.palette : NO_PALETTE

  useEffect(() => {
    let cancelled = false
    let timer = 0
    let offset = 0
    const ask = async () => {
      const { data } = await fetchClient.GET("/api/discs/{fileId}/subtitles", {
        params: {
          path: { fileId },
          query: {
            title,
            stream,
            angle,
            from: videoRef.current?.currentTime ?? 0,
            offset,
          },
        },
      })
      if (cancelled || !data) return
      offset = data.next
      setRead((r) => ({
        key,
        units: mergeUnits(r.key === key ? r.units : [], data.units),
        palette: [...data.palette],
      }))
      if (!data.complete) timer = window.setTimeout(() => void ask(), POLL_MS)
    }
    void ask()
    return () => {
      cancelled = true
      window.clearTimeout(timer)
    }
  }, [fileId, title, stream, angle, key, videoRef])

  const canvas = useRef<HTMLCanvasElement>(null)
  const [line, setLine] = useState<DiscUnit | null>(null)

  // The unit on screen, painted when it changes.
  useEffect(() => {
    const c = canvas.current?.getContext("2d")
    if (!c) return
    let frame = 0
    let shown: DiscUnit | null | undefined
    const image = c.createImageData(storage.width, storage.height)
    const tick = () => {
      const v = videoRef.current
      const unit = v ? unitAt(units, v.currentTime, forcedOnly) : null
      if (unit !== shown) {
        shown = unit
        setLine(unit)
        if (unit) {
          paint(
            image.data,
            storage.width,
            storage.height,
            unit,
            decodePixels(unit.pixels, unit.width * unit.height),
            palette,
            null,
            [],
            null
          )
          c.putImageData(image, 0, 0)
        } else c.clearRect(0, 0, storage.width, storage.height)
      }
      frame = requestAnimationFrame(tick)
    }
    frame = requestAnimationFrame(tick)
    return () => cancelAnimationFrame(frame)
  }, [units, palette, forcedOnly, storage.width, storage.height, videoRef])

  // A line in a black bar that's out of view moves with the whole canvas.
  const scale = picture.height / storage.height
  const top = line ? picture.y + line.y * scale : 0
  const shift = line
    ? keptInside(top, line.height * scale, box.height) - top
    : 0

  return (
    <canvas
      ref={canvas}
      width={storage.width}
      height={storage.height}
      aria-hidden
      data-testid="disc-subtitles"
      className="pointer-events-none absolute"
      style={{
        left: picture.x,
        top: picture.y + shift,
        width: picture.width,
        height: picture.height,
      }}
    />
  )
}
