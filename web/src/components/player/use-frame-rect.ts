import { useEffect, useState, type RefObject } from "react"
import {
  containRect,
  frameRect,
  type PictureArea,
} from "@/components/disc/picture-rect"
import type { Rect } from "./picture-units"

const NOWHERE: Rect = { x: 0, y: 0, width: 0, height: 0 }

/**
 * Where the video's frame is in the player (`frame`, with its black bars outside where `area` leaves room), the
 * player's size, and the CSS transform that takes the video there from where `object-fit: contain` puts it.
 */
export function useFrameRect(
  videoRef: RefObject<HTMLVideoElement | null>,
  area: PictureArea | null,
  /** Whether the video element is there (a failure takes it away). */
  mounted: boolean
) {
  const [size, setSize] = useState({ width: 0, height: 0, aspect: 0 })
  useEffect(() => {
    const v = videoRef.current
    if (!mounted || !v) return
    const measure = () =>
      setSize((s) => {
        const width = v.clientWidth
        const height = v.clientHeight
        // No picture between two streams: the last one's shape stays, so the video doesn't jump.
        const aspect =
          v.videoHeight > 0 ? v.videoWidth / v.videoHeight : s.aspect
        return s.width === width && s.height === height && s.aspect === aspect
          ? s
          : { width, height, aspect }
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
  }, [videoRef, mounted])
  const { width, height, aspect } = size
  const frame = aspect > 0 ? frameRect(width, height, aspect, area) : NOWHERE
  const whole = containRect(width, height, aspect)
  const scale = whole.width > 0 ? frame.width / whole.width : 1
  return {
    frame,
    box: { width, height },
    transform:
      area && whole.width > 0
        ? `translate(${frame.x - whole.x * scale}px, ${frame.y - whole.y * scale}px) scale(${scale})`
        : undefined,
  }
}
