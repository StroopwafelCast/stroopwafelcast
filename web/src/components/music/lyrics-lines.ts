/** A line of synced lyrics: when it starts (ms into the song) and its words (empty: a gap without words). */
export type LyricLine = { startMs: number; text: string }

/** The line being sung at `ms` (the last one started by then, lines in time order); -1 before the first. */
export function activeLine(lines: readonly LyricLine[], ms: number): number {
  let lo = 0
  let hi = lines.length - 1
  let found = -1
  while (lo <= hi) {
    const mid = (lo + hi) >> 1
    if (lines[mid].startMs <= ms) {
      found = mid
      lo = mid + 1
    } else hi = mid - 1
  }
  return found
}
