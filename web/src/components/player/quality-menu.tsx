import { Icon } from "@/components/icon"
import { Button } from "@/components/ui/button"
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuGroup,
  DropdownMenuLabel,
  DropdownMenuRadioGroup,
  DropdownMenuRadioItem,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from "@/components/ui/dropdown-menu"
import { SettingsIcon } from "@/lib/icons"
import type { Quality } from "./plan"

const LABELS: Record<Quality, string> = {
  auto: "Auto",
  "1440": "1440p",
  "1080": "1080p",
  "720": "720p",
  "480": "480p",
}

/**
 * The player's Quality menu: Auto (the file as it is where it plays, a transcode sized to the screen where it must, a
 * smaller size when the connection or the device can't keep up), or a smaller size, which transcodes. Below it, how the video is
 * being played right now.
 */
export function QualityMenu({
  quality,
  lowered,
  choices,
  status,
  onChange,
  onOpenChange,
}: {
  quality: Quality
  /** The size Auto chose, if it lowered the quality: for the connection, or for this device (dropped frames). */
  lowered: {
    quality: Exclude<Quality, "auto">
    reason: "connection" | "measured" | "remembered" | "frames"
  } | null
  /** The sizes below the source. */
  choices: Exclude<Quality, "auto">[]
  /** "Transcoding on the GPU: HEVC 10-bit → H.264 1920×800". */
  status: string | null
  onChange: (quality: Quality) => void
  onOpenChange: (open: boolean) => void
}) {
  return (
    <DropdownMenu onOpenChange={onOpenChange}>
      <DropdownMenuTrigger
        render={
          <Button
            variant="ghost"
            size="icon-lg"
            aria-label="Quality"
            className={quality !== "auto" ? "text-primary" : undefined}
          />
        }
      >
        <Icon icon={SettingsIcon} />
      </DropdownMenuTrigger>
      <DropdownMenuContent align="end" side="top" className="w-64">
        <DropdownMenuGroup>
          <DropdownMenuLabel>Quality</DropdownMenuLabel>
          <DropdownMenuRadioGroup
            value={quality}
            onValueChange={(v) => onChange(v as Quality)}
          >
            {(["auto", ...choices] as Quality[]).map((q) => (
              <DropdownMenuRadioItem closeOnClick key={q} value={q}>
                {q === "auto" && lowered
                  ? `Auto · ${LABELS[lowered.quality]}`
                  : LABELS[q]}
                {q === "auto" && (
                  <span className="ml-auto pl-2 text-[0.625rem] text-muted-foreground">
                    {!lowered
                      ? "original where it plays"
                      : lowered.reason === "frames"
                        ? "for this device"
                        : "for this connection"}
                  </span>
                )}
              </DropdownMenuRadioItem>
            ))}
          </DropdownMenuRadioGroup>
        </DropdownMenuGroup>
        {status && (
          <>
            <DropdownMenuSeparator />
            <p
              className="px-2 py-1.5 text-[0.6875rem] text-muted-foreground"
              data-testid="playback-status"
            >
              {status}
            </p>
          </>
        )}
      </DropdownMenuContent>
    </DropdownMenu>
  )
}
