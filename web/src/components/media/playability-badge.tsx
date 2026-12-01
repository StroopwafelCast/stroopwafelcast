import type { Playability } from "@/api/client"
import { Badge } from "@/components/ui/badge"
import { cn } from "@/lib/utils"

const LABELS: Record<Playability, { label: string; title: string }> = {
  DirectPlay: {
    label: "Direct play",
    title: "Plays as-is in Chrome and Firefox.",
  },
  AudioUnsupported: {
    label: "Converts audio",
    title:
      "The browser can't decode the audio (AC-3, DTS, ...), so StroopwafelCast converts it to AAC while playing; the video plays as is.",
  },
  VideoUnsupported: {
    label: "Transcodes",
    title:
      "The browser can't decode the video (HEVC, 10-bit H.264, ...), so StroopwafelCast transcodes it to H.264 while playing (on the GPU when there is one).",
  },
  ContainerUnsupported: {
    label: "Transcodes",
    title:
      "The browser can't open this container (AVI, MPEG-TS, ...), so StroopwafelCast repackages or transcodes it while playing.",
  },
  Unknown: { label: "Unknown", title: "ffprobe couldn't read this file." },
}

/** Will it play in the browser? Green for direct play, amber with the reason otherwise. */
export function PlayabilityBadge({
  value,
  className,
}: {
  value: Playability | null | undefined
  className?: string
}) {
  if (!value)
    return (
      <span
        className={cn("text-muted-foreground", className)}
        title="Not probed yet"
      >
        —
      </span>
    )
  const { label, title } = LABELS[value]
  return (
    <Badge
      variant="outline"
      title={title}
      className={cn(
        value === "DirectPlay"
          ? "border-emerald-500/30 text-emerald-600 dark:text-emerald-400"
          : value === "AudioUnsupported"
            ? "border-sky-500/30 text-sky-600 dark:text-sky-400"
            : value === "Unknown"
              ? "text-muted-foreground"
              : "border-amber-500/30 text-amber-600 dark:text-amber-400",
        className
      )}
    >
      {label}
    </Badge>
  )
}
