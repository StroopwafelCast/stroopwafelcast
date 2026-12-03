// Server paths, as the server's filesystem writes them: /media/films on Linux, D:\Films or \\nas\films on Windows
// (docs/windows.md). Folders are only compared and contained on the server; here they're only shown and checked.

/** A full path on either: /…, a drive (C:\…, C:/…) or a share (\\server\share). */
export function isAbsolutePath(path: string): boolean {
  return /^(\/|[A-Za-z]:[\\/]|\\\\[^\\]+\\[^\\]+)/.test(path)
}

/** The path's parts, split at both separators ("D:\Films\Alien" → ["D:", "Films", "Alien"]). */
export function pathSegments(path: string): string[] {
  return path.split(/[\\/]+/).filter(Boolean)
}

/** The last part: a folder's or file's own name ("/media/films" → "films"); the path itself if it has none. */
export function lastSegment(path: string): string {
  return pathSegments(path).at(-1) ?? path
}
