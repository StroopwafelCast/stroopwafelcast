import type { Library } from "@/api/client"
import { pathSegments } from "@/lib/paths"

/** Long mount paths (gvfs!) don't fit: show the tail, keep the full path in the tooltip. */
export function shortPath(path: string) {
  const parts = pathSegments(path)
  const separator = path.includes("\\") ? "\\" : "/"
  return parts.length > 3
    ? `…${separator}${parts.slice(-2).join(separator)}`
    : path
}

export function libraryTypeLabel(type: Library["type"]) {
  return type === "Shows" ? "TV shows" : type === "Music" ? "Music" : "Movies"
}
