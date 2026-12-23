import mark from "@/assets/mark.png"
import wordmark from "@/assets/stroopwafelcast.png"
import { useBranding } from "@/lib/branding"
import { cn } from "@/lib/utils"

/** The product's name as a picture: StroopwafelCast in caramel. Size it by height (h-*). */
export function Wordmark({ className }: { className?: string }) {
  return (
    <img
      src={wordmark}
      alt="StroopwafelCast"
      draggable={false}
      className={cn("h-6 w-auto shrink-0 select-none", className)}
    />
  )
}

/** The server's name: the wordmark, or the name an administrator gave it. `text` sizes that one. */
export function ServerName({
  className,
  text = "text-sm",
}: {
  className?: string
  text?: string
}) {
  const { name } = useBranding()
  if (!name) return <Wordmark className={className} />
  return (
    <span
      className={cn(
        "flex min-w-0 items-center font-semibold",
        className,
        "w-auto shrink"
      )}
    >
      <span className={cn("truncate", text)}>{name}</span>
    </span>
  )
}

/** The server's banner, which takes the place of its icon and name; else `children`. */
export function Banner({
  className,
  children,
}: {
  className?: string
  children: React.ReactNode
}) {
  const { banner, name } = useBranding()
  if (!banner) return children
  return (
    <img
      src={banner}
      alt={name ?? "StroopwafelCast"}
      draggable={false}
      data-testid="server-banner"
      className={cn("min-w-0 object-contain select-none", className)}
    />
  )
}

/** The stroopwafel, or the server's own icon: in front of the name in the sidebar and the TV bar, and on its own in the
 * collapsed sidebar. */
export function LogoMark({ className }: { className?: string }) {
  const { icon } = useBranding()
  return (
    <img
      src={icon ?? mark}
      alt=""
      aria-hidden
      draggable={false}
      className={cn("size-6 shrink-0 select-none", className)}
    />
  )
}
