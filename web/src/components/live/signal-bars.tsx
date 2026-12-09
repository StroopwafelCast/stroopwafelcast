import { cn } from "@/lib/utils"

const HEIGHTS = ["h-1.5", "h-2.5", "h-3.5", "h-4.5"]

/**
 * A TV or radio stick's reception as four rising bars (0 = no signal: red); the numbers are in its title. Draws in
 * the current text colour, so it works on the player's dark overlay and in the radio bar alike.
 */
export function SignalBars({
  level,
  className,
}: {
  level: { bars: number; label: string }
  className?: string
}) {
  const label = `Signal: ${level.label}`
  return (
    <span
      role="img"
      aria-label={label}
      title={label}
      data-testid="signal-bars"
      data-bars={level.bars}
      className={cn(
        "inline-flex h-4.5 shrink-0 items-end gap-px",
        className,
        level.bars === 0 && "text-destructive"
      )}
    >
      {HEIGHTS.map((h, i) => (
        <span
          key={h}
          className={cn(
            "w-1 rounded-[1px] bg-current transition-colors",
            h,
            i >= level.bars && "opacity-30"
          )}
        />
      ))}
    </span>
  )
}
