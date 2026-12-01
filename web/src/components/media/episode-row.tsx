import { Icon } from "@/components/icon"
import { PlaceholderArt } from "@/components/media/placeholder-art"
import { CheckIcon, PlayIcon } from "@/lib/icons"
import { cn } from "@/lib/utils"

export type EpisodeRowProps = {
  number: string
  title: string
  overview?: string
  runtimeMinutes?: number
  airDate?: string
  stillUrl?: string
  stillSrcSet?: string
  progress?: number
  played?: boolean
  /** Shown at the end of the row, above any link laid over it (e.g. a played toggle). */
  end?: React.ReactNode
  /** A link that plays the episode, laid over the still (above any link over the row). */
  play?: React.ReactElement
  className?: string
}

/** Compact episode list row: 16:9 still, number + title, meta line, two-line overview. */
export function EpisodeRow({
  number,
  title,
  overview,
  runtimeMinutes,
  airDate,
  stillUrl,
  stillSrcSet,
  progress,
  played,
  end,
  play,
  className,
}: EpisodeRowProps) {
  return (
    <div
      className={cn(
        "group/episode flex gap-3 rounded-md p-1.5 group-hover/episode:bg-muted/60 hover:bg-muted/60",
        className
      )}
    >
      <div
        className={cn(
          "relative aspect-video w-36 shrink-0 overflow-hidden rounded bg-muted",
          play && "z-[2]"
        )}
      >
        {stillUrl ? (
          <img
            src={stillUrl}
            srcSet={stillSrcSet}
            alt=""
            loading="lazy"
            decoding="async"
            className="size-full object-cover"
          />
        ) : (
          <PlaceholderArt title={title} showTitle={false} />
        )}
        {play ?? (
          <span className="absolute inset-0 hidden items-center justify-center bg-black/40 group-hover/episode:flex">
            <Icon icon={PlayIcon} className="size-6 text-white" />
          </span>
        )}
        {progress !== undefined && progress > 0 && progress < 1 && (
          <div className="absolute inset-x-0 bottom-0 h-0.5 bg-black/50">
            <div
              className="h-full bg-primary"
              style={{ width: `${progress * 100}%` }}
            />
          </div>
        )}
      </div>
      <div className="flex min-w-0 flex-1 flex-col gap-0.5 py-0.5">
        <div className="flex items-baseline gap-2">
          <span className="shrink-0 text-xs font-medium text-muted-foreground tabular-nums">
            {number}
          </span>
          <span className="truncate text-xs font-medium">{title}</span>
          {played && (
            <Icon
              icon={CheckIcon}
              className="size-3.5 shrink-0 text-primary"
              strokeWidth={2.5}
            />
          )}
        </div>
        <div className="flex gap-2 text-[0.6875rem] text-muted-foreground">
          {runtimeMinutes !== undefined && <span>{runtimeMinutes} min</span>}
          {airDate && <span>{airDate}</span>}
        </div>
        {overview && (
          <p className="line-clamp-2 text-xs/relaxed text-muted-foreground">
            {overview}
          </p>
        )}
      </div>
      {end && <div className="relative z-[2] shrink-0 self-center">{end}</div>}
    </div>
  )
}
