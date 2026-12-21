import type { LibraryType } from "@/api/client"
import { lastSegment, parentPath } from "@/lib/paths"

/**
 * What people call the folder of each kind of media, the likeliest first: compose.yaml's own name, then the others.
 * Capitals, spaces and dashes don't count ("TV Shows" is "tvshows").
 */
const NAMES: Partial<Record<LibraryType, string[]>> = {
  Movies: ["movies", "films", "movie", "film"],
  Shows: ["shows", "tvshows", "series", "tvseries", "tv"],
  Music: ["music"],
}

/** The folders in /media (a container's media) that are named like this kind of media, the likeliest first. */
export function mediaFoldersFor(type: LibraryType, folders: string[]) {
  const named = folders
    .filter((path) => parentPath(path) === "/media")
    .map((path) => ({
      path,
      name: lastSegment(path)
        .toLowerCase()
        .replace(/[\s_.-]+/g, ""),
    }))
  return (NAMES[type] ?? []).flatMap((name) =>
    named.filter((f) => f.name === name).map((f) => f.path)
  )
}
