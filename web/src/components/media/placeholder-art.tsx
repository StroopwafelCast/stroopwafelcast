import { cn } from "@/lib/utils"

function hash(text: string) {
  let h = 0
  for (let i = 0; i < text.length; i++) h = (h * 31 + text.charCodeAt(i)) | 0
  return Math.abs(h)
}

/** Stand-in for missing artwork: a muted gradient derived from the title, with the title on it. */
export function PlaceholderArt({
  title,
  className,
  showTitle = true,
}: {
  title: string
  className?: string
  showTitle?: boolean
}) {
  const hue = hash(title) % 360
  return (
    <div
      className={cn("flex size-full items-end p-2", className)}
      style={{
        background: `linear-gradient(160deg, oklch(0.42 0.06 ${hue}), oklch(0.22 0.04 ${(hue + 50) % 360}))`,
      }}
    >
      {showTitle && (
        <span className="line-clamp-3 text-xs leading-tight font-semibold text-white/85">
          {title}
        </span>
      )}
    </div>
  )
}
