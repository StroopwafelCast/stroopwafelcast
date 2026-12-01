import { useSyncExternalStore } from "react"

/** Smallest poster width per size; S fits 3 columns on a 390px phone. */
export const GRID_SIZES = { small: 110, medium: 160, large: 220 } as const
export type GridSize = keyof typeof GRID_SIZES

const KEY = "stroopwafelcast.gridSize"
const listeners = new Set<() => void>()

function read(): GridSize {
  try {
    const value = localStorage.getItem(KEY)
    return value && value in GRID_SIZES ? (value as GridSize) : "medium"
  } catch {
    return "medium"
  }
}

let current: GridSize = read()

function subscribe(listener: () => void) {
  listeners.add(listener)
  return () => listeners.delete(listener)
}

/** Poster size for grids, a per-device preference (phone and desktop want different sizes), shared by every grid. */
export function useGridSize(): [GridSize, (size: GridSize) => void] {
  const size = useSyncExternalStore(subscribe, () => current)
  return [
    size,
    (next) => {
      current = next
      try {
        localStorage.setItem(KEY, next)
      } catch {
        // Private mode or blocked storage: the choice lasts until reload.
      }
      for (const listener of listeners) listener()
    },
  ]
}
