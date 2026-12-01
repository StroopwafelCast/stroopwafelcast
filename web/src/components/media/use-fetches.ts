import { $api } from "@/api/client"

/**
 * Whether a library fetches info from the internet (TMDB, or MusicBrainz and friends for music): Identify, Refresh and
 * the episode order are only offered when it does. From the libraries list every page already has.
 */
export function useFetches(libraryId: string | null | undefined) {
  const libraries = $api.useQuery("get", "/api/libraries")
  return (
    libraries.data?.find((l) => l.id === libraryId)?.fetchFromInternet ?? true
  )
}
