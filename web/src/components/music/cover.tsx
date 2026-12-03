import { useState } from "react"
import type { ImageRef } from "@/api/client"
import { Icon } from "@/components/icon"
import { PlaceholderArt } from "@/components/media/placeholder-art"
import { ArtistIcon } from "@/lib/icons"
import { imageSrcSet, imageUrl } from "@/lib/images"
import { cn } from "@/lib/utils"

/**
 * Whether a picture's `src` may be shown: not once it failed to load (a cover the server couldn't get answers 404), so
 * the placeholder shows instead of an empty box. Another `src` gets its own try.
 */
function useLoads(src: string | null) {
  const [failed, setFailed] = useState<string | null>(null)
  return { ok: src !== null && src !== failed, onError: () => setFailed(src) }
}

/** An album's square cover at a CSS width (srcset for 2x); a gradient with the title without one. Fixed box: no shift. */
export function Cover({
  image,
  title,
  width,
  className,
  showTitle = false,
}: {
  image: ImageRef | null | undefined
  title: string
  width: number
  className?: string
  showTitle?: boolean
}) {
  const src = image ? imageUrl(image, width) : null
  const { ok, onError } = useLoads(src)
  return (
    <div
      className={cn(
        "relative aspect-square shrink-0 overflow-hidden rounded-sm bg-muted",
        className
      )}
    >
      {image && ok ? (
        <img
          src={src!}
          srcSet={imageSrcSet(image, width)}
          alt=""
          loading="lazy"
          decoding="async"
          onError={onError}
          className="size-full object-cover"
        />
      ) : (
        <PlaceholderArt title={title} showTitle={showTitle} />
      )}
    </div>
  )
}

/** An artist's round picture (theirs, else an album's cover), or the microphone. */
export function ArtistPicture({
  image,
  width,
  className,
}: {
  image: ImageRef | null | undefined
  width: number
  className?: string
}) {
  const src = image ? imageUrl(image, width) : null
  const { ok, onError } = useLoads(src)
  return (
    <div
      className={cn(
        "relative flex aspect-square shrink-0 items-center justify-center overflow-hidden rounded-full bg-muted",
        className
      )}
    >
      {image && ok ? (
        <img
          src={src!}
          srcSet={imageSrcSet(image, width)}
          alt=""
          loading="lazy"
          decoding="async"
          onError={onError}
          className="size-full object-cover"
        />
      ) : (
        <Icon icon={ArtistIcon} className="size-1/3 text-muted-foreground" />
      )}
    </div>
  )
}

/** The cover, blurred and dimmed, behind the page from lg up (like an item's backdrop). */
export function CoverBackdrop({ url }: { url: string }) {
  const { ok, onError } = useLoads(url)
  if (!ok) return null
  return (
    <div
      aria-hidden
      className="pointer-events-none fixed inset-0 -z-10 hidden overflow-hidden bg-background lg:block"
    >
      <img
        src={url}
        alt=""
        onError={onError}
        className="size-full scale-110 object-cover opacity-20 blur-3xl"
      />
      <div className="absolute inset-0 bg-linear-to-b from-background/0 via-background/60 to-background" />
    </div>
  )
}
