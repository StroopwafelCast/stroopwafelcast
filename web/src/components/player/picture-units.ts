/** A rectangle in CSS pixels. */
export type Rect = { x: number; y: number; width: number; height: number }

/**
 * A line's top, moved as little as keeps it on screen, a little off the lower edge; one taller than the screen keeps its
 * bottom, where the text is.
 */
export function keptInside(top: number, height: number, screen: number) {
  return Math.min(Math.max(0, top), screen * 0.97 - height)
}

/**
 * Where a picture subtitle lands on screen. `unit` is placed on the `frame` it was authored for (a Blu-ray's 1920 ×
 * 1080, a DVD's 720 × 576), `video` is the file's coded size, shown at `picture` inside the player's `box`.
 *
 * The frame is brought to the video's scale (a film encoded smaller, or cropped to its picture, keeps its frame's
 * proportions) and centred on it, so a cropped film's lines sit below its picture as authored; the video's coded pixels
 * are then stretched onto the picture (non-square DVD pixels too). Last, the unit is kept inside the box, so a line
 * under a wide film on a narrow screen isn't cut off.
 */
export function placeUnit(
  unit: Rect,
  frame: { width: number; height: number },
  video: { width: number; height: number },
  picture: Rect,
  box: { width: number; height: number }
): Rect {
  if (
    frame.width <= 0 ||
    frame.height <= 0 ||
    video.width <= 0 ||
    video.height <= 0
  )
    return { x: 0, y: 0, width: 0, height: 0 }
  // Frame pixels per coded pixel: the frame fitted around the video, which it covers along one side.
  const k = Math.min(frame.width / video.width, frame.height / video.height)
  const left = (frame.width / k - video.width) / 2
  const top = (frame.height / k - video.height) / 2
  const sx = picture.width / video.width
  const sy = picture.height / video.height
  const width = (unit.width / k) * sx
  const height = (unit.height / k) * sy
  const x = picture.x + (unit.x / k - left) * sx
  const y = picture.y + (unit.y / k - top) * sy
  return {
    x: Math.max(0, Math.min(x, box.width - width)),
    y: keptInside(y, height, box.height),
    width,
    height,
  }
}
