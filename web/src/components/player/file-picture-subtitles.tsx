import { useEffect, useState, type RefObject } from "react"
import { fetchClient } from "@/api/client"
import type { components } from "@/api/schema"
import { containRect } from "@/components/disc/picture-rect"
import { problemMessage } from "@/components/metadata/use-refresh-item"
import { mergeUnits, unitAt } from "./disc-subtitles"
import { placeUnit, type Rect } from "./picture-units"

type Unit = components["schemas"]["PictureUnit"]

/** How long to wait before asking again for what's still being read out of the file. */
const POLL_MS = 5000

const NONE: Unit[] = []

/**
 * A file's picture subtitles (PGS, DVD) drawn by the player, so picking them never restarts the stream: the server
 * sends them as pictures placed on the frame they were authored for (`/subtitles/{key}/pictures`), page by page while
 * it reads them out of the file (`onState` says "preparing" until they're all there, "ready", or why they failed).
 */
export function FilePictureSubtitles({
  fileId,
  trackKey,
  video,
  offset,
  videoRef,
  onState,
}: {
  fileId: string
  trackKey: string
  /** The file's coded size, which the frame is fitted to. */
  video: { width: number; height: number }
  /** The playing stream's start in the file (the element's time 0). */
  offset: number
  videoRef: RefObject<HTMLVideoElement | null>
  onState: (key: string, state: string) => void
}) {
  const [read, setRead] = useState<{
    key: string
    units: Unit[]
    frame: { width: number; height: number }
  }>({ key: trackKey, units: [], frame: { width: 1920, height: 1080 } })
  const units = read.key === trackKey ? read.units : NONE

  useEffect(() => {
    let cancelled = false
    let timer = 0
    let next = 0
    const ask = async () => {
      const { data, error } = await fetchClient
        .GET("/api/files/{id}/subtitles/{key}/pictures", {
          params: {
            path: { id: fileId, key: trackKey },
            query: { offset: next },
          },
        })
        .catch(() => ({ data: undefined, error: undefined }))
      if (cancelled) return
      if (error) {
        onState(
          trackKey,
          problemMessage(error, "Couldn't load these subtitles.")
        )
        return
      }
      if (data) {
        next = data.next
        setRead((r) => ({
          key: trackKey,
          units: mergeUnits(r.key === trackKey ? r.units : [], data.units),
          frame: { width: data.width, height: data.height },
        }))
        onState(trackKey, data.complete ? "ready" : "preparing")
        if (data.complete) return
      }
      // A full page: more is there already. Otherwise the server is still reading the file (or was busy).
      timer = window.setTimeout(
        () => void ask(),
        data && data.units.length > 0 ? 0 : POLL_MS
      )
    }
    void ask()
    return () => {
      cancelled = true
      window.clearTimeout(timer)
    }
  }, [fileId, trackKey, onState])

  // Where the picture is in the element (shown whole).
  const [box, setBox] = useState<{
    picture: Rect
    width: number
    height: number
  }>({
    picture: { x: 0, y: 0, width: 0, height: 0 },
    width: 0,
    height: 0,
  })
  useEffect(() => {
    const v = videoRef.current
    if (!v) return
    const measure = () =>
      setBox({
        picture:
          v.videoWidth > 0
            ? containRect(
                v.clientWidth,
                v.clientHeight,
                v.videoWidth / v.videoHeight
              )
            : { x: 0, y: 0, width: 0, height: 0 },
        width: v.clientWidth,
        height: v.clientHeight,
      })
    measure()
    const observer = new ResizeObserver(measure)
    observer.observe(v)
    v.addEventListener("loadedmetadata", measure)
    v.addEventListener("resize", measure)
    return () => {
      observer.disconnect()
      v.removeEventListener("loadedmetadata", measure)
      v.removeEventListener("resize", measure)
    }
  }, [videoRef])

  // The unit on screen, looked up every frame; React only hears of a change.
  const [shown, setShown] = useState<Unit | null>(null)
  useEffect(() => {
    let frame = 0
    let last: Unit | null = null
    const tick = () => {
      const v = videoRef.current
      const unit = v ? unitAt(units, offset + v.currentTime, false) : null
      if (unit !== last) {
        last = unit
        setShown(unit)
      }
      frame = requestAnimationFrame(tick)
    }
    frame = requestAnimationFrame(tick)
    return () => cancelAnimationFrame(frame)
  }, [units, offset, videoRef])

  if (!shown || box.picture.width <= 0) return null
  const at = placeUnit(shown, read.frame, video, box.picture, box)
  return (
    <img
      alt=""
      aria-hidden
      data-testid="picture-subtitle"
      src={`data:image/png;base64,${shown.png}`}
      className="pointer-events-none absolute select-none"
      style={{ left: at.x, top: at.y, width: at.width, height: at.height }}
    />
  )
}
