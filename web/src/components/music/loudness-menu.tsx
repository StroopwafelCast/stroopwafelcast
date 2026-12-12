import { Icon } from "@/components/icon"
import { GAIN_MODES, type GainMode } from "@/components/music/gain"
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
import { LoudnessIcon } from "@/lib/icons"
import { cn } from "@/lib/utils"

/** Evening out songs' loudness: automatic, per song, per album or off. */
export function LoudnessMenu({
  mode,
  onSet,
  className,
}: {
  mode: GainMode
  onSet: (mode: GainMode) => void
  className?: string
}) {
  return (
    <DropdownMenu>
      <DropdownMenuTrigger
        render={
          <Button
            variant="ghost"
            size="icon"
            aria-label="Even out loudness"
            title="Even out loudness"
            className={cn(mode === "off" && "text-muted-foreground", className)}
            data-testid="music-loudness"
          />
        }
      >
        <Icon icon={LoudnessIcon} />
      </DropdownMenuTrigger>
      <DropdownMenuContent align="end" side="top" className="w-40">
        <DropdownMenuGroup>
          <DropdownMenuLabel>Even out loudness</DropdownMenuLabel>
          <DropdownMenuRadioGroup
            value={mode}
            onValueChange={(v: string) => onSet(v as GainMode)}
          >
            {GAIN_MODES.map((m) => (
              <DropdownMenuRadioItem key={m.value} value={m.value} closeOnClick>
                {m.label}
              </DropdownMenuRadioItem>
            ))}
          </DropdownMenuRadioGroup>
        </DropdownMenuGroup>
      </DropdownMenuContent>
    </DropdownMenu>
  )
}
