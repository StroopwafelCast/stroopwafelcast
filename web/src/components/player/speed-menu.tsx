import { Icon } from "@/components/icon"
import { Button } from "@/components/ui/button"
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuGroup,
  DropdownMenuLabel,
  DropdownMenuRadioGroup,
  DropdownMenuRadioItem,
  DropdownMenuTrigger,
} from "@/components/ui/dropdown-menu"
import { SpeedIcon } from "@/lib/icons"

/** The speeds the menu offers (and the only ones a `rate` in the player's URL may ask for). */
export const RATES = [0.5, 0.75, 1, 1.25, 1.5, 1.75, 2]

/** "1.5×". */
export const rateLabel = (rate: number) => `${rate}×`

/** The rate one step slower or faster (`<` / `>`), from wherever it is now (the iPhone's own player may set others). */
export function stepRate(rate: number, step: 1 | -1) {
  if (step > 0) return RATES.find((r) => r > rate + 0.001) ?? rate
  return [...RATES].reverse().find((r) => r < rate - 0.001) ?? rate
}

/**
 * The player's Speed menu. The button shows the speed when it isn't normal. A speed carries over to the next episode
 * (the player passes it on in the URL); a new film starts at 1×.
 */
export function SpeedMenu({
  rate,
  onChange,
  onOpenChange,
}: {
  rate: number
  onChange: (rate: number) => void
  onOpenChange: (open: boolean) => void
}) {
  const normal = rate === 1
  return (
    <DropdownMenu onOpenChange={onOpenChange}>
      <DropdownMenuTrigger
        render={
          <Button
            variant="ghost"
            size={normal ? "icon-lg" : "lg"}
            aria-label="Speed"
            className={normal ? undefined : "px-2 text-primary tabular-nums"}
            data-testid="player-speed"
          />
        }
      >
        {normal ? <Icon icon={SpeedIcon} /> : rateLabel(rate)}
      </DropdownMenuTrigger>
      <DropdownMenuContent align="end" side="top" className="w-32">
        <DropdownMenuGroup>
          <DropdownMenuLabel>Speed</DropdownMenuLabel>
          <DropdownMenuRadioGroup
            value={String(rate)}
            onValueChange={(v) => onChange(Number(v))}
          >
            {RATES.map((r) => (
              <DropdownMenuRadioItem closeOnClick key={r} value={String(r)}>
                {r === 1 ? "Normal" : rateLabel(r)}
              </DropdownMenuRadioItem>
            ))}
          </DropdownMenuRadioGroup>
        </DropdownMenuGroup>
      </DropdownMenuContent>
    </DropdownMenu>
  )
}
