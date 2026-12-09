import {
  Tooltip,
  TooltipContent,
  TooltipTrigger,
} from "@/components/ui/tooltip"
import { cn } from "@/lib/utils"

const HEIGHTS = {
  default: ["h-1.5", "h-2.5", "h-3.5", "h-4.5"],
  sm: ["h-1", "h-1.5", "h-2", "h-2.5"],
}

export type SignalLevel = { bars: number; label: string }

/**
 * A TV or radio stick's reception as four rising bars (0 = no signal: red); the numbers ("Strength −53 dBm · Quality
 * 25 dB") in a tooltip. Draws in the current text colour, so it works on the player's dark overlay and in admin alike.
 */
export function SignalBars({
  level,
  size = "default",
  className,
}: {
  level: SignalLevel
  /** sm: inside a badge or a line of small text. */
  size?: "default" | "sm"
  className?: string
}) {
  const heights = HEIGHTS[size]
  return (
    <Tooltip>
      <TooltipTrigger
        render={
          <span
            role="img"
            aria-label={`Signal: ${level.label}`}
            data-testid="signal-bars"
            data-bars={level.bars}
            className={cn(
              "inline-flex shrink-0 items-end gap-px",
              heights[3],
              className,
              level.bars === 0 && "text-destructive"
            )}
          />
        }
      >
        {heights.map((h, i) => (
          <span
            key={h}
            className={cn(
              "rounded-[1px] bg-current transition-colors",
              size === "sm" ? "w-0.5" : "w-1",
              h,
              i >= level.bars && "opacity-30"
            )}
          />
        ))}
      </TooltipTrigger>
      <TooltipContent className="tabular-nums">{level.label}</TooltipContent>
    </Tooltip>
  )
}
