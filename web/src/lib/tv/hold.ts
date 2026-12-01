import { useEffect, useState, useSyncExternalStore } from "react"
import { HOLD_MS } from "./commands"

/**
 * Y being held on a controller (since when, `performance.now()`), so what it does can show it filling up (the player's
 * Skip intro, a toolbar's Y), like a game's hold-to-confirm.
 */
let since: number | null = null
const listeners = new Set<() => void>()

export function holdStarted(at: number) {
  since = at
  listeners.forEach((l) => l())
}

export function holdEnded() {
  if (since === null) return
  since = null
  listeners.forEach((l) => l())
}

function subscribe(onChange: () => void) {
  listeners.add(onChange)
  return () => listeners.delete(onChange)
}

/** How far the hold has got, 0 to 1 (0 when Y isn't held), each frame while it's held. */
export function useHoldProgress() {
  const start = useSyncExternalStore(subscribe, () => since)
  // The value with the hold it belongs to, so a new hold starts from 0, not where the last one ended.
  const [progress, setProgress] = useState({ start: -1, value: 0 })
  useEffect(() => {
    if (start === null) return
    let frame = 0
    const tick = () => {
      const value = Math.min(1, (performance.now() - start) / HOLD_MS)
      setProgress({ start, value })
      if (value < 1) frame = requestAnimationFrame(tick)
    }
    frame = requestAnimationFrame(tick)
    return () => cancelAnimationFrame(frame)
  }, [start])
  return start !== null && progress.start === start ? progress.value : 0
}
