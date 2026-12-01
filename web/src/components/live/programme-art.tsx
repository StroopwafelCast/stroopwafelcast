import { useEffect, useState } from "react"
import type { ImageRef } from "@/api/client"
import { programmeImageSrcSet, programmeImageUrl } from "@/lib/images"
import { cn } from "@/lib/utils"
import { ChannelLogo } from "./channel-logo"

/** Ticks every 30 s, so "now" (progress bars, the now-line) moves on. */
export function useNow(every = 30_000) {
  const [now, setNow] = useState(() => Date.now())
  useEffect(() => {
    const timer = window.setInterval(() => setNow(Date.now()), every)
    return () => window.clearInterval(timer)
  }, [every])
  return now
}

/**
 * A programme's guide picture in a 16:9 box. Guides send posters, squares and stills alike, so the picture is shown
 * whole over a blurred copy of itself, never cropped. Without one (or when it fails), the channel's logo; with one,
 * the logo sits in a corner when `badge` is set. A progress bar along the bottom when `progress` is given.
 */
export function ProgrammeArt({
  programme,
  channel,
  width,
  progress,
  badge,
  className,
}: {
  /** `image`: the picture's URL at a width, when it isn't the guide programme's own (a recording's). */
  programme: {
    id: number | string
    hasImage: boolean
    image?: (width: number) => string
  }
  channel: { name: string; logo?: ImageRef | null }
  /** CSS width it's shown at, for the image size. */
  width: number
  progress?: number
  badge?: boolean
  className?: string
}) {
  const [failed, setFailed] = useState<number | string | null>(null)
  const picture = programme.hasImage && failed !== programme.id
  const at = (w: number) =>
    programme.image
      ? programme.image(w)
      : programmeImageUrl(Number(programme.id), w)
  const src = at(width)
  const srcSet = programme.image
    ? `${at(width)} 1x, ${at(width * 2)} 2x`
    : programmeImageSrcSet(Number(programme.id), width)
  return (
    <div
      className={cn(
        "relative aspect-video overflow-hidden rounded-md bg-muted",
        className
      )}
    >
      {picture ? (
        <>
          <img
            src={src}
            alt=""
            aria-hidden
            loading="lazy"
            decoding="async"
            className="absolute inset-0 size-full scale-110 object-cover opacity-50 blur-xl"
          />
          <img
            src={src}
            srcSet={srcSet}
            alt=""
            loading="lazy"
            decoding="async"
            onError={() => setFailed(programme.id)}
            className="relative size-full object-contain"
          />
          {badge && (
            <ChannelLogo
              channel={channel}
              className="absolute bottom-2 left-2 h-6 w-10 bg-black/60 dark:bg-black/60"
            />
          )}
        </>
      ) : channel.logo ? (
        <div className="flex size-full items-center justify-center p-6">
          <ChannelLogo
            channel={channel}
            className="size-full bg-transparent p-0 dark:bg-transparent"
          />
        </div>
      ) : (
        <div className="flex size-full items-center justify-center p-4 text-center text-sm font-semibold text-muted-foreground">
          {channel.name}
        </div>
      )}
      {progress !== undefined && (
        <div className="absolute inset-x-0 bottom-0 h-1 bg-black/50">
          <div
            className="h-full bg-primary"
            style={{ width: `${progress * 100}%` }}
          />
        </div>
      )}
    </div>
  )
}
