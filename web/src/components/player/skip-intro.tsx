import { Icon } from "@/components/icon"
import { Button } from "@/components/ui/button"
import { ButtonGlyph } from "@/components/tv/button-glyph"
import { NextIcon } from "@/lib/icons"
import { useHoldProgress } from "@/lib/tv/hold"
import { useTv } from "@/lib/tv/tv-mode"
import { useTvAutoFocus } from "@/lib/tv/use-tv-autofocus"
import { cn } from "@/lib/utils"

/**
 * While an episode's intro plays: jumps to its end. Bottom right, above the control bar while that shows, lower when it
 * hides (like the subtitles); a button, so a tap on it keeps the controls as they are rather than toggling them. In TV
 * mode it takes the focus, so A skips, and holding Y does too (the player claims the hold), its Y glyph's ring filling
 * up meanwhile.
 */
export function SkipIntro({
  lifted,
  onSkip,
}: {
  lifted: boolean
  onSkip: () => void
}) {
  const ref = useTvAutoFocus<HTMLButtonElement>()
  const tv = useTv()
  const progress = useHoldProgress()
  return (
    <Button
      ref={ref}
      size="lg"
      variant="ghost"
      data-testid="skip-intro"
      onClick={onSkip}
      className={cn(
        "absolute right-6 rounded-lg bg-black/80 px-3 text-sm text-white ring-1 ring-white/15 hover:bg-black/90 hover:text-white dark:hover:bg-black/90",
        lifted ? "bottom-28" : "bottom-10"
      )}
    >
      Skip intro
      {/* Holding Y skips: the glyph's ring fills meanwhile, as games do. */}
      {tv ? (
        <ButtonGlyph button="Y" progress={progress} />
      ) : (
        <Icon icon={NextIcon} />
      )}
    </Button>
  )
}
