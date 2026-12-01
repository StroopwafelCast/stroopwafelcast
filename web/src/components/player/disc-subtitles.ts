import type { Schemas } from "@/api/client"

/** A DVD subtitle: a picture of 2-bit pixels placed on the disc's storage frame (720 × 576 for PAL). */
export type DiscUnit = Schemas["DvdMenuOverlay"]

/**
 * The unit on screen at `time` (seconds into the title), or null. A unit without an end lasts until the next one (at
 * most 10 s); with `forcedOnly` only the disc's forced units count (lines in another language, shown even with
 * subtitles off). `units` are sorted by start.
 */
export function unitAt(
  units: readonly DiscUnit[],
  time: number,
  forcedOnly: boolean
): DiscUnit | null {
  let lo = 0
  let hi = units.length - 1
  let found = -1
  while (lo <= hi) {
    const mid = (lo + hi) >> 1
    if (units[mid].start <= time) {
      found = mid
      lo = mid + 1
    } else hi = mid - 1
  }
  for (let i = found; i >= 0 && i > found - 8; i--) {
    const unit = units[i]
    if (forcedOnly && !unit.forced) continue
    const next = units[i + 1]?.start
    const end = unit.end ?? Math.min(next ?? Infinity, unit.start + 10)
    return end > time ? unit : null
  }
  return null
}

/** Adds a page's units to what's there, sorted by start, without duplicates. */
export function mergeUnits(
  units: readonly DiscUnit[],
  page: readonly DiscUnit[]
): DiscUnit[] {
  if (page.length === 0) return units as DiscUnit[]
  const seen = new Set(units.map((u) => u.start))
  return [...units, ...page.filter((u) => !seen.has(u.start))].sort(
    (a, b) => a.start - b.start
  )
}
