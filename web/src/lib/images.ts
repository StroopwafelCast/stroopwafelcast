import type { ImageRef } from "@/api/client"

/** Width buckets the server renders (ImageStore.Buckets). */
const BUCKETS = [160, 240, 342, 500, 780, 1280, 1920]

function bucket(width: number) {
  return BUCKETS.find((b) => b >= width) ?? BUCKETS[BUCKETS.length - 1]
}

/** URL of an image at (at least) the given CSS width. The hash in the path makes it cache forever. */
export function imageUrl(image: ImageRef, width: number) {
  return `/api/images/${image.id}/${image.hash}?w=${bucket(width)}`
}

/**
 * An image for the lock screen and media keys (Media Session artwork): an absolute URL, as PNG (logos, with their
 * transparency) or JPEG (covers), since GNOME's media notification, which Firefox feeds, can't read WebP.
 */
export function artworkUrl(
  image: ImageRef,
  width: number,
  format: "png" | "jpg"
) {
  return new URL(`${imageUrl(image, width)}&f=${format}`, location.href).href
}

/** 1x/2x srcset for an image shown at a fixed CSS width. */
export function imageSrcSet(image: ImageRef, width: number) {
  const one = bucket(width)
  const two = bucket(width * 2)
  return one === two
    ? `${imageUrl(image, one)} 1x`
    : `${imageUrl(image, one)} 1x, ${imageUrl(image, two)} 2x`
}

/** URL of a guide programme's picture (served and resized by StroopwafelCast) at (at least) the given CSS width. */
export function programmeImageUrl(id: number, width: number) {
  return `/api/livetv/programmes/${id}/image?w=${bucket(width)}`
}

/** 1x/2x srcset for a programme picture shown at a fixed CSS width. */
export function programmeImageSrcSet(id: number, width: number) {
  const one = bucket(width)
  const two = bucket(width * 2)
  return one === two
    ? `${programmeImageUrl(id, one)} 1x`
    : `${programmeImageUrl(id, one)} 1x, ${programmeImageUrl(id, two)} 2x`
}

/** URL of a recording's guide picture (before it has its own) at (at least) the given CSS width. */
export function recordingImageUrl(id: string, width: number) {
  return `/api/recordings/${id}/image?w=${bucket(width)}`
}

/** The server's width bucket for a CSS width (for URLs built elsewhere). */
export function widthBucket(width: number) {
  return bucket(width)
}
