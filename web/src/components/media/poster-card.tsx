import type { ItemSummary } from "@/api/client"
import { Icon } from "@/components/icon"
import { PlaceholderArt } from "@/components/media/placeholder-art"
import { CheckIcon, FavouriteIcon } from "@/lib/icons"
import { cn } from "@/lib/utils"

export type PosterCardProps = {
  title: string
  subtitle?: string
  imageUrl?: string
  imageSrcSet?: string
  /** 0..1 playback progress; shows a bar when between 0 and 1. */
  progress?: number
  played?: boolean
  /** Unplayed episodes of a show or season that's partly watched; shown instead of the check. */
  unplayedCount?: number
  /** A red heart, left of the played check. */
  favorite?: boolean
  className?: string
}

/**
 * What a poster shows for an item: a heart when it's a favourite; a check when it's played, or for a show or season
 * that's partly watched, the number of episodes left. Untouched shows show nothing, so a fresh library isn't covered
 * in counts.
 */
export function posterState(item: ItemSummary) {
  const partly = (item.playedCount ?? 0) > 0 && (item.unplayedCount ?? 0) > 0
  return {
    played: item.played,
    unplayedCount: partly ? (item.unplayedCount ?? undefined) : undefined,
    favorite: item.isFavorite,
    progress: item.progress ?? undefined,
  }
}

/**
 * The played check and the episodes-left count: like the favourite heart, an outline a shade darker than the badge and
 * a faint shadow, so they stay visible on any poster.
 */
const BADGE =
  "flex items-center justify-center rounded-full bg-primary text-primary-foreground ring-1 ring-black/25 drop-shadow-[0_1px_1px_rgb(0_0_0/0.35)]"

/** 2:3 poster with title below. Fixed aspect box so nothing shifts while the image loads. */
export function PosterCard({
  title,
  subtitle,
  imageUrl,
  imageSrcSet,
  progress,
  played,
  unplayedCount,
  favorite,
  className,
}: PosterCardProps) {
  return (
    <div className={cn("group/poster flex min-w-0 flex-col gap-1", className)}>
      <div className="relative aspect-2/3 overflow-hidden rounded-md bg-muted ring-1 ring-foreground/5 group-hover/poster:ring-2 group-hover/poster:ring-ring">
        {imageUrl ? (
          <img
            src={imageUrl}
            srcSet={imageSrcSet}
            alt=""
            loading="lazy"
            decoding="async"
            className="size-full object-cover"
          />
        ) : (
          <PlaceholderArt title={title} />
        )}
        <div className="absolute top-1 right-1 flex items-center gap-1">
          {favorite && (
            // Filled red with a darker red outline (and a faint shadow), so it stands out on a red poster too.
            <span title="Favourite" className="flex">
              <Icon
                icon={FavouriteIcon}
                className="size-4.5 fill-red-500 text-red-700 drop-shadow-[0_1px_1px_rgb(0_0_0/0.35)]"
                strokeWidth={1.75}
              />
            </span>
          )}
          {unplayedCount ? (
            <span
              className={cn(
                BADGE,
                "h-4.5 min-w-4.5 px-1 text-[0.625rem] font-semibold tabular-nums"
              )}
              title={`${unplayedCount} unplayed`}
            >
              {unplayedCount}
            </span>
          ) : (
            played && (
              <span className={cn(BADGE, "size-4.5")} title="Played">
                <Icon icon={CheckIcon} className="size-3" strokeWidth={3} />
              </span>
            )
          )}
        </div>
        {progress !== undefined && progress > 0 && progress < 1 && (
          <div className="absolute inset-x-0 bottom-0 h-1 bg-black/50">
            <div
              className="h-full bg-primary"
              style={{ width: `${progress * 100}%` }}
            />
          </div>
        )}
      </div>
      <div className="min-w-0 px-0.5">
        <p className="truncate text-xs font-medium" title={title}>
          {title}
        </p>
        {subtitle && (
          <p className="truncate text-[0.6875rem] text-muted-foreground">
            {subtitle}
          </p>
        )}
      </div>
    </div>
  )
}
