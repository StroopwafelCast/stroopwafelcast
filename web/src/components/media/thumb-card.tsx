import { PlaceholderArt } from "@/components/media/placeholder-art"
import { cn } from "@/lib/utils"

/** 16:9 card (episode still or backdrop) with title, subtitle and a progress bar. Fixed box: nothing shifts. */
export function ThumbCard({
  title,
  subtitle,
  imageUrl,
  imageSrcSet,
  progress,
  className,
}: {
  title: string
  subtitle?: string
  imageUrl?: string
  imageSrcSet?: string
  /** 0..1; a bar when between 0 and 1. */
  progress?: number
  className?: string
}) {
  return (
    <div className={cn("group/thumb flex min-w-0 flex-col gap-1", className)}>
      <div className="relative aspect-video overflow-hidden rounded-md bg-muted ring-1 ring-foreground/5 group-hover/thumb:ring-2 group-hover/thumb:ring-ring">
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
