import type { ImageRef, ProgrammeSummary } from "@/api/client"
import { imageSrcSet, imageUrl } from "@/lib/images"
import { cn } from "@/lib/utils"

/** How far into a programme `now` (ms) is, 0..1. */
export function programmeProgress(
  programme: Pick<ProgrammeSummary, "start" | "end">,
  now: number
) {
  const start = new Date(programme.start).getTime()
  const end = new Date(programme.end).getTime()
  if (end <= start) return 0
  return Math.min(1, Math.max(0, (now - start) / (end - start)))
}

/** "RTV Drenthe" → "RD": shown when a channel has no logo. */
function initials(name: string) {
  const words = name
    .replace(/[^\p{L}\p{N} ]/gu, " ")
    .split(/\s+/)
    .filter(Boolean)
  return (
    words.length > 1 ? words[0][0] + words[1][0] : (words[0] ?? "?").slice(0, 2)
  ).toUpperCase()
}

/**
 * A channel's logo on a neutral tile, kept whole (logos come in every shape) with rounded corners, or its initials
 * without one. The tile reserves its size, so nothing moves when the image arrives.
 */
export function ChannelLogo({
  channel,
  className,
}: {
  channel: { name: string; logo?: ImageRef | null }
  className?: string
}) {
  return (
    <span
      className={cn(
        "flex shrink-0 items-center justify-center overflow-hidden rounded-md bg-white/10 p-0.5 dark:bg-white/10",
        className
      )}
    >
      {channel.logo ? (
        <img
          src={imageUrl(channel.logo, 160)}
          srcSet={imageSrcSet(channel.logo, 80)}
          alt=""
          loading="lazy"
          className="max-h-full max-w-full rounded-sm object-contain"
        />
      ) : (
        <span className="text-[0.625rem] font-semibold text-muted-foreground">
          {initials(channel.name)}
        </span>
      )}
    </span>
  )
}
