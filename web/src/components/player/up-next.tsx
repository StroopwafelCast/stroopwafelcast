import { useEffect, useRef, useState } from "react"
import type { Schemas } from "@/api/client"
import { Button } from "@/components/ui/button"
import { episodeLabel } from "@/lib/format"
import { useTvAutoFocus } from "@/lib/tv/use-tv-autofocus"

const COUNTDOWN = 10

/** At the end of an episode: the next one starts in 10 s unless cancelled; the countdown waits while `paused`. */
export function UpNext({
  next,
  paused,
  onPlay,
  onCancel,
}: {
  next: Schemas["PlaybackNext"]
  paused: boolean
  onPlay: () => void
  onCancel: () => void
}) {
  const [left, setLeft] = useState(COUNTDOWN)
  const playNow = useTvAutoFocus<HTMLButtonElement>()
  // The player passes a new onPlay with every render (several a second while it plays): kept in a ref, so the
  // countdown's timer isn't started over by each one (it stood still while the credits played).
  const play = useRef(onPlay)
  useEffect(() => {
    play.current = onPlay
  })
  useEffect(() => {
    if (left <= 0) {
      play.current()
      return
    }
    if (paused) return
    const timer = window.setTimeout(() => setLeft((n) => n - 1), 1000)
    return () => window.clearTimeout(timer)
  }, [left, paused])

  return (
    <div
      role="dialog"
      aria-label="Up next"
      data-testid="up-next"
      className="absolute right-6 bottom-28 flex w-80 flex-col gap-2 rounded-lg bg-black/80 p-3 ring-1 ring-white/15"
    >
      <p className="text-[0.6875rem] text-white/70">
        Next episode in{" "}
        <span data-testid="up-next-seconds" className="tabular-nums">
          {left}
        </span>{" "}
        s
      </p>
      <p className="truncate text-sm font-medium">
        <span className="text-white/70">{episodeLabel(next)}</span> {next.title}
      </p>
      <div className="flex gap-2">
        <Button ref={playNow} size="lg" onClick={onPlay}>
          Play now
        </Button>
        <Button size="lg" variant="ghost" onClick={onCancel}>
          Cancel
        </Button>
      </div>
    </div>
  )
}
