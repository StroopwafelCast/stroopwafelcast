import type { Library } from "@/api/client"

/** What a library does with its files: the Metadata and Advanced tabs of its dialog, Options in the setup wizard. */
export type LibraryOptions = Pick<
  Library,
  | "preferLocalArt"
  | "watchFolders"
  | "autoCollections"
  | "fetchFromInternet"
  | "fetchLyrics"
  | "seekPreviews"
  | "findIntros"
  | "measureLoudness"
> & {
  /** Null: the server's default language (Administration → Metadata fetching). */
  metadataLanguage: string | null
}

export const DEFAULT_LIBRARY_OPTIONS: LibraryOptions = {
  metadataLanguage: null,
  preferLocalArt: true,
  watchFolders: true,
  autoCollections: true,
  fetchFromInternet: true,
  fetchLyrics: true,
  seekPreviews: true,
  findIntros: true,
  measureLoudness: true,
}

/** A library's own options (or any object's that has them), without its other fields. */
export function libraryOptionsOf(library: LibraryOptions): LibraryOptions {
  const keys = Object.keys(DEFAULT_LIBRARY_OPTIONS) as (keyof LibraryOptions)[]
  return Object.fromEntries(
    keys.map((key) => [key, library[key]])
  ) as unknown as LibraryOptions
}
