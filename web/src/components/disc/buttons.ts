import type { Button, Highlight } from "./overlay"

export type Direction = "up" | "down" | "left" | "right"

/** The button a highlight starts on: the forced one, else the one the disc last highlighted, else the first. */
export function initialButton(
  buttons: readonly Button[],
  highlight: Highlight | null,
  remembered: number
) {
  const exists = (n: number) => n > 0 && buttons.some((b) => b.number === n)
  if (highlight && exists(highlight.forcedSelect)) return highlight.forcedSelect
  if (exists(remembered)) return remembered
  return buttons[0]?.number ?? 0
}

/** The neighbour the disc names in that direction (itself when there's none). */
export function move(
  buttons: readonly Button[],
  current: number,
  direction: Direction
) {
  const button = buttons.find((b) => b.number === current)
  if (!button) return buttons[0]?.number ?? 0
  const next = button[direction]
  return next > 0 && buttons.some((b) => b.number === next) ? next : current
}

/** The button under a point in storage pixels, if any (the smallest when they overlap). */
export function hit(buttons: readonly Button[], x: number, y: number) {
  let best: Button | null = null
  for (const b of buttons) {
    if (x < b.x1 || x > b.x2 || y < b.y1 || y > b.y2) continue
    if (
      !best ||
      (b.x2 - b.x1) * (b.y2 - b.y1) < (best.x2 - best.x1) * (best.y2 - best.y1)
    )
      best = b
  }
  return best?.number ?? 0
}
