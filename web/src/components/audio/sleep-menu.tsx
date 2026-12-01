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
import { MoonIcon } from "@/lib/icons"
import { cn } from "@/lib/utils"

/** "23m" left on the sleep timer, "40s" in its last minute. */
function sleepLabel(seconds: number) {
  return seconds >= 60 ? `${Math.ceil(seconds / 60)}m` : `${seconds}s`
}

const SLEEP_MINUTES = [15, 30, 45, 60, 90]

/** A sleep timer's value: minutes, "song" (at the end of the song that's playing), or null (off). */
export type Sleep = number | "song" | null

/** Stop playing after a while: the moon, with what's left next to it while it runs. */
export function SleepMenu({
  left,
  endOfSong,
  label,
  onSet,
  testId,
}: {
  /** Seconds left, or null when it isn't set. */
  left: number | null
  /** Music: "End of song" is on (offered when this isn't undefined). */
  endOfSong?: boolean
  label: string
  onSet: (sleep: Sleep) => void
  testId?: string
}) {
  const on = left != null || !!endOfSong
  return (
    <DropdownMenu>
      <DropdownMenuTrigger
        render={
          <Button
            variant="ghost"
            size={left == null ? "icon" : "sm"}
            aria-label="Sleep timer"
            title="Sleep timer"
            className={cn(
              on && "text-primary",
              left != null && "gap-1 px-1.5 tabular-nums"
            )}
            data-testid={testId}
          />
        }
      >
        <Icon icon={MoonIcon} />
        {left != null && sleepLabel(left)}
      </DropdownMenuTrigger>
      <DropdownMenuContent align="end" side="top" className="w-40">
        <DropdownMenuGroup>
          <DropdownMenuLabel>{label}</DropdownMenuLabel>
          <DropdownMenuRadioGroup
            value={endOfSong ? "song" : left == null ? "off" : ""}
            onValueChange={(v: string) =>
              onSet(v === "off" ? null : v === "song" ? "song" : Number(v))
            }
          >
            <DropdownMenuRadioItem value="off" closeOnClick>
              Off
            </DropdownMenuRadioItem>
            {endOfSong !== undefined && (
              <DropdownMenuRadioItem value="song" closeOnClick>
                End of song
              </DropdownMenuRadioItem>
            )}
            {SLEEP_MINUTES.map((m) => (
              <DropdownMenuRadioItem key={m} value={String(m)} closeOnClick>
                {m < 60
                  ? `${m} minutes`
                  : m === 60
                    ? "1 hour"
                    : `${m / 60} hours`}
              </DropdownMenuRadioItem>
            ))}
          </DropdownMenuRadioGroup>
        </DropdownMenuGroup>
      </DropdownMenuContent>
    </DropdownMenu>
  )
}
