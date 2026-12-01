import { useLayoutEffect, useRef, useState, type ReactNode } from "react"
import { Icon } from "@/components/icon"
import { Button } from "@/components/ui/button"
import { ChevronLeftIcon, ChevronRightIcon } from "@/lib/icons"
import { cn } from "@/lib/utils"

/** How long a chevron click takes to scroll (the app's motion limit). */
const SCROLL_MS = 150

/**
 * A horizontal row (posters, cast) without a visible scrollbar: chevrons on either side page through it, and it still
 * scrolls by touch, trackpad and keyboard. A chevron only shows when there's more that way. Children are `<li>`s. In
 * TV mode the D-pad scrolls it (no chevrons), and coming back into the row lands on the card last focused there.
 */
export function ScrollRow({
  label,
  children,
  className,
}: {
  /** What the row holds, for the list and the chevrons' labels ("Recently added in Films", "Cast"). */
  label: string
  children: ReactNode
  className?: string
}) {
  const ref = useRef<HTMLUListElement>(null)
  const [atStart, setAtStart] = useState(true)
  const [atEnd, setAtEnd] = useState(true)

  const update = () => {
    const el = ref.current
    if (!el) return
    setAtStart(el.scrollLeft <= 1)
    setAtEnd(el.scrollLeft + el.clientWidth >= el.scrollWidth - 1)
  }

  useLayoutEffect(() => {
    const el = ref.current
    if (!el) return
    update()
    const observer = new ResizeObserver(update)
    observer.observe(el)
    return () => observer.disconnect()
  })

  const page = (direction: 1 | -1) => {
    const el = ref.current
    if (!el) return
    const from = el.scrollLeft
    const to = Math.max(
      0,
      Math.min(
        el.scrollWidth - el.clientWidth,
        from + direction * el.clientWidth * 0.8
      )
    )
    if (window.matchMedia("(prefers-reduced-motion: reduce)").matches) {
      el.scrollLeft = to
      return
    }
    const start = performance.now()
    const step = (now: number) => {
      const t = Math.min(1, (now - start) / SCROLL_MS)
      el.scrollLeft = from + (to - from) * (1 - (1 - t) ** 3)
      if (t < 1) requestAnimationFrame(step)
    }
    requestAnimationFrame(step)
  }

  return (
    <div className={cn("relative", className)}>
      {/* Scrolling sideways clips vertically too: pt-1/pb-1 leave room for a card's hover ring, -mt-1 keeps the layout. */}
      <ul
        ref={ref}
        aria-label={label}
        onScroll={update}
        data-tv-row
        className="-mx-4 -mt-1 flex [scrollbar-width:none] gap-3 overflow-x-auto px-4 pt-1 pb-1 tv:-my-3 tv:py-3 [&::-webkit-scrollbar]:hidden"
      >
        {children}
      </ul>
      {!atStart && (
        <Chevron side="left" label={label} onClick={() => page(-1)} />
      )}
      {!atEnd && <Chevron side="right" label={label} onClick={() => page(1)} />}
    </div>
  )
}

function Chevron({
  side,
  label,
  onClick,
}: {
  side: "left" | "right"
  label: string
  onClick: () => void
}) {
  return (
    <>
      {/* A fade over the edge says "more this way" and keeps the chevron readable over a poster. */}
      <div
        aria-hidden
        className={cn(
          "pointer-events-none absolute inset-y-0 w-14 from-background to-transparent tv:hidden",
          side === "left" ? "-left-4 bg-linear-to-r" : "-right-4 bg-linear-to-l"
        )}
      />
      {/* Centred with inset + margin, not a transform: the button's pressed style uses translate and would drop it
          16px between mousedown and mouseup, so the click would land on the poster underneath. */}
      <Button
        size="icon-lg"
        variant="outline"
        aria-label={`Scroll ${label} ${side}`}
        onClick={onClick}
        className={cn(
          "absolute inset-y-0 my-auto rounded-full bg-background/90 shadow-md backdrop-blur-sm hover:bg-muted tv:hidden",
          side === "left" ? "-left-1" : "-right-1"
        )}
      >
        <Icon icon={side === "left" ? ChevronLeftIcon : ChevronRightIcon} />
      </Button>
    </>
  )
}
