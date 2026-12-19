/** Where a picture of `aspect` (width / height) sits inside a box when shown whole (object-fit: contain). */
export function containRect(
  boxWidth: number,
  boxHeight: number,
  aspect: number
) {
  if (boxWidth <= 0 || boxHeight <= 0 || aspect <= 0)
    return { x: 0, y: 0, width: 0, height: 0 }
  let width = boxWidth
  let height = boxWidth / aspect
  if (height > boxHeight) {
    height = boxHeight
    width = boxHeight * aspect
  }
  return {
    x: (boxWidth - width) / 2,
    y: (boxHeight - height) / 2,
    width,
    height,
  }
}

/** The part of a video's frame inside its black bars, as fractions of the frame. */
export type PictureArea = {
  x: number
  y: number
  width: number
  height: number
}

/**
 * Where a frame of `aspect` sits inside a box when the picture in it (`area`) is shown whole: its black bars may fall
 * outside the box. Without an area, the frame itself is shown whole.
 */
export function frameRect(
  boxWidth: number,
  boxHeight: number,
  aspect: number,
  area: PictureArea | null
) {
  if (!area || area.width <= 0 || area.height <= 0)
    return containRect(boxWidth, boxHeight, aspect)
  const shown = containRect(
    boxWidth,
    boxHeight,
    (aspect * area.width) / area.height
  )
  const width = shown.width / area.width
  const height = shown.height / area.height
  return {
    x: shown.x - area.x * width,
    y: shown.y - area.y * height,
    width,
    height,
  }
}

/** A point in the box → the disc's storage pixels (720 × 576 for PAL), or null outside the picture. */
export function toStorage(
  rect: { x: number; y: number; width: number; height: number },
  storage: { width: number; height: number },
  x: number,
  y: number
) {
  if (
    x < rect.x ||
    y < rect.y ||
    x > rect.x + rect.width ||
    y > rect.y + rect.height
  )
    return null
  return {
    x: ((x - rect.x) / rect.width) * storage.width,
    y: ((y - rect.y) / rect.height) * storage.height,
  }
}
