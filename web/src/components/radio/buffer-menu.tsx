import { Icon } from "@/components/icon"
import type { RadioBuffer } from "@/components/radio/buffer"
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
import { SettingsIcon } from "@/lib/icons"

/** How much sound this device collects before a station starts; from the next station on. */
export function BufferMenu({
  buffer,
  onSet,
}: {
  buffer: RadioBuffer
  onSet: (buffer: RadioBuffer) => void
}) {
  return (
    <DropdownMenu>
      <DropdownMenuTrigger
        render={
          <Button
            variant="ghost"
            size="icon"
            aria-label="Buffer"
            title="Buffer"
            data-testid="radio-buffer"
          />
        }
      >
        <Icon icon={SettingsIcon} />
      </DropdownMenuTrigger>
      <DropdownMenuContent align="end" side="top" className="w-40">
        <DropdownMenuGroup>
          <DropdownMenuLabel>Buffer</DropdownMenuLabel>
          <DropdownMenuRadioGroup
            value={buffer}
            onValueChange={(v: RadioBuffer) => onSet(v)}
          >
            <DropdownMenuRadioItem value="Normal" closeOnClick>
              Normal
            </DropdownMenuRadioItem>
            <DropdownMenuRadioItem value="Small" closeOnClick>
              Small, starts sooner
            </DropdownMenuRadioItem>
          </DropdownMenuRadioGroup>
        </DropdownMenuGroup>
      </DropdownMenuContent>
    </DropdownMenu>
  )
}
