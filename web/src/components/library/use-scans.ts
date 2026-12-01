import { useEffect } from "react"
import { useQueryClient } from "@tanstack/react-query"
import { $api } from "@/api/client"

/** Data that changes when a scan finishes. */
const SCAN_RESULTS = [
  ["get", "/api/libraries"],
  ["get", "/api/items"],
  ["get", "/api/items/{id}"],
  ["get", "/api/home"],
  ["get", "/api/people/{id}"],
  ["get", "/api/search"],
  ["get", "/api/issues"],
] as const

/** What fills in while a scan runs: titles as folders are saved, then posters, details and durations. */
const LIVE_RESULTS = [
  ["get", "/api/libraries"],
  ["get", "/api/libraries/{id}/collections"],
  ["get", "/api/collections/{id}"],
  ["get", "/api/items"],
  ["get", "/api/items/{id}"],
  ["get", "/api/home"],
  ["get", "/api/people/{id}"],
  ["get", "/api/search"],
  ["get", "/api/music/{libraryId}/albums"],
  ["get", "/api/music/{libraryId}/artists"],
  ["get", "/api/music/{libraryId}/tracks"],
  ["get", "/api/music/albums/{id}"],
  ["get", "/api/music/artists/{id}"],
] as const

/** How often what's on screen is fetched again while a scan runs. */
const LIVE_MS = 3000

let lastGeneration: number | undefined

/**
 * Scan progress. Polls every second while anything is queued or running, or a watched library waits for a copy to
 * finish, and every `idleMs` otherwise (off by default). When a scan finishes (the generation goes up) everything a
 * scan changes is refetched; this also catches scans that finish between two polls.
 */
export function useScans({ idleMs }: { idleMs?: number } = {}) {
  const queryClient = useQueryClient()
  const query = $api.useQuery("get", "/api/scans", undefined, {
    refetchInterval: (q) =>
      (q.state.data?.scans.length ?? 0) > 0 ||
      (q.state.data?.waiting.length ?? 0) > 0
        ? 1000
        : (idleMs ?? false),
    refetchIntervalInBackground: false,
    staleTime: 0,
  })

  const generation = query.data?.generation
  useEffect(() => {
    if (generation === undefined) return
    if (lastGeneration !== undefined && generation !== lastGeneration) {
      for (const key of SCAN_RESULTS)
        void queryClient.invalidateQueries({ queryKey: [...key] })
    }
    lastGeneration = generation
  }, [generation, queryClient])

  return query
}

/**
 * Shows a scan as it happens, on whichever page is open: while one runs, what it changes is refetched every few
 * seconds (only what's on screen is requested; the rest is just marked stale). Used once, by the app layout. It also
 * looks for a scan every 10 s, for ones that start by themselves (a copied file, the schedule, another admin).
 */
export function useLiveScanResults() {
  const queryClient = useQueryClient()
  const scans = useScans({ idleMs: 10_000 })
  const running = scans.data?.scans.some((s) => s.phase !== "Queued") ?? false
  useEffect(() => {
    if (!running) return
    const timer = setInterval(() => {
      // A slow answer is waited for, not cancelled and asked again.
      for (const key of LIVE_RESULTS)
        void queryClient.invalidateQueries(
          { queryKey: [...key] },
          { cancelRefetch: false }
        )
    }, LIVE_MS)
    return () => clearInterval(timer)
  }, [running, queryClient])
}

/** Call after starting a scan (or anything that queues one): polling picks up right away. */
export function refreshScans(queryClient: ReturnType<typeof useQueryClient>) {
  return queryClient.invalidateQueries({ queryKey: ["get", "/api/scans"] })
}
