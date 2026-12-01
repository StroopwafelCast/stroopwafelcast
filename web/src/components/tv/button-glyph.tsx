import { cn } from "@/lib/utils"

export type ControllerButton =
  "A" | "B" | "X" | "Y" | "LB" | "RB" | "LT" | "RT" | "LS"

/** Xbox's colours for its face buttons. */
const COLOR: Partial<Record<ControllerButton, string>> = {
  A: "text-green-400",
  B: "text-red-400",
  X: "text-sky-400",
  Y: "text-yellow-400",
}

/**
 * A controller button's glyph, as games show what a button does there (TV mode only: hidden elsewhere). A face button
 * with `progress` gets a ring that fills while it's held.
 */
export function ButtonGlyph({
  button,
  progress,
  className,
}: {
  button: ControllerButton
  progress?: number
  className?: string
}) {
  if (button === "LS") return <StickGlyph side="L" className={className} />
  const face = button.length === 1
  return (
    <span
      aria-hidden
      className={cn(
        "relative hidden shrink-0 items-center justify-center bg-black/70 leading-none font-bold ring-1 ring-white/25 tv:inline-flex",
        face
          ? "size-[1.45em] rounded-full text-[0.85em]"
          : "h-[1.45em] rounded-md px-[0.4em] text-[0.7em] text-white",
        COLOR[button],
        className
      )}
    >
      {button}
      {face && !!progress && (
        <svg
          viewBox="0 0 36 36"
          className="absolute -inset-[0.2em] size-[calc(100%+0.4em)] -rotate-90"
        >
          <circle
            cx="18"
            cy="18"
            r="16.5"
            fill="none"
            stroke="currentColor"
            strokeWidth="3"
            pathLength={1}
            strokeDasharray="1"
            strokeDashoffset={1 - progress}
          />
        </svg>
      )}
    </span>
  )
}

/** A stick click, as games show it: in a round ring, its side ("L") small above the stick from the side (a T). */
function StickGlyph({
  side,
  className,
}: {
  side: "L" | "R"
  className?: string
}) {
  return (
    <span
      aria-hidden
      className={cn(
        // Round, as the other buttons: the side ("L") small on top, the stick from the side (a T: its cap and stem).
        "hidden size-[1.45em] shrink-0 flex-col items-center justify-center rounded-full bg-black/70 leading-none ring-1 ring-white/25 tv:inline-flex",
        className
      )}
    >
      <span className="text-[0.45em] font-bold text-white">{side}</span>
      <svg
        viewBox="0 0 24 24"
        className="-mt-[0.05em] size-[0.85em] fill-white"
      >
        <rect x="4" y="6" width="16" height="5.5" rx="2.75" />
        <rect x="10.25" y="10.5" width="3.5" height="8" rx="1" />
      </svg>
    </span>
  )
}

/**
 * The start of a page's toolbar in TV mode: a left stick click reaches it (`LS`); the toolbar itself
 * (`data-tv-toolbar`) is out of the D-pad's way.
 */
export function ToolbarGlyph() {
  return <ButtonGlyph button="LS" />
}
