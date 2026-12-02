import mark from "@/assets/mark.png"
import wordmark from "@/assets/stroopwafelcast.png"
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

/** The stroopwafel, in front of the name in the sidebar and the TV bar, and on its own in the collapsed sidebar. */
export function LogoMark({ className }: { className?: string }) {
  return (
    <img
      src={mark}
      alt=""
      aria-hidden
      draggable={false}
      className={cn("size-6 shrink-0 select-none", className)}
    />
  )
}
